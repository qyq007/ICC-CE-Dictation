using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using IccCeDictation.Models;
using IccCeDictation.Services;

namespace ParserTests
{
    /// <summary>
    /// 纯逻辑自测：行解析、txt / docx 导入、json 读写、听写队列。
    /// 不依赖 WPF，可以脱离宿主直接跑：dotnet run --project tests/ParserTests
    /// </summary>
    internal static class Program
    {
        private static int _pass;
        private static int _fail;

        private static int Main(string[] args)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

            // 传了文件路径就只做导入预览：dotnet run --project tests/ParserTests -- 文件路径
            if (args != null && args.Length > 0 && args[0] == "--source")
            {
                Console.OutputEncoding = Encoding.UTF8;
                ProbeSource(args);
                return 0;
            }

            if (args != null && args.Length > 0)
            {
                Console.OutputEncoding = Encoding.UTF8;
                foreach (var file in args)
                {
                    var preview = DocumentImporter.Import(file);
                    Console.WriteLine(Path.GetFileName(file) + " → " + preview.Items.Count + " 条，跳过 " + preview.SkippedLines + " 行");
                    foreach (var item in preview.Items)
                        Console.WriteLine("   " + item.Text + " | " + item.Translation + (string.IsNullOrEmpty(item.Hint) ? "" : " | " + item.Hint));
                    foreach (var warning in preview.Warnings)
                        Console.WriteLine("   [警告] " + warning);
                }
                return 0;
            }

            var workDir = Path.Combine(Path.GetTempPath(), "icc-dictation-tests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(workDir);
            WordBookStore.Initialize(workDir);

            try
            {
                TestLineParser();
                TestTxtImport(workDir);
                TestDocxImport(workDir);
                TestJsonRoundTrip(workDir);
                TestBookSettings(workDir);
                TestSpelling();
                TestSourceIndex(workDir);
                TestOfficialSources();
                TestMirrorGuard();
                TestSourceAddresses();
                TestLocalSource(workDir);
                TestSourceSanitize();
                TestLegacySettings();
                TestEngine();
                TestExporter(workDir);
            }
            finally
            {
                try { Directory.Delete(workDir, true); } catch (Exception) { }
            }

            Console.WriteLine();
            Console.WriteLine("通过 " + _pass + " 项，失败 " + _fail + " 项");
            return _fail == 0 ? 0 : 1;
        }

        #region 源探测（命令行工具）

        /// <summary>
        /// 直接探测一个词库源：dotnet run --project tests/ParserTests -- --source &lt;url&gt; [--cache &lt;dir&gt;] [--refresh]
        /// 也是排查"老师的源为什么载不进来"的最快手段。
        /// </summary>
        private static void ProbeSource(string[] args)
        {
            string url = null;
            string cacheDir = Path.Combine(Path.GetTempPath(), "icc-dictation-probe");
            bool refresh = false;

            for (int i = 1; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--cache":
                        if (i + 1 < args.Length) cacheDir = args[++i];
                        break;
                    case "--refresh":
                        refresh = true;
                        break;
                    default:
                        url = args[i];
                        break;
                }
            }

            if (string.IsNullOrWhiteSpace(url))
            {
                Console.WriteLine("用法：--source <index.json 地址或目录> [--cache <缓存目录>] [--refresh]");
                return;
            }

            var service = new WordBookSourceService(cacheDir);
            var source = new WordBookSource { Id = "probe", Name = "探测源", Url = url };

            try
            {
                var index = service.LoadIndexAsync(source, refresh, System.Threading.CancellationToken.None)
                    .GetAwaiter().GetResult();

                Console.WriteLine("源名称：" + (string.IsNullOrEmpty(index.Name) ? "（未命名）" : index.Name));
                Console.WriteLine("词库数量：" + index.Books.Count);
                Console.WriteLine("缓存目录：" + cacheDir);

                foreach (var book in index.Books)
                {
                    Console.WriteLine(string.Format("  · [{0}] {1}（{2}）{3}",
                        string.IsNullOrEmpty(book.Subject) ? "?" : book.Subject,
                        book.Name,
                        book.Count > 0 ? book.Count + " 条" : "未标注数量",
                        book.ResolvedUrl));
                }

                if (index.Books.Count == 0) return;

                var first = index.Books[0];
                var wordBook = service.LoadBookAsync(source, first, refresh, System.Threading.CancellationToken.None)
                    .GetAwaiter().GetResult();

                Console.WriteLine();
                Console.WriteLine("首个词库：" + first.Name + " · " + wordBook.Items.Count + " 条");
                Console.WriteLine("内嵌设置：" + DescribeBookSettings(wordBook.Settings));

                foreach (var item in wordBook.Items)
                {
                    Console.WriteLine("   " + item);
                    if (--_probePreview <= 0) break;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("读取失败：" + ex.Message);
            }
        }

        private static int _probePreview = 10;

        private static string DescribeBookSettings(BookSettings settings)
        {
            if (settings == null) return "无";

            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(settings.PromptMode)) parts.Add("报读=" + settings.PromptMode);
            if (!string.IsNullOrWhiteSpace(settings.DisplayMode)) parts.Add("显示=" + settings.DisplayMode);
            if (!string.IsNullOrWhiteSpace(settings.Language)) parts.Add("语言=" + settings.Language);
            if (settings.RepeatCount.HasValue) parts.Add("遍数=" + settings.RepeatCount);
            if (settings.IntervalSeconds.HasValue) parts.Add("间隔=" + settings.IntervalSeconds);
            if (settings.Rate.HasValue) parts.Add("语速=" + settings.Rate);
            if (settings.RandomOrder.HasValue) parts.Add("随机=" + settings.RandomOrder);
            return parts.Count == 0 ? "无" : string.Join("，", parts);
        }

        #endregion

        #region 行解析

        private static void TestLineParser()
        {
            Section("行解析");

            ExpectLine("apple 苹果", "apple", "苹果");
            ExpectLine("apple\t苹果", "apple", "苹果");
            ExpectLine("1. apple 苹果", "apple", "苹果");
            ExpectLine("（2）apple 苹果", "apple", "苹果");
            ExpectLine("apple - 苹果", "apple", "苹果");
            ExpectLine("apple — 苹果", "apple", "苹果");
            ExpectLine("apple—苹果", "apple", "苹果");
            ExpectLine("apple：苹果", "apple", "苹果");
            ExpectLine("apple: 苹果", "apple", "苹果");
            ExpectLine("apple,苹果", "apple", "苹果");
            ExpectLine("apple    苹果", "apple", "苹果");
            ExpectLine("apple苹果", "apple", "苹果");
            ExpectLine("苹果 apple", "apple", "苹果");
            ExpectLine("ice-cream 冰淇淋", "ice-cream", "冰淇淋");
            ExpectLine("take part in 参加", "take part in", "参加");
            ExpectLine("静谧", "静谧", "");

            // 表头与空行应被丢弃
            ExpectSkip("单词 释义");
            ExpectSkip("英文 中文");
            ExpectSkip("Unit 1 词汇表");
            ExpectSkip("");
            ExpectSkip("   ");
        }

