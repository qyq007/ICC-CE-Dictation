# 听写助手 · ICC-CE 插件

语文 / 英语课堂听写插件，为 [ICC-CE（InkCanvasForClass）](https://docs.iccce.ink/cn/dev/plugin/overview) 开发。
工具栏上多一个「听写」按钮，点开是**独立的听写窗口**：本地语音合成念词、分学科词库、
像插件市场一样可切换的词库源、大屏准备 / 跟读投影、docx / txt 一键导入、结束后按报读顺序导出 txt。

![听写窗口](docs/images/panel-english.png)

---

## 先看这里

**这是一份「怎么用 + 怎么一起改」的入口。** 三件事按顺序放：

| 你想做什么 | 去哪儿 |
| --- | --- |
| **装上用** | 插件市场搜「听写助手」，或把 `dist\IccCeDictation-net10.icpx` 丢进 `<ICC-CE>\PluginPackages\` 重启（[跳转](#安装)） |
| **报 bug / 提需求 / 改代码** | 直接来插件仓库提 [Issue](https://github.com/qyq007/ICC-CE-Dictation/issues) 或 PR —— **这个插件欢迎任何人来完善**（[跳转](#参与完善欢迎pr)） |
| **加词库、改词表** | 提 PR 到词库仓库 [Dictation-wordbank](https://github.com/qyq007/Dictation-wordbank)，合进去就自动进官方源（[跳转](#词库数据放在另一个仓库)） |

### 参与完善：欢迎 PR

插件不大，能改的地方很多，往下这些都缺人做：

- **词库**：某本教材少一个单元、译义不准、多了脏词 —— 词库仓库提 PR 就行，不用碰代码
- **新功能**：新的报读方式、导出格式（比如按错词重听）、更多 TTS 引擎的预设模板
- **界面与小毛病**：高 DPI 下某处对不齐、某个窗口在特定分辨率下摆错位置
- **兼容性**：ICC-CE 新版 API 变化、不同 Windows 版本上的语音 / 窗口层级差异
- **文档**：README 里说不清的地方，直接改文字也算贡献

流程很短：

1. fork 本仓库，从 `main` 拉一个分支（`feat/xxx`、`fix/xxx`、`words/xxx`）
2. 改完先跑一遍测试（见 [构建与测试](#构建与测试)），逻辑改动请补 `tests/ParserTests` 的断言
3. 提 PR 说清「为什么改」「怎么验证的」，附一张界面截图最好
4. 小而专注的 PR 合并最快；一次塞进五个不相关改动会被要求拆开

> 只改词库内容的 PR 请提到词库仓库，那边有自动校验 + 自动合并，比插件仓库快得多。

---

## 功能

| 需求 | 实现 |
| --- | --- |
| 分学科指定单词源 JSON | 英语 / 语文各自记一个「源 + 词库」，切换学科时词库、语音、语言一起切 |
| 词库源像插件市场 | 一个 `index.json` 就是一个源，语文和英语放在同一个源里按学科过滤；内置两个**只读官方源**（快速访问走虚拟主机镜像、慢速访问走词库仓库的 GitHub Release，内容相同只差取数路径），用户可自建源并在所有源之间切换 |
| 词库按目录分级 | 词库可以按「版本 / 年级 / 单元」分目录，面板点「词库」框弹出文件树（`人教版 / 八年级 / Unit 1`），带搜索、双击直接打开；层级来自索引里的 `group`，平铺的词库照旧 |
| 用户上传自己的 json | 「本地 json…」选文件即导入（副本存进插件配置目录）；也能从 docx / txt 导入后另存 |
| 词库自带播报模式 / 格式 | 词库里的 `settings` 可指定报读方式、显示格式、遍数、间隔、语速，载入即生效 |
| 主界面显示听写组件 | 浮动工具栏「听写」按钮；点一下开**独立的 Windows 窗口**（自带标题条、可拖动、可缩放、任务栏有图标），不再住进宿主的弹层。关窗只是收起，词和进度都留着，再点按钮原样回来 |
| 弹窗不会被主界面挡住 | 词库源管理、选择词库改成**面板内的抽屉**（`PanelSheet`）：同一个窗口里的两块内容，宿主再怎么置顶也压不到，不存在抢 Z 序；文件选择框临时禁用宿主主窗口（标准模态），关掉立刻恢复。**没有任何定时器去改窗口层级** |
| 添加源不被挤出面板 | 「添加源…」把抽屉切成**独立一页**（列表页同时收起，不再往下叠加高度），保存/取消始终在可视区；抽屉内容另有滚动兜底，面板再矮也裁不到按钮 |
| 输入框光标与文字对齐 | 输入框统一由 `UiKit.Input()` 造：显式空 `Style` 隔住宿主的隐式 TextBox 样式（那套会改 Padding/字号，是光标错位的主因）、`VerticalContentAlignment=Center`、`TextFormattingMode=Display`，高 DPI 下也不飘 |
| 报听写时调用本地语音合成 | Windows 自带 SAPI 5（`SAPI.SpVoice`），零外部依赖，离线可用；也可以在「TTS 引擎…」里换成自己下载的 TTS 程序（edge-tts / piper / ChatTTS…），配置可导入导出 |
| 随机顺序听写 | 「随机顺序」开关，整轮洗牌且新一轮不与上一轮末尾重复；关掉即按词库原顺序 |
| 切换中英文听写 | 「英语 / 语文」切换；中英文混排时按文本自动换语音 |
| 自动从 docx / txt 读取英文-中文 | 「从 docx / txt 导入…」，支持表格、序号、多种分隔符、GB18030 编码，自动去重 |
| 指定是否显示文字 | 「显示」四档：`文字` / `文字+释义` / `仅释义` / `不显示`（盲听） |
| 大屏 / 跟读 | 「大屏 / 跟读…」开一个可全屏的投影窗口：准备模式把整块屏切成**列 × 行**的词格墙、按页翻（字大格少、字小格多，格子里的字自动顶到最大）；跟读模式左边 5 个词滚动、右边当前词放到最大并朗读，遍数 / 间隔可调；缩放 60%~300%，F11 全屏 |
| 默写结束后按顺序导出 txt | 一轮结束自动导出（可关），也可随时点「导出本次 txt」；导出的是**实际报读顺序**，一行一个词，制表符后跟释义，方便直接贴进 Excel 或打印答案 |

其他细节：

- 报读四档：`原文` / `释义`（听中文写英文）/ `原文+释义`（中英各读一遍）/ `拼读`（`apple, A P P L E`）
- 每个词可重复朗读 1~3 遍，词间间隔 2~15 秒可调，读完自动跳下一个（可关）
- 语速 −10~+10 可调，语音可在已安装的中英文语音里任选，带「试听」
- 「重读 / 上一个 / 下一个」随时手动干预
- 词库源内容本地缓存，断网照用；点「刷新」才强制联网
- 设置、词库都自动保存，下次打开保持上次状态

---

## 环境要求

- Windows 10 / 11
- ICC-CE **1.8.x**（.NET 10）→ 用 `net10` 包
- ICC-CE **1.7.x**（.NET 6）→ 用 `net6` 包（构建时加 `-p:IccTfm=net6`）

> 插件与宿主同进程运行，**必须**与宿主的大版本一致，否则不会加载。
> 两个包同一份源码，只有目标框架和 `MinHostVersion` 不同（`pack.ps1` 会自动改）。

---

## 安装

### 方式一：插件市场（推荐）

ICC-CE 主界面 → 插件市场 → 搜「听写助手」→ 安装。

市场里的条目维护在插件索引仓库 [qyq007/PluginIndex](https://github.com/qyq007/PluginIndex)，
对应文件 [`index/plugins/com.iccce.dictation.yml`](https://github.com/qyq007/PluginIndex/blob/main/index/plugins/com.iccce.dictation.yml)；
下载地址指向本仓库 Release 里的 `com.iccce.dictation.icpx`。

> 你的市场里搜不到、或者版本比这里旧：说明索引还没同步，用方式二装即可。

### 方式二：手动装 `.icpx`

1. 下载 Release 里的 `com.iccce.dictation.icpx`（或本地构建出的 `dist\IccCeDictation-net10.icpx`）
2. 丢进 `<ICC-CE 目录>\PluginPackages\`，重启主程序

### 方式三：解包放目录

把包内三个文件复制到 `<ICC-CE 目录>\Plugins\com.iccce.dictation\`，重启主程序：

```
manifest.json
IccCeDictation.dll
IccCeDictation.deps.json
```

重启后浮动工具栏会出现「听写」按钮（图标是蓝色声波柱）。

---

## 构建与测试

```powershell
cd E:\Documents\GitHub\ICC-CE-Dictation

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

测试：

```powershell
# 逻辑测试（249 项断言，无 UI 依赖）
dotnet run --project tests/ParserTests

# 预览某个 docx / txt 会解析成什么
dotnet run --project tests/ParserTests -- "samples\示例词表.docx"

# 探测一个词库源（排查老师那边的源为什么载不进来）
dotnet run --project tests/ParserTests -- --source "https://你的域名/index.json"
dotnet run --project tests/ParserTests -- --source "D:\共享词库" --refresh

# 语音 + 面板渲染（输出 PNG 到 bin\...\shots\，74 项）
dotnet run --project tests/UiSmoke

# 宿主控件集成（ToolbarImageButton / 听写独立窗口）
dotnet run --project tests/HostUiSmoke

# 对话框层级（真开窗口，查 Owner 与 Z 序；需要有桌面会话）
dotnet run --project tests/DialogSmoke
```

改代码前请至少让 `ParserTests` 全绿；动窗口 / 层级相关的东西，把 `DialogSmoke`、`HostUiSmoke` 也跑一遍。

---

## 使用

1. 点工具栏「听写」，弹出窗口
2. 选学科（英语 / 语文）
3. 选「源」→ 选「词库」。第一次用会看到内置示例词库；没有配置官方源时用本地文件即可
4. 决定「显示」档位与「报读」方式（词库里写了就自动套用）
5. 点「开始听写」

### 面板控件

| 控件 | 作用 |
| --- | --- |
| 源 | `本地文件` / 官方源 · 快速访问 / 官方源 · 慢速访问 / 自己添加的源 |
| 刷新 | 强制联网更新当前源的索引与词库 |
| 管理源… | 添加、编辑、停用、删除自己的源（官方源只读） |
| 词库 | 当前源里符合本学科的词库 |
| 本地 json… | 选一个 json 导入（副本存进配置目录） |
| 随机顺序 | 洗牌；关掉按词库顺序 |
| 自动下一个 | 读完自动跳词；关掉则读完停住，手动点「下一个」 |
| 每词朗读 / 间隔 | 1~3 遍；2~15 秒 |
| 报读 | `原文` / `释义` / `原文+释义` / `拼读` |
| 显示 | `文字` / `文字+释义` / `仅释义` / `不显示` |
| 语速 | −10 慢 ~ +10 快 |
| 语音 | 当前语言的可用语音，可「试听」 |
| TTS 引擎… | 切换系统语音 / 外部 TTS 程序（见 [语音](#语音)） |
| 打开词库文件夹 | 直达配置目录，方便手工编辑 json |
| 结束后导出 txt | 勾上后，一轮听写结束自动按报读顺序导出 |
| 大屏 / 跟读… | 打开投影窗口（准备 / 跟读两种模式） |
| 导出本次 txt | 手动导出本轮已报读的词条 |
| 打开导出文件夹 | 直达 `<配置目录>\exports` |

### 大屏 / 跟读

投影窗口和面板共用同一个听写队列，所以大屏里翻到第几个，关掉后面板就在第几个。

| 项 | 说明 |
| --- | --- |
| 准备模式 | 整块屏铺成「列 × 行」的词格（序号 / 原文 / 释义），一屏放满就翻页；列数行数由**字号和窗口大小**自动算（字号调大→一格更大、一页更少），格子里的字在字号基础上自动顶到刚好塞满；当前词浅蓝高亮并自动翻到它所在页；**点任意词直接跳到那里** |
| 跟读模式 | 左边 5 个词的滚动列（当前词在正中、放大加粗），右边当前词按可用空间放到最大，下面跟释义；右下角显示进度 |
| 开始跟读 | 逐词朗读 → 停 `间隔` 秒 → 下一个，读完提示「跟读完成」；再点一次是暂停 |
| 每词 / 间隔 | 1~3 遍、2~15 秒，跟读模式独立于面板的设置 |
| 释义 | 跟读模式大字下面是否显示释义 |
| 字号 / 缩放 | 60% ~ 300%，顶栏 `−` `+` 或 `Ctrl + 滚轮`；准备模式决定一页放多少格（字越大格越少、页越多），跟读模式影响左列与副标题，主词始终铺满右侧 |
| 置顶 | 默认开。打开时**让宿主主窗口临时退出置顶层**（用宿主的 `IWindowService`，不是两边抢 Z 序），再补一道守卫：采样窗口五处，被本进程的窗口压住才提回来一次（连续 3 次退避到 3 秒）；关掉大屏时把置顶状态还回去。讲课时要切到别的软件可以临时关掉「置顶」（状态会记住） |
| 大屏打开时 | **把听写窗口收起来**（只是隐藏，词和进度都在），浮动栏保持原位；关掉大屏后窗口自动回来 |
| 主界面仍然可用 | 大屏和听写窗口都是**非模态**打开的（不用 `ShowDialog`，那会把同线程顶层窗口一起禁用），主界面照常能写字、翻页，也随时能关；关掉主界面时插件窗口跟着关，不会把进程拖住 |
| 面板不会被挡住 | 听写窗口的 Owner 是宿主主窗口、默认置顶（标题条「钉住」可关），被本进程的窗口压住时 0.7 秒内自动提回；大屏开着时点「听写」，窗口直接压在大屏之上（大屏守卫让位），关掉面板后大屏自动回来 |
| 全屏 | 按钮或 `F11`；`Esc` 退出全屏（已经不在全屏时 `Esc` 关窗）。全屏会藏起顶栏，屏幕最下方（原任务栏位置）浮出控制条：`上一个` `下一个` `开始跟读` `退出全屏` `关闭`；同时把宿主浮动栏收纳到屏幕边缘，整块屏留给词格 |
| 翻页 | 准备模式页脚 `上一页` / `下一页`，或 `PageUp` / `PageDown`、鼠标滚轮；`Home` / `End` 跳第一个 / 最后一个词 |
| 键盘 | `←` `→` 上/下一个（会带着翻页），`空格` 开始/暂停跟读，`F11` 全屏，`Esc` 退全屏 / 关窗 |

![大屏 · 准备](docs/images/bigscreen-prepare.png)

### 默写结束后导出

- 勾上「结束后导出 txt」（默认开），一轮走完自动写一份；也可随时点「导出本次 txt」
- 导出的是**实际报读顺序**，不是词库原始顺序——和学生在纸上写的顺序对得上
- 只导到当前进度：中途停下再导出，就是已经报读的那几条
- 文件在 `<配置目录>\exports\听写-<词库名>-<时间>.txt`，UTF-8 带 BOM，一行一个词：

```
# 八年级英语 Unit 1
# 来源：https://qiyiqi.gt.tc/projects/Dictation-wordbank/wordbanks/english/人教版/八年级/unit1.json
# 索引：https://qiyiqi.gt.tc/projects/Dictation-wordbank/wordbank/index.json
# 2026-12-09 23:40 · 共 22 条 · 顺序同听写
1. anyone	任何人
2. anywhere	任何地方
3. wonderful	精彩的；绝妙的
```

- 抬头会写清这次用的词库 json 从哪儿来：「来源」是 json 地址（远程链接，或本地词库的绝对路径），
  「索引」是它所属的词库源 `index.json`；本地词库 / 不重复时自动省掉对应那行

---

## 词库

### 词库 JSON

```json
{
  "name": "八年级上册 Unit 1",
  "subject": "english",
  "language": "en-US",
  "settings": {
    "promptMode": "text",
    "displayMode": "text-translation",
    "repeatCount": 1,
    "intervalSeconds": 5
  },
  "items": [
    { "text": "anyone", "translation": "任何人", "hint": "pron." },
    { "text": "wonderful", "translation": "精彩的；绝妙的", "hint": "adj." }
  ]
}
```

`text` 是要听写的内容，`translation` 是释义，`hint` 是备注（可省）。
`settings` 可选，写了就在载入时套用。根节点直接写数组、词条写成 `"apple 苹果"` 字符串、
用 `word`/`meaning` 之类的别名字段也都能读。

- 完整字段表、别名、可简化写法、导入规则 → **[docs/词库格式.md](docs/词库格式.md)**
- 怎么发一个词库源、官方源地址怎么配、`base` 怎么用 → **[docs/词库源.md](docs/词库源.md)**
- 官方词库怎么加、PR 自动审批、镜像包怎么上传 → **[docs/词库仓库.md](docs/词库仓库.md)**（数据在独立仓库）
- 老师用的 JSON 生成器 → **[web/index.html](web/index.html)**（单文件，可直接托管；
  同一份内容也部署在词库仓库根目录，另有纯文本版 **[web/index.md](web/index.md)**，方便贴到文档站或公众号）
- 示例：`samples/english.json`、`samples/chinese.json`、`samples/示例词表.docx`、
  `samples/source/`（一个完整的源目录，含 index.json 与 books/）

![JSON 生成器](docs/images/generator.png)

### 做一个词库源

```
你的网站 / 共享目录
├─ index.json
└─ books/
   ├─ en-8a-unit1.json
   └─ zh-7a-unit1.json
```

`index.json`：

```json
{
  "name": "示例词库源",
  "settings": { "displayMode": "hidden", "intervalSeconds": 8 },
  "books": [
    { "id": "en-8a-unit1", "name": "八年级上册 Unit 1", "subject": "english",
      "count": 12, "url": "wordbanks/english/en-8a-unit1.json" },
    { "id": "zh-7a-unit1", "name": "七年级上册 第一单元", "subject": "chinese",
      "count": 10, "url": "wordbanks/chinese/zh-7a-unit1.json" }
  ]
}
```

`settings` 是这个源所有词库的默认值，词库自己的 `settings` 可以覆盖它。
`base` 可选，用来把相对地址指到别的根（官方慢速源的索引放在 Release 里，就靠它指到 raw）。

官方两个源的内容完全一样，只是取数路径不同：快速访问走作者自建的虚拟主机镜像站（手动上传），
慢速访问直接读词库仓库 Release 里的索引。地址在
`src/IccCeDictation/Services/OfficialSources.cs` 顶部改（`MirrorRoot` / `SlowIndexUrl`），
改完重新打包；用户在界面上改不动它。

快速源现在是 `https://qiyiqi.gt.tc/projects/Dictation-wordbank/wordbank/`。免费虚拟主机会给每个请求先回一段 JS 验证页，
插件用 `Services/MirrorGuard.cs` 把那段页面的 AES 解出 `__test` cookie 再取一次，用户无感；
算不出来时只影响快速源，慢速源照常可用。

![词库源管理](docs/images/source-manager.png)

### 词库数据放在另一个仓库

词库数据不在本仓库，在 **[Dictation-wordbank](https://github.com/qyq007/Dictation-wordbank)**：
那边管 `wordbanks/`、索引脚本、PR 自动审批和镜像包，本仓库只负责读它的索引。

拆开的原因是两边节奏不一样：插件发版看代码，词库改一个词就该立刻生效。
**只加词 / 改译义的改动请提到词库仓库**，那边 PR 会自动校验并自动合并，不用等发版。

---

## 语音

默认用 Windows 自带的 **SAPI 5**（`SAPI.SpVoice`），不需要联网、不需要装任何运行时。

系统里有哪些语音，面板的「语音」下拉框会列出来（只列当前语言匹配的）。如果只有一种语言：

- 中文语音：`设置 → 时间和语言 → 语音 → 添加语音 → 中文（简体）`
- 英文语音：同上，选 `English (United States)`

典型系统自带 `Microsoft Huihui Desktop`（中文）和 `Microsoft Zira Desktop`（英文）。

### 接更好的 TTS（通用格式）

系统语音音色一般。面板「语音」右边有个 **「TTS 引擎…」**，可以换成任何**能按命令行合成音频**的 TTS：

| 项 | 说明 |
|---|---|
| 引擎 | 「系统语音（SAPI）」/「外部 TTS 程序」二选一 |
| 程序 | exe 完整路径，或 PATH 里的命令名（如 `edge-tts`） |
| 参数模板 | 用占位符描述怎么调它（见下表） |
| 音频格式 | 程序实际吐出的扩展名：`mp3` / `wav` / `m4a` |
| 超时 | 在线语音慢就调大（默认 60 秒） |

占位符：

| 占位符 | 替换成 |
|---|---|
| `{text}` | 要读的文本（**自带引号**，直接写 `--text {text}` 即可） |
| `{voice}` | 语音名（含空格时自动加引号） |
| `{out}` | 输出音频的临时路径（自带引号） |
| `{rate}` / `{ratePct}` | 语速 −10~10 / `+30%` 这种百分比写法 |
| `{volume}` / `{lang}` | 音量 0~100 / `zh-CN`、`en-US` |

例子（edge-tts，音色比系统语音好很多）：

```
程序：edge-tts
参数：--voice {voice} --text {text} --write-media {out}
格式：mp3
语音：zh-CN-XiaoxiaoNeural（留空则用这个默认值）
```

piper 这类「从标准输入读文本」的程序，参数模板写不了管道，先写个 `run-piper.cmd` 包一层，再把 `.cmd` 填到「程序」里。

**配置可导入导出**：抽屉底部的「导出配置…」会生成一个 `tts-profile.json`（引擎、程序、模板、格式、超时、语音名），
发给同事或拷到别的电脑上「导入配置…」就能直接用。外部引擎没填程序时会自动退回系统语音，不会一读就报错。

![TTS 引擎](docs/images/panel-tts.png)

---

## 为什么这样实现

几个和 SDK 约束直接相关的设计决定，改代码前值得先看一眼：

**1. 不带任何第三方 DLL。**
`.icpx` 只允许 `manifest.json` + 入口 dll + `deps.json`，第三方库根本装不进去。所以：

- JSON 用 `System.Text.Json`
- docx 用 `System.IO.Compression` + `System.Xml.Linq` 直接读 `word/document.xml`
- 网络用 `System.Net.Http`（BCL 自带）
- 语音走 COM 互操作调 SAPI（`System.Speech` 是 NuGet 包、WinRT 投影会引入被明令禁止的
  `Microsoft.Windows.SDK.NET.dll`，都不能用）

**2. UI 全部用代码构建，没有 XAML。**
插件由宿主在独立的 `AssemblyLoadContext` 里加载，XAML 的 BAML / `pack://` 资源定位在那种场景下
容易出问题。纯代码构建最稳。

**3. 「主界面上的组件」= 工具栏按钮 + 独立窗口。**
SDK 不暴露 `MainWindow`，往工具栏放东西只有 `RegisterToolbarItem` 一条正规路径。
`ViewFactory` 返回宿主自己的 `ToolbarImageButton`（按钮样式、横竖排、紧凑模式都和内置按钮一致），
但**不提供 `PopupContentFactory`**：一旦提供，宿主就会把面板塞进它自己的 TOPMOST 弹层里，
于是主界面、浮动栏、弹层三个置顶的东西在同一层里互相压——这就是「啥都要挡」的根源。
按钮的点击由插件自己接（`PreviewMouseUp` + `handledEventsToo`），直接开独立窗口。
`GetMainView()` 返回 `null`：面板已经归窗口所有，再交给宿主会被从窗口里拽走（WPF 元素只能有一个父级）。

**4. SAPI 固定在一条 STA 线程上。**
语音对象在那条线程创建并跑 `Dispatcher.Run()`，所有调用 marshal 过去，避免 COM 单元问题。
朗读用异步标志 + 轮询 `RunningState`：先等它真的进入「正在朗读」（异步朗读有启动延迟），
再连续两次读到空闲才算读完（多词短语中间的停顿不会误判）。

**5. 官方源不进配置文件。**
官方源写死在 `OfficialSources`，运行时与用户源合并成列表。这样「用户改不动官方源」是结构上成立的，
不是靠界面禁用按钮；配置里伪造 `official-` 前缀的源会在读取时被丢弃。

**6. 缓存优先、手动刷新。**
远程索引和词库都落盘到 `sources\<源Id>\`，默认读缓存，点「刷新」才强制联网。
课堂上网络不可靠，宁可给旧词库也不能转圈。

**7. 插件的窗口 Owner 一律是「宿主主窗口」，长窗口一律非模态，层级靠"借"不靠"抢"。**
听写面板以前住在宿主的 `Popup` 里（实测 exstyle `0x8000088` = TOPMOST|TOOLWINDOW|NOACTIVATE），
面板自己的 HWND 就是那个浮层。把窗口挂在浮层上有两个必然的坏结果：浮层一关/一藏，被它拥有的窗口跟着消失；
浮层一弹出来又永远压在上面——怎么改 Owner、怎么加定时器都只是缓解。
现在听写面板搬进独立窗口，所有插件窗口的 Owner 都取宿主主窗口
（插件与宿主同进程，`Process.MainWindowHandle` 就是它；认准一次后按句柄缓存，窗口重建时再补设）。
再加上宿主的 `IWindowService`：大屏打开时让主窗口临时退出置顶层、全屏时把浮动栏收纳到屏幕边缘，
用完都还原。长窗口用 `Show()` 而不是 `ShowDialog()`（后者线程模态会禁用同线程顶层窗口，主界面就点不动、关不掉）。
最后一道守卫每 0.7 秒采样窗口五处，只有被**本进程**的窗口压住才补一次置顶（连续 3 次退避到 3 秒），
别的程序（PPT 放映、浏览器全屏）压上来不抢；听写窗口开着时，大屏的守卫让位。
这些事件订阅和守卫定时器每个窗口只接一次——窗口是 Hide / Show 复用的，否则叫一次多一层。

---

## 目录结构

```
ICC-CE-Dictation/
├─ src/IccCeDictation/
│  ├─ IccCeDictation.csproj      目标框架 / SDK 引用 / 打包开关
│  ├─ manifest.json              插件清单（Id、入口 dll、API 版本、作者、权限）
│  ├─ DictationPlugin.cs         入口：注册工具栏项、按钮点击 → 独立窗口
│  ├─ Models/
│  │  ├─ WordEntry.cs            词条 + 拼读 / 多段报读
│  │  ├─ WordBook.cs             词库 + 内嵌设置
│  │  ├─ WordBookSource.cs       源、索引、词库条目、内嵌设置模型
│  │  ├─ DictationModes.cs       报读模式 / 显示格式 / TTS 引擎的取值与别名
│  │  ├─ TtsProfile.cs          可导入导出的 TTS 配置（引擎 / 程序 / 模板 / 语音）
│  │  └─ DictationSettings.cs    设置（学科、源、开关、TTS）
│  ├─ Services/
│  │  ├─ TextLineParser.cs       「英文 中文」行解析
│  │  ├─ DocumentImporter.cs     txt / docx 导入
│  │  ├─ WordBookStore.cs        词库与设置的读写、源列表、示例词库
│  │  ├─ WordBookSourceService.cs 源索引 / 词库拉取、缓存、离线回退
│  │  ├─ OfficialSources.cs      两个官方源地址（发版前改这里）
│  │  ├─ SpeechService.cs        SAPI 本地语音合成 + 外部 TTS 程序（命令行 → 音频 → MediaPlayer）
│  │  ├─ DictationEngine.cs      听写队列（随机 / 顺序 / 上一个下一个 / 本轮顺序）
│  │  └─ DictationExporter.cs    按报读顺序导出 txt
│  └─ Views/
│     ├─ UiKit.cs                控件工厂、扁平按钮
│     ├─ DialogHost.cs           插件窗口的 Owner / 置顶守卫（无拉锯定时器）
│     ├─ PanelSheet.cs           面板内抽屉（源管理、选词库都嵌在这里）
│     ├─ DictationWindow.cs      听写独立窗口（标题条 / 钉住 / 位置记忆）
│     ├─ DictationPanel.cs       主面板（窗口内容）
│     ├─ BigScreenWindow.cs      大屏：准备 / 跟读（缩放、全屏）
│     ├─ BookPickerWindow.cs     按目录树选词库（也支持内嵌）
│     └─ SourceManagerWindow.cs  源管理（也支持内嵌）
├─ web/index.html                老师用的 JSON 生成器（单文件，可直接托管）
├─ samples/                      示例词库 / 示例 docx / 完整示例源
├─ docs/                         词库格式、词库源、词库仓库说明
├─ tools/pack.ps1                构建 + 打包 + 可选安装
└─ tests/
   ├─ ParserTests/               行解析 / 导入 / json / 源 / 队列 / 导出 / 设置清洗（249 项断言，无 UI 依赖）
   ├─ UiSmoke/                   语音引擎冒烟 + 面板、大屏、抽屉渲染成 PNG（含内嵌开合用例）
   ├─ HostUiSmoke/               真实构造宿主控件，验证按钮与弹窗外壳
   └─ DialogSmoke/               真开窗口查 Owner 与 Z 序，确认对话框不被面板挡住
```

---

## 数据与配置位置

```
<ICC-CE 目录>\PluginConfigs\com.iccce.dictation\
├─ dictation.settings.json   设置（学科、源、词库、语音、语速、开关状态）
├─ words\                    本地词库 / 导入的词库
│  ├─ english.json           示例（首次运行生成）
│  └─ chinese.json
├─ sources\                  源索引与词库缓存
│  ├─ official-fast\
│  ├─ official-slow\
│  └─ user-xxxxxxxx\
└─ exports\                  每轮听写导出的 txt（按报读顺序）
```

实际路径由宿主通过 `PluginConfigFolder` 提供，插件启动时会把它写进 `PluginLogs\` 的日志里，
排查时可以直接看日志。

---

## 已知限制

- 只支持 `.docx`，旧版 `.doc` 请在 Word 里另存为 `.docx`
- 朗读语言按文本内容自动判断（含中文用中文语音），不支持逐条手工指定语音
- 听写窗口默认摆在屏幕右侧，换显示器 / 拔投影后会重新摆位（记住的位置只在还落在桌面里时沿用）
- 源索引没有增量更新：判断是否有新版靠手动「刷新」
- 弹窗关闭后再打开会保留上次进度（这是有意的，方便课中被打断后继续）

---

## 作者与许可

- 作者：**qyq007** · [github.com/qyq007](https://github.com/qyq007)
- 仓库：[ICC-CE-Dictation](https://github.com/qyq007/ICC-CE-Dictation) ｜ 词库：[Dictation-wordbank](https://github.com/qyq007/Dictation-wordbank) ｜ 插件索引：[PluginIndex](https://github.com/qyq007/PluginIndex)
- 许可证：MIT（见 [LICENSE](LICENSE)）
- 用着有问题、或者想加东西：提 [Issue](https://github.com/qyq007/ICC-CE-Dictation/issues)，或者直接 [提 PR](#参与完善欢迎pr)
