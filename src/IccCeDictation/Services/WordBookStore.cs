using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using IccCeDictation.Models;

namespace IccCeDictation.Services
{
    /// <summary>
    /// 词库与设置的读写。所有文件都放在插件配置目录下：
    ///   &lt;插件配置目录&gt;\dictation.settings.json
    ///   &lt;插件配置目录&gt;\words\english.json
    ///   &lt;插件配置目录&gt;\words\chinese.json
    /// 配置目录由宿主提供（PluginConfigFolder），宿主没给时回退到
    /// &lt;程序目录&gt;\PluginConfigs\&lt;插件Id&gt;\。
    /// </summary>
    public static class WordBookStore
    {
        private static readonly JsonSerializerOptions ReadOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip
        };

        private static readonly JsonSerializerOptions WriteOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private static readonly string[] TextKeys = { "text", "word", "en", "english", "原文", "单词", "词语", "生字" };
        private static readonly string[] TranslationKeys = { "translation", "meaning", "cn", "zh", "chinese", "释义", "中文", "翻译", "意思", "词义" };
        private static readonly string[] HintKeys = { "hint", "note", "pos", "备注", "词性", "说明" };
        private static readonly string[] PromptKeys = { "prompt", "speak", "read", "朗读", "读音" };

        public static string Root { get; private set; } = "";

        public static string WordsFolder => Path.Combine(Root, "words");

        public static string SettingsPath => Path.Combine(Root, "dictation.settings.json");

        public static void Initialize(string root)
        {
            Root = root;
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(WordsFolder);
        }

