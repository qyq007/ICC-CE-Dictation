<#
.SYNOPSIS
    构建 ICC-CE 听写插件并打包成 .icpx。

.DESCRIPTION
    .icpx 本质是 zip，但宿主与 CI 都强制要求包内「有且只有」三个文件：
        manifest.json
        IccCeDictation.dll
        IccCeDictation.deps.json
    本脚本会先校验输出目录，再按这三个条目精确打包，最后回读 zip 校验条目列表。

.PARAMETER Tfm
    net10（默认，对应 ICC-CE 1.8.x）或 net6（对应 ICC-CE 1.7.x）。

.PARAMETER HostDir
    ICC-CE 程序目录。给了就把插件直接装到 <HostDir>\Plugins\com.iccce.dictation\ 方便调试。

.EXAMPLE
    .\pack.ps1
    .\pack.ps1 -HostDir "D:\ICC-CE" -Install
    .\pack.ps1 -Tfm net6
#>
param(
    [ValidateSet("net10", "net6")]
    [string]$Tfm = "net10",
    [string]$Configuration = "Release",
    [string]$HostDir = "",
    [switch]$Install
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src\IccCeDictation\IccCeDictation.csproj"
$pluginId = "com.iccce.dictation"
$assembly = "IccCeDictation"

$tfmFolder = if ($Tfm -eq "net6") { "net6.0-windows10.0.19041.0" } else { "net10.0-windows10.0.19041.0" }
$outputDir = Join-Path $root "src\IccCeDictation\bin\$Configuration\$tfmFolder"
$distDir = Join-Path $root "dist"
$packagePath = Join-Path $distDir "$assembly-$Tfm.icpx"

Write-Host "== 构建 ($Tfm / $Configuration) ==" -ForegroundColor Cyan
& dotnet build $project -c $Configuration -p:IccTfm=$Tfm
if ($LASTEXITCODE -ne 0) { throw "构建失败" }

# ── 校验输出目录 ────────────────────────────────
$expected = @("manifest.json", "$assembly.dll", "$assembly.deps.json")
$actual = @(Get-ChildItem $outputDir -File | Select-Object -ExpandProperty Name)

$missing = @($expected | Where-Object { $actual -notcontains $_ })
if ($missing.Count -gt 0) { throw "输出目录缺少文件：$($missing -join ', ')" }

$unexpected = @($actual | Where-Object { $expected -notcontains $_ })
if ($unexpected.Count -gt 0) {
    throw "输出目录出现额外文件（插件包只允许三个文件）：$($unexpected -join ', ')"
}

$forbidden = @("WinRT.Runtime.dll", "Microsoft.Windows.SDK.NET.dll", "InkCanvas.PluginSdk.dll", "InkCanvas.Controls.dll")
foreach ($f in $forbidden) {
    if ($actual -contains $f) { throw "输出目录出现不应分发的程序集：$f" }
}

Write-Host "输出目录校验通过：$($actual -join ', ')" -ForegroundColor Green

# ── 按目标框架修正 MinHostVersion ────────────────
# 同一个插件源码要出两个包：net6 给 1.7.x，net10 给 1.8.x。
# 包里的 MinHostVersion 必须跟着走，否则 1.7.x 宿主会因为版本门槛直接拒绝加载。
$minHost = if ($Tfm -eq "net6") { "1.7.18" } else { "1.8.0" }
$manifestPath = Join-Path $outputDir "manifest.json"
$manifestText = [IO.File]::ReadAllText($manifestPath)
$manifestText = [regex]::Replace($manifestText, '"MinHostVersion"\s*:\s*"[^"]*"', '"MinHostVersion": "' + $minHost + '"')
[IO.File]::WriteAllText($manifestPath, $manifestText, (New-Object System.Text.UTF8Encoding $false))
Write-Host "MinHostVersion → $minHost" -ForegroundColor Green

# ── 打包 ────────────────────────────────────────
if (-not (Test-Path $distDir)) { New-Item -ItemType Directory -Path $distDir | Out-Null }
if (Test-Path $packagePath) { Remove-Item $packagePath -Force }

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$zip = [System.IO.Compression.ZipFile]::Open($packagePath, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($name in $expected) {
        $source = Join-Path $outputDir $name
        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $zip, $source, $name, [System.IO.Compression.CompressionLevel]::Optimal)
    }
}
finally {
    $zip.Dispose()
}

# ── 回读校验 ────────────────────────────────────
$readBack = [System.IO.Compression.ZipFile]::OpenRead($packagePath)
try {
    $entries = @($readBack.Entries | ForEach-Object { $_.FullName })
}
finally {
    $readBack.Dispose()
}

$extra = @($entries | Where-Object { $expected -notcontains $_ })
$lost = @($expected | Where-Object { $entries -notcontains $_ })
if ($extra.Count -gt 0 -or $lost.Count -gt 0) {
    throw "包内容不符合要求。多出：$($extra -join ', ')；缺少：$($lost -join ', ')"
}

$size = (Get-Item $packagePath).Length
$hash = (Get-FileHash $packagePath -Algorithm SHA256).Hash.ToLower()

Write-Host ""
Write-Host "已生成：$packagePath" -ForegroundColor Green
Write-Host "  大小：$size 字节"
Write-Host "  SHA256：$hash"
Write-Host "  条目：$($entries -join ', ')"

# ── 安装到宿主（可选）────────────────────────────
if ($Install -or $HostDir -ne "") {
    if ($HostDir -eq "") { throw "使用 -Install 时必须同时给出 -HostDir" }

    $target = Join-Path $HostDir "Plugins\$pluginId"
    if (-not (Test-Path $target)) { New-Item -ItemType Directory -Path $target -Force | Out-Null }

    foreach ($name in $expected) {
        Copy-Item (Join-Path $outputDir $name) (Join-Path $target $name) -Force
    }

    Write-Host ""
    Write-Host "已安装到：$target" -ForegroundColor Green
    Write-Host "重启 ICC-CE 后生效（工具栏会出现「听写」按钮）。"
}
else {
    Write-Host ""
    Write-Host "安装方法（二选一）："
    Write-Host "  1) 把 $([System.IO.Path]::GetFileName($packagePath)) 放进 ICC-CE 的 PluginPackages\ 目录，重启主程序"
    Write-Host "  2) 把上面三个文件复制到 <ICC-CE 目录>\Plugins\$pluginId\，重启主程序"
}
