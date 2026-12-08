# 听写助手 · ICC-CE 插件

语文 / 英语课堂听写插件，为 [ICC-CE（InkCanvasForClass）](https://docs.iccce.ink/cn/dev/plugin/overview) 开发。
主界面工具栏上多一个「听写」按钮，点开就能报听写：本地语音合成朗读、分学科词库、随机顺序、
docx / txt 一键导入、可选是否在屏幕上显示文字。

![面板](docs/images/panel-english.png)

---

## 功能

| 需求 | 实现 |
| --- | --- |
| 分学科指定单词源 JSON | 英语 / 语文各一套词库文件，路径在面板里可换；格式见 [docs/词库格式.md](docs/词库格式.md) |
| 主界面显示听写组件 | 浮动工具栏「听写」按钮 + 弹层面板（宿主标题栏、关闭按钮为原生样式），`GetMainView()` 返回同一面板 |
| 报听写时调用本地语音合成 | Windows 自带 SAPI 5（`SAPI.SpVoice`），零外部依赖，离线可用 |
| 随机顺序听写 | 「随机顺序」开关，整轮洗牌且新一轮不与上一轮末尾重复；关掉即按词库原顺序 |
| 切换中英文听写 | 「英语 / 语文」切换，词库、语音、语言一起切换 |
| 自动从 docx / txt 读取英文-中文 | 「从 docx / txt 导入…」，支持表格、序号、多种分隔符、GB18030 编码，自动去重 |
| 指定是否显示文字 | 「显示文字」开关：关闭时卡片只显示 `• • •`，学生盲听 |

其他细节：

- 每个词可重复朗读 1~3 遍，词间间隔 2~15 秒可调，读完自动跳下一个（可关）
- 「报读」可切换 `原文` / `释义`——选「释义」就是**听中文写英文**
- 语速 −10~+10 可调，语音可在已安装的中英文语音里任选，带「试听」
- 中英文混排自动换语音：读到中文用中文语音，读到英文用英文语音
- 「重读 / 上一个 / 下一个」随时手动干预
- 设置、词库都自动保存，下次打开保持上次状态

---

## 环境要求

- Windows 10 / 11
- ICC-CE **1.8.x**（.NET 10）
- 若使用 ICC-CE 1.7.x（.NET 6），构建时加 `-p:IccTfm=net6`，见下文

> 插件与宿主同进程运行，**必须**与宿主的大版本一致，否则不会加载。

---

## 构建

```powershell
cd F:\ICC-CE-Dictation

# 只构建
dotnet build src\IccCeDictation\IccCeDictation.csproj -c Release

# 构建 + 打包成 .icpx（产物在 dist\）
powershell -ExecutionPolicy Bypass -File tools\pack.ps1

# 构建 + 打包 + 直接装到本机 ICC-CE
powershell -ExecutionPolicy Bypass -File tools\pack.ps1 -HostDir "D:\ICC-CE" -Install

# 为 ICC-CE 1.7.x 构建
powershell -ExecutionPolicy Bypass -File tools\pack.ps1 -Tfm net6
```

`pack.ps1` 会先校验输出目录，再按 `.icpx` 的硬性要求只打三个条目，最后回读 zip 复核：

```
manifest.json
IccCeDictation.dll
IccCeDictation.deps.json
```

（`.icpx` 里多一个文件都可能被宿主校验拒绝，所以没有启用 SDK 自带的整目录打包。）

## 安装

二选一：

1. 把 `dist\IccCeDictation-net10.icpx` 放进 `<ICC-CE 目录>\PluginPackages\`，重启主程序
2. 把上面三个文件复制到 `<ICC-CE 目录>\Plugins\com.iccce.dictation\`，重启主程序

重启后浮动工具栏会出现「听写」按钮（图标是蓝色声波柱）。

---

## 使用

1. 点工具栏「听写」，弹出面板
2. 选学科（英语 / 语文）——各自读自己的词库
3. 第一次用会看到示例词库（20 条）。换成自己的词库：点「选择词库…」选 json，或者用「从 docx / txt 导入…」
4. 决定「显示文字」开还是关（关掉 = 盲听）
5. 点「开始听写」

面板上的其他开关：

| 控件 | 作用 |
| --- | --- |
| 随机顺序 | 洗牌；关掉按词库顺序 |
| 显示文字 | 关掉后卡片只显示 `• • •` |
| 自动下一个 | 读完自动跳词；关掉则读完停住，手动点「下一个」 |
| 每词朗读 | 1 / 2 / 3 遍 |
| 间隔 | 自动跳词的等待时间 |
| 报读 | `原文` 读 text；`释义` 读 translation（听中文写英文） |
| 语速 | −10 慢 ~ +10 快 |
| 语音 | 当前语言的可用语音，可「试听」 |
| 打开词库文件夹 | 直达配置目录，方便手工编辑 json |

### 词库 JSON

```json
{
  "name": "八年级英语 Unit 1",
  "subject": "english",
  "language": "en-US",
  "items": [
    { "text": "anyone", "translation": "任何人", "hint": "pron." },
    { "text": "wonderful", "translation": "精彩的；绝妙的", "hint": "adj." }
  ]
}
```

`text` 是要听写的内容，`translation` 是释义，`hint` 是备注（可省）。
根节点直接写数组、词条写成 `"apple 苹果"` 字符串、用 `word`/`meaning` 之类的别名字段也都能读。

完整字段表、别名、可简化的写法、导入规则见 **[docs/词库格式.md](docs/词库格式.md)**。
`samples/` 下有可直接用的 `english.json`、`chinese.json` 和用于测试导入的 `示例词表.docx`。

---

## 数据与配置位置

```
<ICC-CE 目录>\PluginConfigs\com.iccce.dictation\
├─ dictation.settings.json   设置（当前学科、词库路径、语音、语速、开关状态）
└─ words\
   ├─ english.json           英语词库（首次运行自动生成示例）
   └─ chinese.json           语文词库
```

实际路径由宿主通过 `PluginConfigFolder` 提供，插件启动时会把它写进 `PluginLogs\` 的日志里，
排查时可以直接看日志。

---

## 语音

用的是 Windows 自带的 **SAPI 5**（`SAPI.SpVoice`），不需要联网、不需要装任何运行时。

系统里有哪些语音，面板的「语音」下拉框会列出来（只列当前语言匹配的）。如果只有一种语言：

- 中文语音：`设置 → 时间和语言 → 语音 → 添加语音 → 中文（简体）`
- 英文语音：同上，选 `English (United States)`

典型系统自带 `Microsoft Huihui Desktop`（中文）和 `Microsoft Zira Desktop`（英文）。

---

## 为什么这样实现

几个和 SDK 约束直接相关的设计决定，改代码前值得先看一眼：

**1. 不带任何第三方 DLL。**
`.icpx` 只允许 `manifest.json` + 入口 dll + `deps.json`，第三方库根本装不进去。所以：

- JSON 用 `System.Text.Json`
- docx 用 `System.IO.Compression` + `System.Xml.Linq` 直接读 `word/document.xml`
- 语音走 COM 互操作调 SAPI（`System.Speech` 是 NuGet 包、WinRT 投影会引入被明令禁止的
  `Microsoft.Windows.SDK.NET.dll`，都不能用）

**2. UI 全部用代码构建，没有 XAML。**
插件由宿主在独立的 `AssemblyLoadContext` 里加载，XAML 的 BAML / `pack://` 资源定位在那种场景下
容易出问题。纯代码构建最稳。

**3. 「主界面上的组件」= 工具栏按钮 + 弹层。**
SDK 不暴露 `MainWindow`，插件往主界面放东西只有 `RegisterToolbarItem` 一条正规路径。
`ViewFactory` 返回宿主自己的 `ToolbarImageButton`（这样按钮样式、横竖排、紧凑模式都和内置按钮一致），
`PopupContentFactory` 返回 `PopupShellContent` 包住听写面板，宿主会自动处理弹窗定位、动画、
标题栏关闭按钮。`GetMainView()` 也返回同一个面板实例。

**4. SAPI 固定在一条 STA 线程上。**
语音对象在那条线程创建并跑 `Dispatcher.Run()`，所有调用 marshal 过去，避免 COM 单元问题。
朗读用异步标志 + 轮询 `RunningState`：先等它真的进入「正在朗读」（异步朗读有启动延迟），
再连续两次读到空闲才算读完（多词短语中间的停顿不会误判）。

---

## 目录结构

```
ICC-CE-Dictation/
├─ src/IccCeDictation/
│  ├─ IccCeDictation.csproj      目标框架 / SDK 引用 / 打包开关
│  ├─ manifest.json              插件清单（Id、入口 dll、API 版本）
│  ├─ DictationPlugin.cs         入口：注册工具栏项、构造按钮与弹窗
│  ├─ Models/                    WordEntry、WordBook、DictationSettings
│  ├─ Services/
│  │  ├─ TextLineParser.cs       「英文 中文」行解析
│  │  ├─ DocumentImporter.cs     txt / docx 导入
│  │  ├─ WordBookStore.cs        词库与设置的读写、示例词库
│  │  ├─ SpeechService.cs        SAPI 本地语音合成
│  │  └─ DictationEngine.cs      听写队列（随机 / 顺序 / 上一个下一个）
│  └─ Views/
│     ├─ UiKit.cs                控件工厂、扁平按钮
│     └─ DictationPanel.cs       主面板
├─ samples/                      示例词库 + 示例 docx
├─ docs/词库格式.md               JSON 格式说明
├─ tools/pack.ps1                构建 + 打包 + 可选安装
└─ tests/
   ├─ ParserTests/               行解析 / 导入 / json / 队列（53 项断言，无 UI 依赖）
   ├─ UiSmoke/                   语音引擎冒烟 + 面板渲染成 PNG
   └─ HostUiSmoke/               真实构造宿主控件，验证按钮与弹窗外壳
```

## 测试

```powershell
# 逻辑测试（53 项）
dotnet run --project tests/ParserTests

# 预览某个 docx / txt 会解析成什么
dotnet run --project tests/ParserTests -- "samples\示例词表.docx"

# 语音 + 面板渲染（输出 PNG 到 bin\...\shots\）
dotnet run --project tests/UiSmoke

# 宿主控件集成（ToolbarImageButton / PopupShellContent）
dotnet run --project tests/HostUiSmoke
```

## 已知限制

- 只支持 `.docx`，旧版 `.doc` 请在 Word 里另存为 `.docx`
- 朗读语言按文本内容自动判断（含中文用中文语音），不支持逐条手工指定语音
- 面板宽度固定 496px，未做窄屏自适应
- 弹窗关闭后再打开会保留上次进度（这是有意的，方便课中被打断后继续）