        /// <summary>相对路径按配置目录解析；绝对路径原样返回。</summary>
        public static string ResolvePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                return Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(Root, path));
            }
            catch (Exception)
            {
                return path;
            }
        }

        /// <summary>把路径转成相对配置目录的形式（在配置目录内时），便于迁移。</summary>
        public static string ToStorablePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                var full = Path.GetFullPath(path);
                var root = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    return full.Substring(root.Length).Replace('\\', '/');
                return full;
            }
            catch (Exception)
            {
                return path;
            }
        }

        #region 设置

        public static DictationSettings LoadSettings()
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    var json = File.ReadAllText(SettingsPath);
                    var settings = JsonSerializer.Deserialize<DictationSettings>(json, ReadOptions);
                    if (settings != null)
                    {
                        settings.Normalize();
                        return settings;
                    }
                }
            }
            catch (Exception)
            {
                // 配置坏了就用默认值，不阻塞插件加载
            }

            var fresh = new DictationSettings();
            fresh.Normalize();
            return fresh;
        }

        public static void SaveSettings(DictationSettings settings)
        {
            if (settings == null || string.IsNullOrEmpty(Root)) return;
            try
            {
                settings.Normalize();
                Directory.CreateDirectory(Root);
                File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, WriteOptions));
            }
            catch (Exception)
            {
                // 设置写失败不影响听写
            }
        }

        #endregion

        #region 词库

        /// <summary>读取词库，失败时 error 给出原因并返回空列表。</summary>
        public static List<WordEntry> LoadItems(string path, out string error)
        {
            error = null;
            var items = new List<WordEntry>();

            if (string.IsNullOrWhiteSpace(path))
            {
                error = "未设置词库文件路径";
                return items;
            }

            if (!File.Exists(path))
            {
                error = "词库文件不存在：" + path;
                return items;
            }

            try
            {
                var json = File.ReadAllText(path);
                using (var doc = JsonDocument.Parse(json, new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                }))
                {
                    var root = doc.RootElement;
                    JsonElement array;

                    if (root.ValueKind == JsonValueKind.Array)
                    {
                        array = root;
                    }
                    else if (root.ValueKind == JsonValueKind.Object)
                    {
                        if (!TryGetArray(root, out array))
                        {
                            error = "json 里没有找到词条数组（items / words / list 任一字段）";
                            return items;
                        }
                    }
                    else
                    {
                        error = "json 根节点既不是对象也不是数组";
                        return items;
                    }

                    foreach (var element in array.EnumerateArray())
                    {
                        var entry = ReadEntry(element);
                        if (entry != null && !entry.IsEmpty) items.Add(entry);
                    }
                }
            }
            catch (JsonException ex)
            {
                error = "json 格式错误：" + ex.Message;
                items.Clear();
            }
            catch (Exception ex)
            {
                error = "读取失败：" + ex.Message;
                items.Clear();
            }

            return items;
        }

        private static bool TryGetArray(JsonElement obj, out JsonElement array)
        {
            foreach (var name in new[] { "items", "words", "list", "data", "词条", "单词" })
            {
                if (obj.TryGetProperty(name, out array) && array.ValueKind == JsonValueKind.Array)
                    return true;
            }
            array = default;
            return false;
        }

        private static WordEntry ReadEntry(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.String)
            {
                WordEntry parsed;
                return TextLineParser.TryParse(element.GetString(), out parsed) ? parsed : null;
            }

            if (element.ValueKind != JsonValueKind.Object) return null;

            var entry = new WordEntry
            {
                Text = ReadString(element, TextKeys),
                Translation = ReadString(element, TranslationKeys),
                Hint = ReadString(element, HintKeys),
                Prompt = ReadString(element, PromptKeys)
            };

            // 只写了 translation 的条目也允许（听释义写原文）
            return entry.IsEmpty ? null : entry;
        }

        private static string ReadString(JsonElement obj, string[] keys)
        {
            foreach (var key in keys)
            {
                if (!obj.TryGetProperty(key, out var value)) continue;
                if (value.ValueKind == JsonValueKind.String) return (value.GetString() ?? "").Trim();
                if (value.ValueKind == JsonValueKind.Number) return value.ToString();
            }
            return "";
        }

        /// <summary>把词条写回 json，保持「name / subject / language / items」结构。</summary>
        public static void SaveItems(string path, string name, string subject, string language, IList<WordEntry> items)
        {
            if (string.IsNullOrWhiteSpace(path)) return;

            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var list = new List<Dictionary<string, object>>();
            foreach (var item in items)
            {
                var dict = new Dictionary<string, object> { ["text"] = item.Text ?? "" };
                if (!string.IsNullOrWhiteSpace(item.Translation)) dict["translation"] = item.Translation;
                if (!string.IsNullOrWhiteSpace(item.Hint)) dict["hint"] = item.Hint;
                if (!string.IsNullOrWhiteSpace(item.Prompt)) dict["prompt"] = item.Prompt;
                list.Add(dict);
            }

            var payload = new Dictionary<string, object>
            {
                ["name"] = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(path) : name,
                ["subject"] = subject ?? "",
                ["language"] = language ?? "",
                ["items"] = list
            };

            File.WriteAllText(path, JsonSerializer.Serialize(payload, WriteOptions));
        }

        /// <summary>首次运行时生成示例词库，给用户一个可直接改的起点。</summary>
        public static void EnsureSampleBooks()
        {
            try
            {
                Directory.CreateDirectory(WordsFolder);

                var english = Path.Combine(WordsFolder, "english.json");
                if (!File.Exists(english))
                    File.WriteAllText(english, SampleEnglish);

                var chinese = Path.Combine(WordsFolder, "chinese.json");
                if (!File.Exists(chinese))
                    File.WriteAllText(chinese, SampleChinese);
            }
            catch (Exception)
            {
                // 示例文件写不出来不影响使用
            }
        }

        #endregion

        private const string SampleEnglish = @"{
  ""name"": ""示例 · 八年级英语 Unit 1"",
  ""subject"": ""english"",
  ""language"": ""en-US"",
  ""description"": ""示例词库。text 是要听写的英文，translation 是中文释义；改成自己的词表即可。"",
  ""items"": [
    { ""text"": ""anyone"", ""translation"": ""任何人"", ""hint"": ""pron."" },
    { ""text"": ""anywhere"", ""translation"": ""任何地方"", ""hint"": ""adv."" },
    { ""text"": ""wonderful"", ""translation"": ""精彩的；绝妙的"", ""hint"": ""adj."" },
    { ""text"": ""few"", ""translation"": ""不多；很少"", ""hint"": ""adj."" },
    { ""text"": ""most"", ""translation"": ""大多数；最多"", ""hint"": ""adj."" },
    { ""text"": ""something"", ""translation"": ""某事；某物"", ""hint"": ""pron."" },
    { ""text"": ""nothing"", ""translation"": ""没有什么"", ""hint"": ""pron."" },
    { ""text"": ""everyone"", ""translation"": ""每人；人人"", ""hint"": ""pron."" },
    { ""text"": ""myself"", ""translation"": ""我自己"", ""hint"": ""pron."" },
    { ""text"": ""yourself"", ""translation"": ""你自己"", ""hint"": ""pron."" },
    { ""text"": ""hen"", ""translation"": ""母鸡"", ""hint"": ""n."" },
    { ""text"": ""bicycle"", ""translation"": ""自行车"", ""hint"": ""n."" },
    { ""text"": ""building"", ""translation"": ""建筑物"", ""hint"": ""n."" },
    { ""text"": ""trader"", ""translation"": ""商人"", ""hint"": ""n."" },
    { ""text"": ""difference"", ""translation"": ""差别；不同"", ""hint"": ""n."" },
    { ""text"": ""umbrella"", ""translation"": ""雨伞"", ""hint"": ""n."" },
    { ""text"": ""activity"", ""translation"": ""活动"", ""hint"": ""n."" },
    { ""text"": ""decide"", ""translation"": ""决定；选定"", ""hint"": ""v."" },
    { ""text"": ""wait"", ""translation"": ""等待；等候"", ""hint"": ""v."" },
    { ""text"": ""wonder"", ""translation"": ""想知道；惊奇"", ""hint"": ""v."" }
  ]
}
";

        private const string SampleChinese = @"{
  ""name"": ""示例 · 七年级语文词语"",
  ""subject"": ""chinese"",
  ""language"": ""zh-CN"",
  ""description"": ""示例词库。text 是要听写的中文词语，translation 可写释义，报读时会用中文语音读出 text。"",
  ""items"": [
    { ""text"": ""静谧"", ""translation"": ""安静"", ""hint"": ""形容词"" },
    { ""text"": ""莅临"", ""translation"": ""来到；来临（多用于贵宾）"", ""hint"": ""动词"" },
    { ""text"": ""造访"", ""translation"": ""拜访"", ""hint"": ""动词"" },
    { ""text"": ""憔悴"", ""translation"": ""形容人瘦弱、面色不好"", ""hint"": ""形容词"" },
    { ""text"": ""分歧"", ""translation"": ""意见不一致的地方"", ""hint"": ""名词"" },
    { ""text"": ""取决"", ""translation"": ""由某方面决定"", ""hint"": ""动词"" },
    { ""text"": ""一霎"", ""translation"": ""一会儿；极短的时间"", ""hint"": ""名词"" },
    { ""text"": ""两全其美"", ""translation"": ""做一件事顾全两方面，使双方都满意"", ""hint"": ""成语"" },
    { ""text"": ""各得其所"", ""translation"": ""每个人或事物都得到合适的安排"", ""hint"": ""成语"" },
    { ""text"": ""瘫痪"", ""translation"": ""身体某部分完全或部分失去活动能力"", ""hint"": ""动词"" },
    { ""text"": ""暴怒"", ""translation"": ""极端愤怒"", ""hint"": ""形容词"" },
    { ""text"": ""沉寂"", ""translation"": ""十分寂静"", ""hint"": ""形容词"" },
    { ""text"": ""侍弄"", ""translation"": ""经营照管（庄稼、家禽等）"", ""hint"": ""动词"" },
    { ""text"": ""央求"", ""translation"": ""恳求"", ""hint"": ""动词"" },
    { ""text"": ""诀别"", ""translation"": ""分别（多指不易再见的离别）"", ""hint"": ""动词"" },
    { ""text"": ""烂漫"", ""translation"": ""颜色绚丽多彩"", ""hint"": ""形容词"" },
    { ""text"": ""喜出望外"", ""translation"": ""遇到出乎意料的喜事而特别高兴"", ""hint"": ""成语"" },
    { ""text"": ""匿笑"", ""translation"": ""偷偷地笑"", ""hint"": ""动词"" },
    { ""text"": ""沐浴"", ""translation"": ""洗澡；比喻受润泽"", ""hint"": ""动词"" },
    { ""text"": ""徘徊"", ""translation"": ""在一个地方来回地走"", ""hint"": ""动词"" }
  ]
}
";
    }
}
