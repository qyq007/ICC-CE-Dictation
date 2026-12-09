# 听写词库生成器

> 填好设置、粘贴词表，右边就是可以放进插件的 json。 —— ICC-CE 听写助手

在线版：[`index.html`](index.html)（单文件，零依赖，可直接托管到任意静态站点）

老师不需要懂 JSON。在左边把词表粘进去，右边自动生成文件，点「下载文件」或「复制 json」，
再在插件面板点「本地 json…」选中它，就能直接上课听写。

---

## 一、词库信息

| 界面字段 | 默认值 | 对应 json 字段 | 说明 |
| --- | --- | --- | --- |
| 词库名称 | `八年级上册 Unit 1` | `name` | 面板词库下拉里显示的就是它；留空会写成「未命名词库」 |
| 学科 | `英语` | `subject` | `english` / `chinese`，决定词库出现在哪个学科下 |
| 语言 / 语音 | `英文（en-US）` | `language` | `en-US` 或 `zh-CN`，决定用哪个语音朗读 |
| 备注（可选） | 空 | `description` | 例如「第 3 课时，共 20 词」；留空则整个字段不输出 |

切换「学科」时，页面会给一套更合适的默认值：选语文自动把语言切到 `zh-CN`、卡片显示切到「不显示」；
选英语则切回 `en-US` 与「文字」。已经手动改过的项不会被覆盖。

## 二、听写设置

这一块会写进 json 的 `settings`，**载入词库时插件自动套用**，老师不用每节课重调。

| 界面字段 | 可选项 | json 字段与取值 |
| --- | --- | --- |
| 报读什么 | 原文 / 释义 / 原文 + 释义 / 拼读（逐字母） | `promptMode`：`text` / `translation` / `both` / `spell` |
| 卡片显示 | 文字 / 文字 + 释义 / 仅释义 / 不显示 | `displayMode`：`text` / `text-translation` / `translation` / `hidden` |
| 每词朗读 | 1 遍 / 2 遍 / 3 遍 | `repeatCount`：`1` / `2` / `3` |
| 间隔 | 3 / 4 / **5** / 6 / 8 / 10 / 15 秒 | `intervalSeconds`：对应秒数 |
| 语速 | 很慢 / 慢 / **正常** / 快 / 很快 | `rate`：`-3` / `-2` / `0` / `2` / `4` |
| 随机顺序 | 勾选（默认勾上） | `randomOrder`：`true` / `false` |
| 自动下一个 | 勾选（默认勾上） | `autoAdvance`：`true` / `false` |

几个实际用法：

- **拼读**：报 `orange, O R A N G E`，适合英语字母听写；语文请用「原文」。
- **原文 + 释义**：先读英文再用中文读一遍释义，中英各用对应语音。
- **不显示**：卡片只显示 `• • •`，学生看不到答案；配合「仅释义」可以做成看中文写英文。
- **间隔**：给学生的书写时间。低年级建议 8～10 秒，英语单词 5 秒左右。

## 三、词表

一行一个词，直接粘贴或用「导入 txt」选文件（支持 `.txt` / `.csv`，按 UTF-8 读取）。

解析规则和插件里的 `TextLineParser` **完全一致**，所以网页里预览是什么样，插件里就是什么样：

| 写法 | 结果 |
| --- | --- |
| `apple 苹果` | 原文 `apple`，释义 `苹果` |
| `1. orange 橙子`、`(2) grape 葡萄` | 行首序号自动去掉 |
| `few⇥不多；很少` | 制表符分隔 |
| `most — 大多数；最多`、`most—大多数` | 破折号（—/–）紧贴也能拆 |
| `most - 大多数`、`most = 大多数` | 短横线、等号需要**两边带空格**才算分隔符 |
| `nothing：没有什么`、`apple,苹果` | 冒号、逗号分隔 |
| `apple苹果` | 中英直接连写也能拆开 |
| `apple⇥苹果⇥n.` | 三列时第三列当作词性备注，写进 `hint` |
| `苹果 apple` | 中文在前会自动对调成「原文 + 释义」 |
| `单词 释义`、`Unit 2`、`词汇表` | 表头/标题行，自动跳过 |
| 重复的词 | 按原文（不区分大小写）去重，只留第一次出现的 |

