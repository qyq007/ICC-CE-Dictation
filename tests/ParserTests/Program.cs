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
                TestEngine();
            }
            finally
            {
                try { Directory.Delete(workDir, true); } catch (Exception) { }
            }

            Console.WriteLine();
            Console.WriteLine("通过 " + _pass + " 项，失败 " + _fail + " 项");
            return _fail == 0 ? 0 : 1;
        }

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
        }

        #endregion

        #region 断言输出

        private static void Section(string name)
        {
            Console.WriteLine();
            Console.WriteLine("== " + name + " ==");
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