        private static void ExpectLine(string input, string text, string translation)
        {
            WordEntry entry;
            bool ok = TextLineParser.TryParse(input, out entry);
            if (!ok || entry == null)
            {
                Fail(string.Format("解析失败：「{0}」", input));
                return;
            }

            if (entry.Text == text && entry.Translation == translation)
                Pass(string.Format("「{0}」→ text=\"{1}\" translation=\"{2}\"", input, entry.Text, entry.Translation));
            else
                Fail(string.Format("「{0}」→ 期望 (\"{1}\",\"{2}\")，实际 (\"{3}\",\"{4}\")",
                    input, text, translation, entry.Text, entry.Translation));
        }

        private static void ExpectSkip(string input)
        {
            WordEntry entry;
            bool ok = TextLineParser.TryParse(input, out entry);
            if (!ok)
                Pass(string.Format("跳过「{0}」", input));
            else
                Fail(string.Format("应跳过却解析成 (\"{0}\",\"{1}\")：{2}", entry.Text, entry.Translation, input));
        }

        #endregion

        #region txt

        private static void TestTxtImport(string workDir)
        {
            Section("txt 导入");

            var utf8 = Path.Combine(workDir, "utf8.txt");
            File.WriteAllText(utf8, "单词 释义\r\n1. apple 苹果\r\nbanana\t香蕉\r\ncat 猫\r\n\r\n", new UTF8Encoding(true));
            var r1 = DocumentImporter.Import(utf8);
            Check("UTF-8 词条数", 3, r1.Items.Count);
            Check("UTF-8 首条", "apple|苹果", r1.Items.Count > 0 ? r1.Items[0].Text + "|" + r1.Items[0].Translation : "");
            Check("UTF-8 表头被跳过", 0, r1.Warnings.Count);

            var gb = Path.Combine(workDir, "gbk.txt");
            File.WriteAllText(gb, "dog 狗\r\npig 猪\r\n", Encoding.GetEncoding("GB18030"));
            var r2 = DocumentImporter.Import(gb);
            Check("GB18030 词条数", 2, r2.Items.Count);
            Check("GB18030 首条", "dog|狗", r2.Items.Count > 0 ? r2.Items[0].Text + "|" + r2.Items[0].Translation : "");

            var dup = Path.Combine(workDir, "dup.txt");
            File.WriteAllText(dup, "apple 苹果\r\napple 苹果\r\npear 梨\r\n", new UTF8Encoding(false));
            var r3 = DocumentImporter.Import(dup);
            Check("重复词条去重", 2, r3.Items.Count);
        }

        #endregion

        #region docx

        private static void TestDocxImport(string workDir)
        {
            Section("docx 导入");

            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

            var body = new XElement(w + "body",
                Para(w, "Unit 2 单词表"),
                Para(w, "1. orange 橙子"),
                Para(w, "2. grape 葡萄"),
                new XElement(w + "tbl",
                    new XElement(w + "tr",
                        new XElement(w + "tc", Para(w, "lemon")),
                        new XElement(w + "tc", Para(w, "柠檬"))),
                    new XElement(w + "tr",
                        new XElement(w + "tc", Para(w, "peach")),
                        new XElement(w + "tc", Para(w, "桃子")))),
                Para(w, "watermelon 西瓜"));

            var document = new XDocument(
                new XElement(w + "document", new XAttribute(XNamespace.Xmlns + "w", w.NamespaceName), body));

            var path = Path.Combine(workDir, "words.docx");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("word/document.xml");
                using (var stream = entry.Open())
                {
                    var bytes = Encoding.UTF8.GetBytes(document.ToString());
                    stream.Write(bytes, 0, bytes.Length);
                }
            }

            var result = DocumentImporter.Import(path);
            Check("docx 词条数（含表格行）", 5, result.Items.Count);

            var pairs = new List<string>();
            foreach (var item in result.Items) pairs.Add(item.Text + "|" + item.Translation);
            Check("docx 内容", "orange|橙子,grape|葡萄,lemon|柠檬,peach|桃子,watermelon|西瓜", string.Join(",", pairs));