按钮：

- **生成 json** —— 立即刷新右侧结果（输入时也会自动刷新，有 250ms 防抖）
- **导入 txt** —— 从本地文件读入词表，替换当前内容
- **填入示例** —— 塞一份 10 个词的示例，方便先看效果
- **清空** —— 清掉词表

## 四、生成的 json

示例输入（点「填入示例」得到的那份）与默认设置，实际生成结果如下：

```json
{
  "schema": "iccce-dictation-book/1",
  "name": "八年级上册 Unit 1",
  "subject": "english",
  "language": "en-US",
  "settings": {
    "promptMode": "text",
    "displayMode": "text",
    "repeatCount": 1,
    "intervalSeconds": 5,
    "rate": 0,
    "randomOrder": true,
    "autoAdvance": true
  },
  "items": [
    { "text": "anyone", "translation": "任何人" },
    { "text": "anywhere", "translation": "任何地方" },
    { "text": "wonderful", "translation": "精彩的；绝妙的" },
    { "text": "few", "translation": "不多；很少" },
    { "text": "most", "translation": "大多数；最多" },
    { "text": "something", "translation": "某事；某物" },
    { "text": "nothing", "translation": "没有什么" },
    { "text": "everyone", "translation": "每人；人人" },
    { "text": "myself", "translation": "我自己" },
    { "text": "yourself", "translation": "你自己" }
  ]
}
```

（页面输出带完整缩进，这里为了紧凑把每个词条压成了一行，字段完全一致。）

统计行会同时报三个数：共 N 条、重复 N 条已忽略、跳过 N 行。上面这份是 **10 条 · 跳过 1 行**——
被跳过的那行是表头 `单词 释义`。没有释义的词条不会输出空的 `translation` 字段。

拿到 json 之后：

1. 放进插件的词库目录（面板里「本地 json…」旁边就有入口），或直接在面板点「本地 json…」选中它；
2. 想做成一个源给全校用，就把它和 `index.json` 一起传到你的网站，见[词库源](../docs/词库源.md)。

## 五、解析预览

表格实时列出解析结果：序号、原文、释义、备注。超过 200 条只显示前 200 条，标题旁会标注「前 200 条，共 N 条」——
导出与下载始终是全部词条，不受预览截断影响。

## 六、合并索引（维护者用）

页面顶部还有第二个标签页「合并索引」，直接访问 `index.html#index` 也能打开。给维护者用，
因为虚拟主机只能手动上传文件，改完词库得自己生成一份新的 `index.json`：

1. 把 `wordbanks/` 目录整个拖进去（也支持「选择文件夹」），非 json 文件自动忽略；
2. 每个文件按 `tools/build-wordbank-index.mjs --check` 的同一套规则校验，
   有问题标红并列出原因，有提醒（缺 `schema`、词条重复等）标黄；
3. 右侧生成 `index.json`，点「下载」；
4. 连同 `index.html`、`wordbanks/` 一起传到虚拟主机根目录，访问 `<域名>/index.json` 能看到 json 就成功。

文件名就是词库 Id；`subject`、`name`、`items` 必填。词库没变化时重复生成，`updated` 会沿用上一次的值，
不会产生无意义的改动。

---

## 附：字段速查

```text
name            词库名称（必填，留空写「未命名词库」）
subject         english | chinese
language        en-US | zh-CN
description     可选备注
settings        可选，载入时自动套用
  promptMode      text | translation | both | spell
  displayMode     text | text-translation | translation | hidden
  repeatCount     1 ~ 3
  intervalSeconds 1 ~ 60
  rate            -10 ~ 10（0 为正常）
  randomOrder     true | false
  autoAdvance     true | false
items           词条数组（必填）
  text            原文（必填）
  translation     释义（可选）
  hint            备注/词性（可选）
```

完整字段表、别名与更多写法见 [docs/词库格式.md](../docs/词库格式.md)。
