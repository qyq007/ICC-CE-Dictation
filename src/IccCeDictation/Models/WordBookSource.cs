using System;
using System.Collections.Generic;

namespace IccCeDictation.Models
{
    /// <summary>
    /// 一个词库源。类似插件市场：源本身是一个 index.json，
    /// 里面列出该源提供的所有词库，每个词库指向一个独立的 json 文件。
    ///
    /// Url 支持两种形式：
    ///   https://example.com/dict/index.json   —— 远程源
    ///   D:\共享词库  /  \\server\share\dict   —— 本地源（目录或 index.json 文件）
    /// </summary>
    public sealed class WordBookSource
    {
        /// <summary>源标识，用于缓存目录与设置引用。官方源固定，用户源自动生成。</summary>
        public string Id { get; set; } = "";

        /// <summary>显示名称。</summary>
        public string Name { get; set; } = "";

        /// <summary>索引地址：http(s) 链接，或本地目录 / index.json 路径。</summary>
        public string Url { get; set; } = "";

        /// <summary>备注说明。</summary>
        public string Description { get; set; } = "";

        /// <summary>官方源由插件内置，用户不能编辑或删除。</summary>
        public bool IsOfficial { get; set; }

        /// <summary>是否启用。禁用的源不出现在下拉框里，但保留配置。</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>是否为远程源。</summary>
        public bool IsRemote
        {
            get
            {
                var url = (Url ?? "").Trim();
                return url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            }
        }

        public WordBookSource Clone()
        {
            return new WordBookSource
            {
                Id = Id,
                Name = Name,
                Url = Url,
                Description = Description,
                IsOfficial = IsOfficial,
                Enabled = Enabled
            };
        }

        public override string ToString()
        {
            return Name ?? "";
        }
    }

    /// <summary>源索引里的一条词库条目（只有元数据，不含词条）。</summary>
    public sealed class BookRef
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Subject { get; set; } = "";
        public string Language { get; set; } = "";
        public string Description { get; set; } = "";
        public string Version { get; set; } = "";

        /// <summary>词条数量，仅用于显示；实际以词库文件为准。</summary>
        public int Count { get; set; }

        /// <summary>
        /// 目录层级，例如「人教版/八年级」。空字符串表示直接放在源根目录。
        /// 由索引里的 group 字段给出；没有时按词库相对地址推导。
        /// </summary>
        public string Group { get; set; } = "";

        /// <summary>词库文件地址，可相对于索引地址。</summary>
        public string Url { get; set; } = "";

        /// <summary>这条记录来自哪个源（运行时填充，不参与序列化使用）。</summary>
        public string SourceId { get; set; } = "";

        /// <summary>解析后的绝对地址（运行时填充）。</summary>
        public string ResolvedUrl { get; set; } = "";

        /// <summary>显示用的完整层级：「人教版 / 八年级 / Unit 1」。</summary>
        public string DisplayPath
        {
            get
            {
                var group = (Group ?? "").Replace('\\', '/').Trim('/');
                if (group.Length == 0) return Name ?? "";
                return group.Replace("/", " / ") + " / " + (Name ?? "");
            }
        }

        /// <summary>层级拆成数组，供树形选择用。</summary>
        public string[] GroupSegments()
        {
            var group = (Group ?? "").Replace('\\', '/').Trim('/');
            if (group.Length == 0) return new string[0];
            return group.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        }

        public override string ToString()
        {
            return Name ?? "";
        }
    }

    /// <summary>源索引文件（index.json）。</summary>
    public sealed class SourceIndex
    {
        /// <summary>格式标识，例如 iccce-dictation-source/1。</summary>
        public string Schema { get; set; } = "";

        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Updated { get; set; } = "";

        public List<BookRef> Books { get; set; } = new List<BookRef>();

        /// <summary>
        /// 源级默认听写设置（例如官方的"快速/慢速"预设）。
        /// 载入该源的词库时先套用这里，词库自己的 settings 再覆盖，最后才轮到面板上的手动设置。
        /// </summary>
        public BookSettings Settings { get; set; }

        /// <summary>索引自身的地址，用于解析词库相对路径（运行时填充）。</summary>
        public string BaseUrl { get; set; } = "";
    }

    /// <summary>
    /// 词库内嵌的听写设置。老师做词库时可以把「怎么报、怎么显示」一起写进去，
    /// 插件载入词库时自动套用，省得每次上课重新调。
    /// 所有字段都是可选的：没写的沿用面板上的设置。
    /// </summary>
    public sealed class BookSettings
    {
        /// <summary>报读内容：text（原文）/ translation（释义）/ both（原文+释义）/ spell（拼读）。</summary>
        public string PromptMode { get; set; }

        /// <summary>显示格式：text / text-translation / translation / hidden。</summary>
        public string DisplayMode { get; set; }

        /// <summary>默认语言：en-US / zh-CN。</summary>
        public string Language { get; set; }

        /// <summary>随机顺序。</summary>
        public bool? RandomOrder { get; set; }

        /// <summary>读完自动下一个。</summary>
        public bool? AutoAdvance { get; set; }

        /// <summary>每词朗读遍数。</summary>
        public int? RepeatCount { get; set; }

        /// <summary>自动跳词间隔（秒）。</summary>
        public int? IntervalSeconds { get; set; }

        /// <summary>语速 -10 ~ 10。</summary>
        public int? Rate { get; set; }

        /// <summary>指定语音描述，留空按语言自动挑。</summary>
        public string Voice { get; set; }

        public bool IsEmpty
        {
            get
            {
                return string.IsNullOrWhiteSpace(PromptMode)
                    && string.IsNullOrWhiteSpace(DisplayMode)
                    && string.IsNullOrWhiteSpace(Language)
                    && string.IsNullOrWhiteSpace(Voice)
                    && !RandomOrder.HasValue
                    && !AutoAdvance.HasValue
                    && !RepeatCount.HasValue
                    && !IntervalSeconds.HasValue
                    && !Rate.HasValue;
            }
        }

        /// <summary>
        /// 合并两层设置：overrides 里写了的字段优先，没写的沿用 baseSettings。
        /// 典型用法是「源预设（快速/慢速）」作底、「词库自带设置」覆盖。
        /// </summary>
        public static BookSettings Combine(BookSettings baseSettings, BookSettings overrides)
        {
            if (baseSettings == null || baseSettings.IsEmpty) return overrides;
            if (overrides == null || overrides.IsEmpty) return baseSettings;

            return new BookSettings
            {
                PromptMode = Pick(overrides.PromptMode, baseSettings.PromptMode),
                DisplayMode = Pick(overrides.DisplayMode, baseSettings.DisplayMode),
                Language = Pick(overrides.Language, baseSettings.Language),
                Voice = Pick(overrides.Voice, baseSettings.Voice),
                RandomOrder = overrides.RandomOrder ?? baseSettings.RandomOrder,
                AutoAdvance = overrides.AutoAdvance ?? baseSettings.AutoAdvance,
                RepeatCount = overrides.RepeatCount ?? baseSettings.RepeatCount,
                IntervalSeconds = overrides.IntervalSeconds ?? baseSettings.IntervalSeconds,
                Rate = overrides.Rate ?? baseSettings.Rate
            };
        }

        private static string Pick(string preferred, string fallback)
        {
            return string.IsNullOrWhiteSpace(preferred) ? fallback : preferred;
        }
    }
}