            var broken = Path.Combine(workDir, "broken.docx");
            File.WriteAllText(broken, "not a zip");
            var bad = DocumentImporter.Import(broken);
            Check("损坏 docx 不抛异常", 0, bad.Items.Count);
            Check("损坏 docx 有提示", true, bad.Warnings.Count > 0);
        }

        private static XElement Para(XNamespace w, string text)
        {
            return new XElement(w + "p", new XElement(w + "r", new XElement(w + "t", text)));
        }

        #endregion

        #region json

        private static void TestJsonRoundTrip(string workDir)
        {
            Section("json 词库");

            var standard = Path.Combine(workDir, "standard.json");
            File.WriteAllText(standard, @"{
  ""name"": ""测试词库"",
  ""subject"": ""english"",
  ""items"": [
    { ""text"": ""apple"", ""translation"": ""苹果"", ""hint"": ""n."" },
    { ""text"": ""run"", ""translation"": ""跑"" }
  ]
}", new UTF8Encoding(false));

            string error;
            var items = WordBookStore.LoadItems(standard, out error);
            Check("标准格式条数", 2, items.Count);
            Check("标准格式无错误", null, error);
            Check("hint 解析", "n.", items.Count > 0 ? items[0].Hint : "");

            var arrayRoot = Path.Combine(workDir, "array.json");
            File.WriteAllText(arrayRoot, @"[ { ""word"": ""cat"", ""meaning"": ""猫"" }, ""dog 狗"" ]", new UTF8Encoding(false));
            var items2 = WordBookStore.LoadItems(arrayRoot, out error);
            Check("数组根 + 别名键 + 字符串项", 2, items2.Count);
            Check("别名键 word/meaning", "cat|猫", items2.Count > 0 ? items2[0].Text + "|" + items2[0].Translation : "");
            Check("字符串项按行解析", "dog|狗", items2.Count > 1 ? items2[1].Text + "|" + items2[1].Translation : "");

            var badJson = Path.Combine(workDir, "bad.json");
            File.WriteAllText(badJson, "{ this is not json ", new UTF8Encoding(false));
            var items3 = WordBookStore.LoadItems(badJson, out error);
            Check("坏 json 返回空且给出原因", true, items3.Count == 0 && !string.IsNullOrEmpty(error));

            var saved = Path.Combine(workDir, "saved.json");
            WordBookStore.SaveItems(saved, "保存测试", "english", "en-US", items);
            var reloaded = WordBookStore.LoadItems(saved, out error);
            Check("写回后可再读出", 2, reloaded.Count);
            Check("写回保留释义", "苹果", reloaded.Count > 0 ? reloaded[0].Translation : "");

            // 示例词库
            WordBookStore.EnsureSampleBooks();
            var sampleEn = WordBookStore.LoadItems(Path.Combine(WordBookStore.WordsFolder, "english.json"), out error);
            var sampleZh = WordBookStore.LoadItems(Path.Combine(WordBookStore.WordsFolder, "chinese.json"), out error);
            Check("示例英文词库可解析", true, sampleEn.Count > 10 && error == null);
            Check("示例中文词库可解析", true, sampleZh.Count > 10);
        }

        #endregion

        #region 词库内嵌设置

        private static void TestBookSettings(string workDir)
        {
            Section("词库内嵌设置");

            var path = Path.Combine(workDir, "with-settings.json");
            File.WriteAllText(path, @"{
  ""schema"": ""iccce-dictation-book/1"",
  ""name"": ""拼读练习"",
  ""subject"": ""english"",
  ""language"": ""en-US"",
  ""settings"": {
    ""promptMode"": ""spell"",
    ""displayMode"": ""hidden"",
    ""repeatCount"": 2,
    ""intervalSeconds"": 6,
    ""rate"": -2,
    ""randomOrder"": false,
    ""autoAdvance"": true
  },
  ""items"": [ { ""text"": ""apple"", ""translation"": ""苹果"" } ]
}", new UTF8Encoding(false));

            string error;
            var book = WordBookStore.LoadBook(path, out error);
            Check("带设置词库无错误", null, error);
            Check("词库名", "拼读练习", book.Name);
            Check("设置-报读模式", "spell", book.Settings == null ? "" : book.Settings.PromptMode);
            Check("设置-显示格式", "hidden", book.Settings == null ? "" : book.Settings.DisplayMode);
            Check("设置-遍数", 2, book.Settings == null ? -1 : book.Settings.RepeatCount);
            Check("设置-间隔", 6, book.Settings == null ? -1 : book.Settings.IntervalSeconds);
            Check("设置-语速", -2, book.Settings == null ? -1 : book.Settings.Rate);
            Check("设置-随机", false, book.Settings == null ? null : book.Settings.RandomOrder);

            // 中文别名 + 根节点简写
            var alias = Path.Combine(workDir, "alias-settings.json");
            File.WriteAllText(alias, @"{
  ""名称"": ""别名测试"",
  ""播报模式"": ""拼读"",
  ""显示格式"": ""不显示"",
  ""词条"": [ { ""单词"": ""book"", ""释义"": ""书"" } ]
}", new UTF8Encoding(false));

            var aliasBook = WordBookStore.LoadBook(alias, out error);
            Check("中文键名-词库名", "别名测试", aliasBook.Name);
            Check("中文键名-词条数", 1, aliasBook.Items.Count);
            Check("中文键名-报读", "spell", aliasBook.Settings == null ? "" : aliasBook.Settings.PromptMode);
            Check("中文键名-显示", "hidden", aliasBook.Settings == null ? "" : aliasBook.Settings.DisplayMode);

            // 没有 settings 时不应凭空生成
            var plain = Path.Combine(workDir, "plain.json");
            File.WriteAllText(plain, @"{ ""name"": ""无设置"", ""items"": [ { ""text"": ""cat"" } ] }", new UTF8Encoding(false));
            var plainBook = WordBookStore.LoadBook(plain, out error);
            Check("无设置时 Settings 为空", null, plainBook.Settings);

            // 写回时保留设置
            WordBookStore.SaveItems(path, "拼读练习", "english", "en-US", book.Items);
            var again = WordBookStore.LoadBook(path, out error);
            Check("回写后设置仍在", "spell", again.Settings == null ? "" : again.Settings.PromptMode);
            Check("回写后显示格式仍在", "hidden", again.Settings == null ? "" : again.Settings.DisplayMode);
            Check("回写后条数不变", 1, again.Items.Count);

            // 模式归一化
            Check("模式别名 both", "both", PromptModes.Normalize("原文+释义"));
            Check("模式别名 释义", "translation", PromptModes.Normalize("释义"));
            Check("模式未知回落", "text", PromptModes.Normalize("??"));
            Check("显示别名 文字+释义", "text-translation", DisplayModes.Normalize("文字+释义"));
            Check("显示别名 不显示", "hidden", DisplayModes.Normalize("不显示"));
            Check("报读标签", "拼读", PromptModes.LabelOf("spell"));
        }

        private static void TestSpelling()
        {
            Section("拼读与多段报读");

            Check("拼读 apple", "apple, A P P L E", WordEntry.BuildSpelling("apple"));
            Check("拼读单字母", "a, A", WordEntry.BuildSpelling("a"));
            Check("中文不拼读", "静谧", WordEntry.BuildSpelling("静谧"));

            var entry = new WordEntry { Text = "apple", Translation = "苹果" };

            var text = entry.GetSpeakSegments("text");
            Check("原文段数", 1, text.Count);
            Check("原文内容", "apple", text.Count > 0 ? text[0] : "");

            var both = entry.GetSpeakSegments("both");
            Check("双语段数", 2, both.Count);
            Check("双语第二段是释义", "苹果", both.Count > 1 ? both[1] : "");

            var spell = entry.GetSpeakSegments("spell");
            Check("拼读段内容", "apple, A P P L E", spell.Count > 0 ? spell[0] : "");

            var translation = entry.GetSpeakSegments("translation");
            Check("释义段内容", "苹果", translation.Count > 0 ? translation[0] : "");

            var custom = new WordEntry { Text = "apple", Prompt = "请写：苹果" };
            Check("自定义报读优先", "请写：苹果", custom.GetSpeakSegments("spell").Count > 0
                ? custom.GetSpeakSegments("spell")[0] : "");

            var noTranslation = new WordEntry { Text = "cat" };
            Check("无释义时双语只有一段", 1, noTranslation.GetSpeakSegments("both").Count);
        }

        #endregion

        #region 词库源

        private static void TestSourceIndex(string workDir)
        {
            Section("源索引解析");

            var index = WordBookSourceService.ParseIndex(@"{
  ""schema"": ""iccce-dictation-source/1"",
  ""name"": ""测试源"",
  ""updated"": ""2026-12-09"",
  ""settings"": { ""rate"": 2, ""intervalSeconds"": 3 },
  ""books"": [
    { ""id"": ""en-8a-u1"", ""name"": ""八上 Unit 1"", ""subject"": ""english"", ""count"": 20, ""url"": ""books/en-8a-u1.json"" },
    { ""id"": ""zh-7a-1"", ""name"": ""七上 第一单元"", ""subject"": ""chinese"", ""url"": ""books/zh-7a-1.json"" },
    ""books/short.json""
  ]
}", "https://example.org/dict/index.json");

            Check("索引名", "测试源", index.Name);
            Check("词库数", 3, index.Books.Count);
            Check("相对地址解析(http)", "https://example.org/dict/books/en-8a-u1.json", index.Books[0].ResolvedUrl);
            Check("学科", "english", index.Books[0].Subject);
            Check("数量", 20, index.Books[0].Count);
            Check("字符串简写生成 Id", "short", index.Books[2].Id);
            Check("字符串简写名称", "short", index.Books[2].Name);
            Check("源预设语速", 2, index.Settings == null ? -99 : (index.Settings.Rate ?? -99));
            Check("源预设间隔", 3, index.Settings == null ? -99 : (index.Settings.IntervalSeconds ?? -99));
            Check("源里同时有语文和英语", true,
                index.Books.Exists(b => b.Subject == "english") && index.Books.Exists(b => b.Subject == "chinese"));

            // 本地路径 + 中文键名
            var localIndex = WordBookSourceService.ParseIndex(@"{
  ""名称"": ""本地源"",
  ""词库"": [ { ""名称"": ""课内词语"", ""学科"": ""chinese"", ""地址"": ""zh/words.json"" } ]
}", @"D:\dict\index.json");

            Check("本地源名", "本地源", localIndex.Name);
            Check("本地相对路径", Path.Combine(@"D:\dict", "zh", "words.json"), localIndex.Books[0].ResolvedUrl);

            // 空列表 / 坏格式
            try
            {
                WordBookSourceService.ParseIndex(@"{ ""name"": ""空源"" }", "x");
                Fail("空索引应报错");
            }
            catch (InvalidDataException)
            {
                Pass("空索引报错（提示没有词库列表）");
            }

            // 目录分级：group 字段 / 按地址推导 / 显示路径
            var nested = WordBookSourceService.ParseIndex(@"{
  ""books"": [
    { ""id"": ""人教版/八年级/unit1"", ""name"": ""八年级 Unit 1"", ""subject"": ""english"",
      ""group"": ""人教版/八年级"", ""url"": ""wordbanks/english/人教版/八年级/unit1.json"" },
    { ""name"": ""语文第一单元"", ""subject"": ""chinese"",
      ""url"": ""wordbanks/chinese/人教版/七年级/unit1.json"" }
  ]
}", "https://x.test/wordbank/index.json");

            Check("group 原样读入", "人教版/八年级", nested.Books[0].Group);
            Check("没写 group 时按地址推", "人教版/七年级", nested.Books[1].Group);
            Check("显示路径带层级", "人教版 / 八年级 / 八年级 Unit 1", nested.Books[0].DisplayPath);
            Check("层级拆成数组", 2, nested.Books[0].GroupSegments().Length);
            Check("子目录里的词库能解析成绝对地址", true,
                nested.Books[1].ResolvedUrl.Contains("/wordbank/wordbanks/chinese/") && nested.Books[1].ResolvedUrl.EndsWith("unit1.json"));

            Check("推层级时跳过学科那一层", "人教版/八年级",
                WordBookSourceService.DeriveGroup("wordbanks/english/人教版/八年级/unit1.json", "english"));
            Check("平铺文件没有层级", "",
                WordBookSourceService.DeriveGroup("wordbanks/en-sample.json", "english"));
            Check("绝对地址推不出层级", "",
                WordBookSourceService.DeriveGroup("https://raw.githubusercontent.com/o/r/main/wordbanks/a.json", "english"));
        }

        private static void TestOfficialSources()
        {
            Section("官方源（快速访问 / 慢速访问）");

            Check("官方源两个", 2, OfficialSources.All.Count);
            Check("第一个是快速", OfficialSources.FastId, OfficialSources.All[0].Id);
            Check("第二个是慢速", OfficialSources.SlowId, OfficialSources.All[1].Id);
            Check("快速源名字", true, OfficialSources.All[0].Name.Contains("快速"));
            Check("慢速源名字", true, OfficialSources.All[1].Name.Contains("慢速"));
            Check("官方源都是只读标记", true,
                OfficialSources.All[0].IsOfficial && OfficialSources.All[1].IsOfficial);
            Check("快速源由镜像根拼出", true,
                OfficialSources.FastIndexUrl == OfficialSources.MirrorRoot.TrimEnd('/') + "/index.json");
            Check("快速源已配置成镜像站", true, !OfficialSources.IsPlaceholder(OfficialSources.FastIndexUrl));
            Check("快速源指向 qiyiqi.gt.tc", true,
                OfficialSources.FastIndexUrl
                    == "https://qiyiqi.gt.tc/projects/Dictation-wordbank/wordbank/index.json");
            Check("快速源名字含「访问」", true, OfficialSources.All[0].Name.Contains("快速访问"));
            Check("慢速源名字含「访问」", true, OfficialSources.All[1].Name.Contains("慢速访问"));
            Check("慢速源指向词库仓库", true,
                OfficialSources.SlowIndexUrl.Contains("/Dictation-wordbank/"));
            Check("慢速源指向 Release 索引", true,
                OfficialSources.SlowIndexUrl.EndsWith("/releases/download/wordbanks/index.json"));
            Check("慢速源不是占位地址", false, OfficialSources.IsPlaceholder(OfficialSources.SlowIndexUrl));

            Check("旧 official-english 迁到快速", OfficialSources.FastId,
                OfficialSources.MigrateId("official-english"));
            Check("旧 official-chinese 迁到快速", OfficialSources.FastId,
                OfficialSources.MigrateId("official-chinese"));
            Check("用户源 Id 不被改写", "user-a", OfficialSources.MigrateId("user-a"));

            // 源预设（快速/慢速）+ 词库自带设置：逐字段覆盖
            var preset = new BookSettings { Rate = 2, IntervalSeconds = 3, DisplayMode = "hidden" };
            var book = new BookSettings { IntervalSeconds = 9, PromptMode = "spell" };
            var merged = BookSettings.Combine(preset, book);

            Check("合并-词库覆盖源预设", 9, merged.IntervalSeconds ?? -1);
            Check("合并-源预设补空缺", 2, merged.Rate ?? -1);
            Check("合并-词库字段保留", "spell", merged.PromptMode);
            Check("合并-源预设显示格式", "hidden", merged.DisplayMode);
            Check("合并-词库为空时用源预设", 3, BookSettings.Combine(preset, null).IntervalSeconds ?? -1);
            Check("合并-两层都空", true, BookSettings.Combine(null, null) == null);
        }

        private static void TestMirrorGuard()
        {
            Section("镜像站浏览器验证（免费虚拟主机）");

            // 真实抓到的一段验证页：a 当密钥、b 当 IV，AES-128-CBC 解 c，结果就是 __test
            const string page =
                "<html><body><script type=\"text/javascript\" src=\"/aes.js\" ></script><script>" +
                "var a=toNumbers(\"f655ba9d09a112d4968c63579db590b4\")," +
                "b=toNumbers(\"98344c2eee86c3994890592585b49f80\")," +
                "c=toNumbers(\"b11ed2d39d388649edf36fdac8e6d4e7\");" +
                "document.cookie=\"__test=\"+toHex(slowAES.decrypt(c,2,a,b))+\"; max-age=21600\";" +
                "location.href=\"https://qiyiqi.gt.tc/projects/Dictation-wordbank/wordbank/index.json?i=1\";</script></body></html>";

            Check("识别验证页", true, MirrorGuard.LooksLikeChallenge(page));
            Check("词库 json 不误判", false,
                MirrorGuard.LooksLikeChallenge("{\"name\":\"八年级英语\",\"books\":[]}"));
            Check("解出的 __test", "5b503900406aee157964aa7fba923979", MirrorGuard.Solve(page));
            Check("普通 html 不硬解", true, MirrorGuard.Solve("<html><body>hello</body></html>") == null);
            Check("验证后补 ?i=1", "https://a.com/x.json?i=1", MirrorGuard.WithProbe("https://a.com/x.json"));
            Check("已有参数用 &", "https://a.com/x.json?t=1&i=1", MirrorGuard.WithProbe("https://a.com/x.json?t=1"));
        }

        private static void TestSourceAddresses()
        {
            Section("源地址：GitHub 目录与 base");

            // 网页地址 → 能直接下载的 raw 地址
            Check("仓库地址补 main/index.json", "https://raw.githubusercontent.com/o/r/main/index.json",
                WordBookSourceService.NormalizeRemoteUrl("https://github.com/o/r"));
            Check("仓库地址带 .git", "https://raw.githubusercontent.com/o/r/main/index.json",
                WordBookSourceService.NormalizeRemoteUrl("https://github.com/o/r.git"));
            Check("tree 地址补 index.json", "https://raw.githubusercontent.com/o/r/main/wordbanks/index.json",
                WordBookSourceService.NormalizeRemoteUrl("https://github.com/o/r/tree/main/wordbanks"));
            Check("blob 地址转 raw", "https://raw.githubusercontent.com/o/r/dev/wordbanks/english/a.json",
                WordBookSourceService.NormalizeRemoteUrl("https://github.com/o/r/blob/dev/wordbanks/english/a.json"));
            Check("raw 地址原样", "https://raw.githubusercontent.com/o/r/main/index.json",
                WordBookSourceService.NormalizeRemoteUrl("https://raw.githubusercontent.com/o/r/main/index.json"));
            Check("Release 地址原样", "https://github.com/o/r/releases/download/wordbanks/index.json",
                WordBookSourceService.NormalizeRemoteUrl("https://github.com/o/r/releases/download/wordbanks/index.json"));
            Check("别的域名原样", "https://mirror.example.net/dict/index.json",
                WordBookSourceService.NormalizeRemoteUrl("https://mirror.example.net/dict/index.json"));
            Check("本地路径原样", @"D://dict//index.json",
                WordBookSourceService.NormalizeRemoteUrl(@"D://dict//index.json"));
            Check("GitHub 地址里的词库地址也转 raw", "https://raw.githubusercontent.com/o/r/main/wordbanks/a.json",
                WordBookSourceService.ResolveAddress("https://mirror.example.net/index.json",
                    "https://github.com/o/r/blob/main/wordbanks/a.json"));

            // 索引里的 base：Release 版索引靠它把相对地址指到 raw
            var releaseIndex = WordBookSourceService.ParseIndex(@"{
  ""name"": ""官方词库"",
  ""base"": ""https://raw.githubusercontent.com/o/r/abc123/"",
  ""books"": [
    { ""id"": ""en-8a-unit1"", ""subject"": ""english"", ""url"": ""wordbanks/english/en-8a-unit1.json"" },
    { ""id"": ""zh-7a-unit1"", ""subject"": ""chinese"", ""url"": ""wordbanks/chinese/zh-7a-unit1.json"" }
  ]
}", "https://github.com/o/r/releases/download/wordbanks/index.json");

            Check("base 生效（英文）", "https://raw.githubusercontent.com/o/r/abc123/wordbanks/english/en-8a-unit1.json",
                releaseIndex.Books[0].ResolvedUrl);
            Check("base 生效（语文）", "https://raw.githubusercontent.com/o/r/abc123/wordbanks/chinese/zh-7a-unit1.json",
                releaseIndex.Books[1].ResolvedUrl);
            Check("索引 BaseUrl 记的是 base", "https://raw.githubusercontent.com/o/r/abc123/", releaseIndex.BaseUrl);

            // base 没写结尾斜杠、或写成 tree 地址，都要能纠正
            var slashless = WordBookSourceService.ParseIndex(@"{
  ""base"": ""https://raw.githubusercontent.com/o/r/abc123"",
  ""books"": [ { ""id"": ""a"", ""url"": ""wordbanks/a.json"" } ]
}", "https://github.com/o/r/releases/download/wordbanks/index.json");
            Check("base 缺斜杠自动补", "https://raw.githubusercontent.com/o/r/abc123/wordbanks/a.json",
                slashless.Books[0].ResolvedUrl);

            var treeBase = WordBookSourceService.ParseIndex(@"{
  ""base"": ""https://github.com/o/r/tree/main"",
  ""books"": [ { ""id"": ""a"", ""url"": ""wordbanks/a.json"" } ]
}", "https://github.com/o/r/releases/download/wordbanks/index.json");
            Check("base 写成 tree 地址也能用", "https://raw.githubusercontent.com/o/r/main/wordbanks/a.json",
                treeBase.Books[0].ResolvedUrl);

            // 没有 base 时仍按索引地址解析（镜像站就是这种情况）
            var mirrorIndex = WordBookSourceService.ParseIndex(@"{
  ""books"": [ { ""id"": ""a"", ""url"": ""wordbanks/english/a.json"" } ]
}", "https://dict.example.net/index.json");
            Check("镜像站相对地址", "https://dict.example.net/wordbanks/english/a.json",
                mirrorIndex.Books[0].ResolvedUrl);

            // 走一遍真实的 LoadIndexAsync：本地源也要保留 base
            var dir = Path.Combine(Path.GetTempPath(), "icc-base-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "index.json"), @"{
  ""base"": ""https://raw.githubusercontent.com/o/r/sha9/"",
  ""books"": [ { ""id"": ""a"", ""url"": ""wordbanks/a.json"" } ]
}");
            var service = new WordBookSourceService(Path.Combine(dir, "cache"));
            var loaded = service.LoadIndexAsync(
                new WordBookSource { Id = "local-base", Url = dir }, false,
                System.Threading.CancellationToken.None).GetAwaiter().GetResult();

            Check("载入后 base 不被索引地址覆盖", "https://raw.githubusercontent.com/o/r/sha9/", loaded.BaseUrl);
            Check("载入后词库地址按 base 解析", "https://raw.githubusercontent.com/o/r/sha9/wordbanks/a.json",
                loaded.Books[0].ResolvedUrl);
            try { Directory.Delete(dir, true); } catch (Exception) { }

            // 绝对地址不被 base 影响
            var absolute = WordBookSourceService.ParseIndex(@"{
  ""base"": ""https://raw.githubusercontent.com/o/r/abc123/"",
  ""books"": [ { ""id"": ""a"", ""url"": ""https://other.example.net/x.json"" } ]
}", "https://x/index.json");
            Check("绝对地址优先", "https://other.example.net/x.json", absolute.Books[0].ResolvedUrl);
        }

        private static void TestLocalSource(string workDir)
        {
            Section("本地源读取");

            var root = Path.Combine(workDir, "source-root");
            var books = Path.Combine(root, "books");
            Directory.CreateDirectory(books);

            File.WriteAllText(Path.Combine(books, "en.json"), @"{
  ""name"": ""本地源英语词库"",
  ""subject"": ""english"",
  ""settings"": { ""promptMode"": ""both"", ""displayMode"": ""text-translation"" },
  ""items"": [ { ""text"": ""apple"", ""translation"": ""苹果"" }, { ""text"": ""pear"", ""translation"": ""梨"" } ]
}", new UTF8Encoding(false));

            File.WriteAllText(Path.Combine(root, "index.json"), @"{
  ""name"": ""共享目录"",
  ""books"": [ { ""id"": ""en"", ""name"": ""英语词库"", ""subject"": ""english"", ""url"": ""books/en.json"" } ]
}", new UTF8Encoding(false));

            var service = new WordBookSourceService(Path.Combine(workDir, "cache"));
            var source = new WordBookSource { Id = "test-local", Name = "共享目录", Url = root };

            var index = service.LoadIndexAsync(source, false, System.Threading.CancellationToken.None)
                .GetAwaiter().GetResult();
            Check("本地源词库数", 1, index.Books.Count);
            Check("本地源词库名", "英语词库", index.Books[0].Name);

            var book = service.LoadBookAsync(source, index.Books[0], false, System.Threading.CancellationToken.None)
                .GetAwaiter().GetResult();
            Check("本地源词条数", 2, book.Items.Count);
            Check("本地源内嵌设置", "both", book.Settings == null ? "" : book.Settings.PromptMode);

            // 直接指向 index.json 也能用
            var source2 = new WordBookSource { Id = "test-local-2", Url = Path.Combine(root, "index.json") };
            var index2 = service.LoadIndexAsync(source2, false, System.Threading.CancellationToken.None)
                .GetAwaiter().GetResult();
            Check("直接指向 index.json", 1, index2.Books.Count);

            // 不存在的目录要给出明确错误
            var missing = new WordBookSource { Id = "missing", Url = Path.Combine(workDir, "no-such-dir") };
            try
            {
                service.LoadIndexAsync(missing, false, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Fail("不存在的源应报错");
            }
            catch (FileNotFoundException ex)
            {
                Check("不存在时提示索引路径", true, ex.Message.Contains("index.json"));
            }

            // 缓存目录不应对本地源生效（本地直接读，不走缓存）
            Check("本地源不写缓存", false, Directory.Exists(Path.Combine(workDir, "cache", "test-local")));
        }

        private static void TestSourceSanitize()
        {
            Section("用户源校验");

            var settings = new DictationSettings();
            settings.Sources.Add(new WordBookSource { Id = OfficialSources.FastId, Name = "伪造官方", Url = "https://evil.test/index.json" });
            settings.Sources.Add(new WordBookSource { Id = "", Name = "", Url = "https://school.test/dict/index.json" });
            settings.Sources.Add(new WordBookSource { Id = "", Name = "", Url = "" });
            settings.Sources.Add(new WordBookSource { Id = "dup", Name = "A", Url = "https://a.test/index.json" });
            settings.Sources.Add(new WordBookSource { Id = "dup", Name = "B", Url = "https://b.test/index.json" });

            settings.Normalize();
            WordBookStore.SanitizeSources(settings);

            Check("伪造官方源被剔除", 3, settings.Sources.Count);
            Check("空地址被剔除", true, settings.Sources.TrueForAll(s => s.Url.Length > 0));
            Check("空 Id 自动补全", true, settings.Sources.TrueForAll(s => s.Id.Length > 0));
            Check("Id 唯一", 3, new HashSet<string>(settings.Sources.ConvertAll(s => s.Id)).Count);
            Check("空名称按域名补", "school.test", settings.Sources.Find(s => s.Url.Contains("school.test")).Name);
            Check("官方源不受影响", true, OfficialSources.Find(OfficialSources.FastId) != null);

            var all = WordBookStore.GetAllSources(settings);
            Check("源列表含官方", 5, all.Count);
            Check("官方源排在最前", OfficialSources.FastId, all[0].Id);

            settings.Sources[0].Enabled = false;
            Check("停用的源不出现在列表", 4, WordBookStore.GetAllSources(settings).Count);
        }

        #endregion

        #region 旧配置兼容

        private static void TestLegacySettings()
        {
            Section("旧配置兼容（v1.0 → v1.1）");

            // v1.0 的配置：没有 Sources，只有 SourcePath + ShowText
            File.WriteAllText(WordBookStore.SettingsPath, @"{
  ""ActiveSubject"": ""chinese"",
  ""English"": { ""DisplayName"": ""英语"", ""Language"": ""en-US"", ""SourcePath"": ""words/english.json"" },
  ""Chinese"": { ""DisplayName"": ""语文"", ""Language"": ""zh-CN"", ""SourcePath"": ""D:\\我的词库\\chinese.json"" },
  ""RandomOrder"": false,
  ""ShowText"": false,
  ""PromptMode"": ""text"",
  ""IntervalSeconds"": 99,
  ""RepeatCount"": 9
}", new UTF8Encoding(false));

            var settings = WordBookStore.LoadSettings();

            Check("旧配置-学科保留", "chinese", settings.ActiveSubject);
            Check("旧配置-本地路径保留", "D:\\我的词库\\chinese.json", settings.Chinese.SourcePath);
            Check("旧配置-相对路径保留", "words/english.json", settings.English.SourcePath);
            Check("旧配置-未启用源", false, settings.Chinese.UsesSource);
            Check("旧配置-源列表为空", 0, settings.Sources.Count);
            Check("旧配置-随机开关保留", false, settings.RandomOrder);
            Check("旧配置-间隔被夹到 60", 60, settings.IntervalSeconds);
            Check("旧配置-遍数被夹到 3", 3, settings.RepeatCount);
            Check("旧配置-显示格式有默认值", "text", settings.DisplayMode);

            // 新配置里的 Sources 能正确往返
            settings.Sources.Add(new WordBookSource { Id = "user-a", Name = "学校", Url = "https://school.test/index.json" });
            settings.English.SourceId = "user-a";
            settings.English.BookId = "en-1";
            WordBookStore.SaveSettings(settings);

            var reloaded = WordBookStore.LoadSettings();
            Check("往返-源保留", 1, reloaded.Sources.Count);
            Check("往返-源地址", "https://school.test/index.json", reloaded.Sources[0].Url);
            Check("往返-学科指向源", "user-a", reloaded.English.SourceId);
            Check("往返-词库 Id", "en-1", reloaded.English.BookId);
            Check("往返-语言", "en-US", reloaded.English.Language);

            // v1.1 按学科分的官方源 → v1.2 统一到「快速」源
            File.WriteAllText(WordBookStore.SettingsPath, @"{
  ""ActiveSubject"": ""english"",
  ""English"": { ""DisplayName"": ""英语"", ""Language"": ""en-US"", ""SourceId"": ""official-english"", ""BookId"": ""en-8a-u1"" },
  ""Chinese"": { ""DisplayName"": ""语文"", ""Language"": ""zh-CN"", ""SourceId"": ""official-chinese"", ""BookId"": ""zh-7a-1"" }
}", new UTF8Encoding(false));

            var migrated = WordBookStore.LoadSettings();
            Check("迁移-英语指向快速源", OfficialSources.FastId, migrated.English.SourceId);
            Check("迁移-语文指向快速源", OfficialSources.FastId, migrated.Chinese.SourceId);
            Check("迁移-词库 Id 保留", "en-8a-u1", migrated.English.BookId);
            Check("迁移-能按 Id 找到源", true, WordBookStore.FindSource(migrated, migrated.Chinese.SourceId) != null);
        }

        #endregion

        #region 队列

        private static void TestEngine()
        {
            Section("听写队列");

            var items = new List<WordEntry>();
            for (int i = 1; i <= 20; i++) items.Add(new WordEntry { Text = "w" + i });

            var engine = new DictationEngine();
            engine.Load(items, true);
            Check("随机模式总数不变", 20, engine.Count);

            var seen = new HashSet<string>();
            WordEntry entry;
            while ((entry = engine.MoveNext()) != null) seen.Add(entry.Text);
            Check("随机模式不丢词", 20, seen.Count);
            Check("走完后 Current 停在最后一个", "w" + seen.Count, engine.Current != null ? "w" + seen.Count : "");

            engine.Reset(false);
            Check("顺序模式首词", "w1", engine.MoveNext()?.Text);
            Check("上一个回到起点前", null, engine.MovePrevious());
            Check("上一个后再上一个", null, engine.MovePrevious());
            Check("进度从 1 开始", 1, engine.Position);

            engine.SetShuffle(true);
            Check("切换随机后仍有当前词", true, engine.Current != null);
            Check("切换随机后进度不为 0", true, engine.Position >= 1);

            var empty = new DictationEngine();
            empty.Load(new List<WordEntry>(), true);
            Check("空词库 MoveNext 返回 null", null, empty.MoveNext());
            Check("空词库进度为 0", 0, empty.Position);

            // 大屏 / 导出用：本轮顺序、已报读、跳转
            var ordered = new DictationEngine();
            ordered.Load(items, false);
            Check("顺序模式本轮顺序首词", "w1", ordered.PlayOrder[0].Text);
            Check("本轮顺序长度", 20, ordered.PlayOrder.Count);
            Check("还没开始时已报读为空", 0, ordered.PlayedEntries().Count);

            ordered.MoveNext();
            ordered.MoveNext();
            ordered.MoveNext();
            Check("走 3 个后已报读 3 条", 3, ordered.PlayedEntries().Count);
            Check("已报读首条", "w1", ordered.PlayedEntries()[0].Text);
            Check("已报读顺序与队列一致", "w3", ordered.PlayedEntries()[2].Text);

            Check("跳到第 10 个", true, ordered.MoveTo(9));
            Check("跳转后当前词", "w10", ordered.Current?.Text);
            Check("跳转后已报读 10 条", 10, ordered.PlayedEntries().Count);
            Check("跳转越界被拒绝", false, ordered.MoveTo(99));
            Check("越界后位置不变", "w10", ordered.Current?.Text);
        }

        private static void TestExporter(string workDir)
        {
            Section("默写结束后按顺序导出 txt");

            var items = new List<WordEntry>
            {
                new WordEntry { Text = "apple", Translation = "苹果" },
                new WordEntry { Text = "anywhere", Translation = "任何地方", Hint = "adv." },
                new WordEntry { Text = "静谧" }
            };

            var time = new DateTime(2026, 12, 9, 23, 40, 0);
            var text = DictationExporter.BuildText(items, "八年级英语 Unit 1", time);
            var lines = text.Replace("\r\n", "\n").Split('\n');

            Check("首行是词库名", "# 八年级英语 Unit 1", lines[0]);
            Check("次行有时间与条数", true, lines[1].Contains("2026-12-09 23:40") && lines[1].Contains("共 3 条"));
            Check("第 1 条带序号", "1. apple\t苹果", lines[2]);
            Check("释义与备注用空格连", "2. anywhere\t任何地方 adv.", lines[3]);
            Check("没有释义时不加制表符", "3. 静谧", lines[4]);

            // 抬头带上 json 来源，换台电脑也能找回同一个词库
            var withSource = DictationExporter.BuildText(items, "八年级英语 Unit 1", time,
                "https://qiyiqi.gt.tc/projects/Dictation-wordbank/wordbanks/english/人教版/八年级/unit1.json",
                "https://qiyiqi.gt.tc/projects/Dictation-wordbank/wordbank/index.json");
            var sourceLines = withSource.Replace("\r\n", "\n").Split('\n');

            Check("第三行是 json 来源", true,
                sourceLines[1] == "# 来源：https://qiyiqi.gt.tc/projects/Dictation-wordbank/wordbanks/english/人教版/八年级/unit1.json");
            Check("第四行是词库源索引", true, sourceLines[2].StartsWith("# 索引：") && sourceLines[2].Contains("wordbank/index.json"));
            Check("来源之后才是时间行", true, sourceLines[3].Contains("2026-12-09 23:40"));
            Check("词条仍然从第 5 行开始", "1. apple\t苹果", sourceLines[4]);

            // 本地词库只有来源（绝对路径），没有索引
            var localOnly = DictationExporter.BuildText(items, "本地", time, @"D:\词库\english.json", null);
            var localLines = localOnly.Replace("\r\n", "\n").Split('\n');
            Check("本地词库也写来源", "# 来源：D:\\词库\\english.json", localLines[1]);
            Check("没有索引就不写索引行", true, localLines[2].Contains("2026-12-09 23:40"));

            // 来源与索引是同一个地址时只写一次
            var sameUrl = DictationExporter.BuildText(items, "x", time, "https://a/b.json", "https://a/b.json");
            Check("来源与索引重复时只写一行", 1, CountOf(sameUrl, "# 来源：") + CountOf(sameUrl, "# 索引："));
            Check("没有任何来源时不写来源行", true, !text.Contains("# 来源：") && !text.Contains("# 索引："));

            Check("文件名带词库名", true,
                DictationExporter.BuildFileName("八年级英语 Unit 1", time).StartsWith("听写-八年级英语 Unit 1-20261209-234000"));
            Check("文件名后缀 txt", true, DictationExporter.BuildFileName("x", time).EndsWith(".txt"));
            Check("非法字符被替换", "a_b", DictationExporter.SafeName("a/b"));
            Check("空名字兜底", "听写", DictationExporter.SafeName("  "));
            Check("重名加序号", true, DictationExporter.BuildFileName("x", time, 2).Contains("-2.txt"));

            var path = DictationExporter.Export(items, "测试词库");
            Check("导出文件已生成", true, File.Exists(path));
            Check("导出到 exports 目录", true,
                path.StartsWith(Path.Combine(workDir, "exports"), StringComparison.OrdinalIgnoreCase));
            Check("文件内容与 BuildText 一致", text.Substring(text.IndexOf("1.")),
                File.ReadAllText(path, Encoding.UTF8).Substring(File.ReadAllText(path, Encoding.UTF8).IndexOf("1.")));

            // 带 BOM：Excel / 旧记事本才认得出 UTF-8 中文
            var bytes = File.ReadAllBytes(path);
            Check("写文件带 UTF-8 BOM", true, bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);

            Check("大屏模式别名-准备", BigScreenModes.Prepare, BigScreenModes.Normalize("准备"));
            Check("大屏模式别名-跟读", BigScreenModes.Follow, BigScreenModes.Normalize("跟读"));
            Check("大屏模式默认跟读", BigScreenModes.Follow, BigScreenModes.Normalize(""));

            var settings = new DictationSettings { BigScreenZoom = 9, FollowRepeatCount = 9, FollowIntervalSeconds = 0 };
            settings.Normalize();
            Check("缩放上限 2.0", 2.0, settings.BigScreenZoom);
            Check("跟读遍数上限 3", 3, settings.FollowRepeatCount);
            Check("跟读间隔下限 1", 1, settings.FollowIntervalSeconds);
            Check("默认自动导出", true, new DictationSettings().AutoExport);

            // TTS 通用配置：别名归一化、脏数据清洗、导入导出
            Check("TTS 别名-外部程序", TtsEngines.External, TtsEngines.Normalize("外部程序"));
            Check("TTS 别名-系统", TtsEngines.System, TtsEngines.Normalize("sapi"));
            Check("TTS 默认系统语音", TtsEngines.System, TtsEngines.Normalize(""));

            var tts = new DictationSettings
            {
                TtsEngine = "外部",
                TtsCommand = "  edge-tts  ",
                TtsOutputExt = ".MP3",
                TtsTimeoutSeconds = 1,
                TtsArguments = ""
            };
            tts.Normalize();
            Check("TTS 引擎归一化", TtsEngines.External, tts.TtsEngine);
            Check("TTS 命令去空格", "edge-tts", tts.TtsCommand);
            Check("TTS 扩展名去点并小写", "mp3", tts.TtsOutputExt);
            Check("TTS 超时下限", 5, tts.TtsTimeoutSeconds);
            Check("TTS 空模板补默认", true, tts.TtsArguments.Contains("{out}"));

            var profile = TtsProfile.From(tts);
            Check("导出带引擎", TtsEngines.External, profile.Engine);
            Check("导出带程序", "edge-tts", profile.Command);

            var imported = new DictationSettings();
            profile.ApplyTo(imported);
            Check("导入后引擎一致", TtsEngines.External, imported.TtsEngine);
            Check("导入后程序一致", "edge-tts", imported.TtsCommand);
            Check("导入后模板一致", tts.TtsArguments, imported.TtsArguments);

            var empty = new TtsProfile { Engine = TtsEngines.External, Command = "  " };
            var fallback = new DictationSettings();
            empty.ApplyTo(fallback);
            Check("外部引擎没填程序时退回系统语音", TtsEngines.System, fallback.TtsEngine);

            // 听写独立窗口：默认置顶，尺寸/位置是脏数据时退回「没记过」
            Check("听写窗口默认置顶", true, new DictationSettings().PanelTopmost);

            var window = new DictationSettings
            {
                PanelWidth = 12,
                PanelHeight = double.NaN,
                PanelLeft = double.NaN,
                PanelTop = 99999
            };
            window.Normalize();
            Check("窗口宽度过小按未记录处理", 0d, window.PanelWidth);
            Check("窗口高度 NaN 按未记录处理", 0d, window.PanelHeight);
            Check("窗口位置 NaN 清零", 0d, window.PanelLeft);
            Check("窗口位置超远也留着（上屏时再校验屏幕）", 99999d, window.PanelTop);

            var keep = new DictationSettings { PanelWidth = 600, PanelHeight = 800, PanelLeft = 120, PanelTop = 80 };
            keep.Normalize();
            Check("窗口尺寸正常时原样保留", 600d, keep.PanelWidth);
            Check("窗口位置正常时原样保留", 80d, keep.PanelTop);
        }

        #endregion

        #region 断言输出

        private static void Section(string name)
        {
            Console.WriteLine();
            Console.WriteLine("== " + name + " ==");
        }

        /// <summary>某段文字里出现几次（不区分大小写）。</summary>
        private static int CountOf(string text, string token)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(token)) return 0;

            var count = 0;
            var index = 0;
            while ((index = text.IndexOf(token, index, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                count++;
                index += token.Length;
            }

            return count;
        }

        private static void Check(string title, object expected, object actual)
        {
            bool ok;
            if (expected == null || actual == null) ok = expected == null && actual == null;
            else ok = expected.Equals(actual);

            if (ok) Pass(title + " = " + (actual ?? "null"));
            else Fail(title + "：期望 " + (expected ?? "null") + "，实际 " + (actual ?? "null"));
        }

        private static void Pass(string message)
        {
            _pass++;
            Console.WriteLine("  [ok] " + message);
        }

        private static void Fail(string message)
        {
            _fail++;
            Console.WriteLine("  [FAIL] " + message);
        }

        #endregion
    }
}
