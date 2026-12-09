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
    ///   &lt;插件配置目录&gt;\dictation.settings.json      设置（含用户自建源）
    ///   &lt;插件配置目录&gt;\words\*.json                 本地词库 / 导入的词库
    ///   &lt;插件配置目录&gt;\sources\&lt;源Id&gt;\              源索引与词库缓存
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

        public static string SourcesFolder => Path.Combine(Root, "sources");

        public static string SettingsPath => Path.Combine(Root, "dictation.settings.json");

        public static void Initialize(string root)
        {
            Root = root;
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(WordsFolder);
            Directory.CreateDirectory(SourcesFolder);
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
            DictationSettings settings = null;

            try
            {
                if (File.Exists(SettingsPath))
                {
                    var json = File.ReadAllText(SettingsPath);
                    settings = JsonSerializer.Deserialize<DictationSettings>(json, ReadOptions);
                }
            }
            catch (Exception)
            {
                // 配置坏了就用默认值，不阻塞插件加载
            }

            if (settings == null) settings = new DictationSettings();

            settings.Normalize();
            MigrateOfficialSourceIds(settings);
            SanitizeSources(settings);
            settings.EnsureDefaultBooks();
            return settings;
        }

        /// <summary>把旧版按学科分的官方源 Id（official-english / official-chinese）迁移到「快速」源。</summary>
        private static void MigrateOfficialSourceIds(DictationSettings settings)
        {
            if (settings == null) return;
            if (settings.English != null)
                settings.English.SourceId = OfficialSources.MigrateId(settings.English.SourceId);
            if (settings.Chinese != null)
                settings.Chinese.SourceId = OfficialSources.MigrateId(settings.Chinese.SourceId);
        }

        public static void SaveSettings(DictationSettings settings)
        {
            if (settings == null || string.IsNullOrEmpty(Root)) return;
            try
            {
                settings.Normalize();
                SanitizeSources(settings);
                Directory.CreateDirectory(Root);
                File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, WriteOptions));
            }
            catch (Exception)
            {
                // 设置写失败不影响听写
            }
        }

        /// <summary>
        /// 清理用户源列表：不允许伪造官方源、不允许空地址、Id 去重。
        /// 官方源本身不在这个列表里（内置在 OfficialSources），所以用户改不动它们。
        /// </summary>
        public static void SanitizeSources(DictationSettings settings)
        {
            if (settings.Sources == null)
            {
                settings.Sources = new List<WordBookSource>();
                return;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<WordBookSource>();

            foreach (var source in settings.Sources)
            {
                if (source == null) continue;

                var url = (source.Url ?? "").Trim();
                if (url.Length == 0) continue;
                if (OfficialSources.IsOfficialId(source.Id)) continue;

                if (string.IsNullOrWhiteSpace(source.Id) || seen.Contains(source.Id))
                    source.Id = NewSourceId();

                seen.Add(source.Id);
                source.Url = url;
                if (string.IsNullOrWhiteSpace(source.Name))
                    source.Name = DeriveSourceName(url);
                source.IsOfficial = false;
                list.Add(source);
            }

            settings.Sources = list;
        }

        public static string NewSourceId()
        {
            return "user-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        private static string DeriveSourceName(string url)
        {
            try
            {
                if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    var uri = new Uri(url);
                    return uri.Host;
                }

                var trimmed = url.TrimEnd('\\', '/');
                var name = Path.GetFileName(trimmed);
                return string.IsNullOrWhiteSpace(name) ? "本地源" : name;
            }
            catch (Exception)
            {
                return "词库源";
            }
        }

        /// <summary>官方源 + 用户源，官方排在前面。</summary>
        public static List<WordBookSource> GetAllSources(DictationSettings settings)
        {
            var list = new List<WordBookSource>();
            list.AddRange(OfficialSources.All);

            if (settings != null && settings.Sources != null)
            {
                foreach (var source in settings.Sources)
                {
                    if (source != null && source.Enabled) list.Add(source);
                }
            }

            return list;
        }

        /// <summary>按 Id 找源（含官方源）。</summary>
        public static WordBookSource FindSource(DictationSettings settings, string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;

            id = OfficialSources.MigrateId(id);

            var official = OfficialSources.Find(id);
            if (official != null) return official;

            if (settings != null && settings.Sources != null)
            {
                foreach (var source in settings.Sources)
                {
                    if (source != null && string.Equals(source.Id, id, StringComparison.OrdinalIgnoreCase))
                        return source;
                }
            }

            return null;
        }

        #endregion

        #region 词库读取

        /// <summary>读取词库文件（含内嵌设置）。</summary>
        public static WordBook LoadBook(string path, out string error)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                error = "未设置词库文件路径";
                return new WordBook();
            }

            if (!File.Exists(path))
            {
                error = "词库文件不存在：" + path;
                return new WordBook();
            }

            try
            {
                return ParseBook(File.ReadAllText(path), out error);
            }
            catch (Exception ex)
            {
                error = "读取失败：" + ex.Message;
                return new WordBook();
            }
        }

        /// <summary>解析词库 json 文本。</summary>
        public static WordBook ParseBook(string json, out string error)
        {
            error = null;
            var book = new WordBook();

            if (string.IsNullOrWhiteSpace(json))
            {
                error = "词库内容为空";
                return book;
            }

            try
            {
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
                        book.Schema = ReadString(root, new[] { "schema", "$schema" });
                        book.Id = ReadString(root, new[] { "id", "bookId", "词库id" });
                        book.Name = ReadString(root, new[] { "name", "title", "名称", "词库名" });
                        book.Subject = ReadString(root, new[] { "subject", "学科" });
                        book.Language = ReadString(root, new[] { "language", "lang", "语言" });
                        book.Description = ReadString(root, new[] { "description", "desc", "说明", "备注" });
                        book.Version = ReadString(root, new[] { "version", "版本" });
                        book.Settings = ReadBookSettings(root);

                        if (!TryGetArray(root, out array))
                        {
                            error = "json 里没有找到词条数组（items / words / list 任一字段）";
                            return book;
                        }
                    }
                    else
                    {
                        error = "json 根节点既不是对象也不是数组";
                        return book;
                    }

                    foreach (var element in array.EnumerateArray())
                    {
                        var entry = ReadEntry(element);
                        if (entry != null && !entry.IsEmpty) book.Items.Add(entry);
                    }
                }
            }
            catch (JsonException ex)
            {
                error = "json 格式错误：" + ex.Message;
                book.Items.Clear();
            }
            catch (Exception ex)
            {
                error = "解析失败：" + ex.Message;
                book.Items.Clear();
            }

            return book;
        }

        /// <summary>只取词条（兼容旧调用）。</summary>
        public static List<WordEntry> LoadItems(string path, out string error)
        {
            return LoadBook(path, out error).Items;
        }

        /// <summary>
        /// 读内嵌设置。除了标准的 settings 对象，也接受把字段直接写在根节点上的简化写法。
        /// </summary>
        private static BookSettings ReadBookSettings(JsonElement root)
        {
            var settings = new BookSettings();
            bool any = false;

            JsonElement node;
            if (root.TryGetProperty("settings", out node) && node.ValueKind == JsonValueKind.Object)
            {
                var s = ReadSettingsNode(node);
                Merge(settings, s);
                any = true;
            }
            else if (root.TryGetProperty("听写设置", out node) && node.ValueKind == JsonValueKind.Object)
            {
                var s = ReadSettingsNode(node);
                Merge(settings, s);
                any = true;
            }

            // 根节点直接写 promptMode / displayMode 的简写形式
            var flat = ReadSettingsNode(root);
            if (!string.IsNullOrWhiteSpace(flat.PromptMode) || !string.IsNullOrWhiteSpace(flat.DisplayMode))
            {
                if (string.IsNullOrWhiteSpace(settings.PromptMode)) settings.PromptMode = flat.PromptMode;
                if (string.IsNullOrWhiteSpace(settings.DisplayMode)) settings.DisplayMode = flat.DisplayMode;
                any = true;
            }

            return any && !settings.IsEmpty ? NormalizeSettings(settings) : null;
        }

        /// <summary>
        /// 读源索引里的默认设置（settings / defaults / 听写设置 / 默认设置）。
        /// 官方源用它来区分「快速」「慢速」，词库自己的 settings 会覆盖这里的值。
        /// </summary>
        public static BookSettings ParseSourceSettings(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object) return null;

            foreach (var key in new[] { "settings", "defaults", "defaultSettings", "听写设置", "默认设置" })
            {
                JsonElement node;
                if (!root.TryGetProperty(key, out node) || node.ValueKind != JsonValueKind.Object) continue;

                var settings = NormalizeSettings(ReadSettingsNode(node));
                if (!settings.IsEmpty) return settings;
            }

            return null;
        }

        /// <summary>把词库里的模式字段归一化，避免 "拼读" 这类别名漏到运行时。</summary>
        private static BookSettings NormalizeSettings(BookSettings settings)
        {
            if (!string.IsNullOrWhiteSpace(settings.PromptMode))
                settings.PromptMode = PromptModes.Normalize(settings.PromptMode);
            if (!string.IsNullOrWhiteSpace(settings.DisplayMode))
                settings.DisplayMode = DisplayModes.Normalize(settings.DisplayMode);
            return settings;
        }

        private static BookSettings ReadSettingsNode(JsonElement node)
        {
            return new BookSettings
            {
                PromptMode = ReadString(node, new[] { "promptMode", "prompt", "speakMode", "报读", "播报模式", "报读模式" }),
                DisplayMode = ReadString(node, new[] { "displayMode", "display", "showMode", "显示", "显示格式" }),
                Language = ReadString(node, new[] { "language", "lang", "语言" }),
                Voice = ReadString(node, new[] { "voice", "语音" }),
                RandomOrder = ReadBool(node, new[] { "randomOrder", "random", "shuffle", "随机" }),
                AutoAdvance = ReadBool(node, new[] { "autoAdvance", "auto", "自动下一个" }),
                RepeatCount = ReadInt(node, new[] { "repeatCount", "repeat", "遍数", "朗读遍数" }),
                IntervalSeconds = ReadInt(node, new[] { "intervalSeconds", "interval", "间隔", "间隔秒数" }),
                Rate = ReadInt(node, new[] { "rate", "speed", "语速" })
            };
        }

        private static void Merge(BookSettings target, BookSettings source)
        {
            if (target == null || source == null) return;

            if (string.IsNullOrWhiteSpace(target.PromptMode)) target.PromptMode = source.PromptMode;
            if (string.IsNullOrWhiteSpace(target.DisplayMode)) target.DisplayMode = source.DisplayMode;
            if (string.IsNullOrWhiteSpace(target.Language)) target.Language = source.Language;
            if (string.IsNullOrWhiteSpace(target.Voice)) target.Voice = source.Voice;
            if (!target.RandomOrder.HasValue) target.RandomOrder = source.RandomOrder;
            if (!target.AutoAdvance.HasValue) target.AutoAdvance = source.AutoAdvance;
            if (!target.RepeatCount.HasValue) target.RepeatCount = source.RepeatCount;
            if (!target.IntervalSeconds.HasValue) target.IntervalSeconds = source.IntervalSeconds;
            if (!target.Rate.HasValue) target.Rate = source.Rate;
        }

        private static bool TryGetArray(JsonElement obj, out JsonElement array)
        {
            foreach (var name in new[] { "items", "words", "list", "data", "词条", "单词", "词语" })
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
                JsonElement value;
                if (!obj.TryGetProperty(key, out value)) continue;
                if (value.ValueKind == JsonValueKind.String) return (value.GetString() ?? "").Trim();
                if (value.ValueKind == JsonValueKind.Number) return value.ToString();
            }
            return "";
        }

        private static bool? ReadBool(JsonElement obj, string[] keys)
        {
            foreach (var key in keys)
            {
                JsonElement value;
                if (!obj.TryGetProperty(key, out value)) continue;
                if (value.ValueKind == JsonValueKind.True) return true;
                if (value.ValueKind == JsonValueKind.False) return false;
                if (value.ValueKind == JsonValueKind.String)
                {
                    var text = (value.GetString() ?? "").Trim().ToLowerInvariant();
                    if (text == "true" || text == "1" || text == "是") return true;
                    if (text == "false" || text == "0" || text == "否") return false;
                }
                if (value.ValueKind == JsonValueKind.Number)
                    return value.TryGetInt32(out var number) && number != 0;
            }
            return null;
        }

        private static int? ReadInt(JsonElement obj, string[] keys)
        {
            foreach (var key in keys)
            {
                JsonElement value;
                if (!obj.TryGetProperty(key, out value)) continue;
                if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
                if (value.ValueKind == JsonValueKind.String
                    && int.TryParse((value.GetString() ?? "").Trim(), out var parsed)) return parsed;
            }
            return null;
        }

        #endregion

        #region 词库写入

        /// <summary>把整个词库写回 json（保留内嵌设置）。</summary>
        public static void SaveBook(string path, WordBook book)
        {
            if (string.IsNullOrWhiteSpace(path) || book == null) return;

            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var payload = new Dictionary<string, object>();

            if (!string.IsNullOrWhiteSpace(book.Schema)) payload["schema"] = book.Schema;
            payload["name"] = string.IsNullOrWhiteSpace(book.Name) ? Path.GetFileNameWithoutExtension(path) : book.Name;
            if (!string.IsNullOrWhiteSpace(book.Subject)) payload["subject"] = book.Subject;
            if (!string.IsNullOrWhiteSpace(book.Language)) payload["language"] = book.Language;
            if (!string.IsNullOrWhiteSpace(book.Description)) payload["description"] = book.Description;

            var settings = ToPayload(book.Settings);
            if (settings != null) payload["settings"] = settings;

            var list = new List<Dictionary<string, object>>();
            foreach (var item in book.Items)
            {
                var dict = new Dictionary<string, object> { ["text"] = item.Text ?? "" };
                if (!string.IsNullOrWhiteSpace(item.Translation)) dict["translation"] = item.Translation;
                if (!string.IsNullOrWhiteSpace(item.Hint)) dict["hint"] = item.Hint;
                if (!string.IsNullOrWhiteSpace(item.Prompt)) dict["prompt"] = item.Prompt;
                list.Add(dict);
            }
            payload["items"] = list;

            File.WriteAllText(path, JsonSerializer.Serialize(payload, WriteOptions));
        }

        private static Dictionary<string, object> ToPayload(BookSettings settings)
        {
            if (settings == null || settings.IsEmpty) return null;

            var payload = new Dictionary<string, object>();
            if (!string.IsNullOrWhiteSpace(settings.PromptMode))
                payload["promptMode"] = PromptModes.Normalize(settings.PromptMode);
            if (!string.IsNullOrWhiteSpace(settings.DisplayMode))
                payload["displayMode"] = DisplayModes.Normalize(settings.DisplayMode);
            if (!string.IsNullOrWhiteSpace(settings.Language)) payload["language"] = settings.Language;
            if (!string.IsNullOrWhiteSpace(settings.Voice)) payload["voice"] = settings.Voice;
            if (settings.RandomOrder.HasValue) payload["randomOrder"] = settings.RandomOrder.Value;
            if (settings.AutoAdvance.HasValue) payload["autoAdvance"] = settings.AutoAdvance.Value;
            if (settings.RepeatCount.HasValue) payload["repeatCount"] = settings.RepeatCount.Value;
            if (settings.IntervalSeconds.HasValue) payload["intervalSeconds"] = settings.IntervalSeconds.Value;
            if (settings.Rate.HasValue) payload["rate"] = settings.Rate.Value;
            return payload;
        }

        /// <summary>只改词条、保留原文件里的其它字段（用于 docx/txt 导入后回写）。</summary>
        public static void SaveItems(string path, string name, string subject, string language, IList<WordEntry> items)
        {
            if (string.IsNullOrWhiteSpace(path)) return;

            WordBook existing = null;
            if (File.Exists(path))
            {
                string ignored;
                existing = LoadBook(path, out ignored);
            }

            var book = new WordBook
            {
                Schema = existing != null && !string.IsNullOrWhiteSpace(existing.Schema) ? existing.Schema : "iccce-dictation-book/1",
                Id = existing == null ? "" : existing.Id,
                Name = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(path) : name,
                Subject = subject ?? "",
                Language = language ?? "",
                Description = existing == null ? "" : existing.Description,
                Settings = existing == null ? null : existing.Settings,
                Items = new List<WordEntry>(items ?? new List<WordEntry>())
            };

            SaveBook(path, book);
        }

        /// <summary>
        /// 把用户选中的 json 复制进配置目录（方便迁移、也避免原文件被误改），
        /// 返回复制后的绝对路径。
        /// </summary>
        public static string ImportLocalBook(string sourcePath)
        {
            Directory.CreateDirectory(WordsFolder);

            var fileName = Path.GetFileName(sourcePath);
            if (string.IsNullOrWhiteSpace(fileName)) fileName = "words.json";

            var target = Path.Combine(WordsFolder, fileName);
            var full = Path.GetFullPath(sourcePath);
            var root = Path.GetFullPath(WordsFolder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(target))
                return target;

            int index = 2;
            while (File.Exists(target))
            {
                target = Path.Combine(WordsFolder,
                    Path.GetFileNameWithoutExtension(fileName) + " (" + index + ").json");
                index++;
            }

            File.Copy(sourcePath, target, false);
            return target;
        }

        #endregion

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

        private const string SampleEnglish = @"{
  ""schema"": ""iccce-dictation-book/1"",
  ""name"": ""示例 · 八年级英语 Unit 1"",
  ""subject"": ""english"",
  ""language"": ""en-US"",
  ""description"": ""示例词库。text 是要听写的英文，translation 是中文释义；改成自己的词表即可。"",
  ""settings"": {
    ""promptMode"": ""text"",
    ""displayMode"": ""text"",
    ""repeatCount"": 1,
    ""intervalSeconds"": 4
  },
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
  ""schema"": ""iccce-dictation-book/1"",
  ""name"": ""示例 · 七年级语文词语"",
  ""subject"": ""chinese"",
  ""language"": ""zh-CN"",
  ""description"": ""示例词库。text 是要听写的中文词语，translation 可写释义，报读时会用中文语音读出 text。"",
  ""settings"": {
    ""promptMode"": ""text"",
    ""displayMode"": ""hidden"",
    ""repeatCount"": 2,
    ""intervalSeconds"": 6
  },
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
