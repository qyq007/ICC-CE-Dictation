using System;
using System.Collections.Generic;

namespace IccCeDictation.Models
{
    /// <summary>单个学科的配置：用哪个源的哪个词库 / 本地文件 + 语言 + 显示名。</summary>
    public sealed class SubjectSetting
    {
        /// <summary>学科显示名，例如 "英语" / "语文"。</summary>
        public string DisplayName { get; set; } = "";

        /// <summary>该学科默认语音语言，用于挑选本地 TTS 声音：en-US / zh-CN。</summary>
        public string Language { get; set; } = "";

        /// <summary>词库源 Id。为空表示用下面的本地文件。</summary>
        public string SourceId { get; set; } = "";

        /// <summary>源里的词库 Id。SourceId 非空时生效。</summary>
        public string BookId { get; set; } = "";

        /// <summary>本地词库 json 路径（SourceId 为空时使用）。相对路径相对于插件配置目录。</summary>
        public string SourcePath { get; set; } = "";

        public bool UsesSource
        {
            get { return !string.IsNullOrWhiteSpace(SourceId); }
        }
    }

    /// <summary>插件设置，持久化在插件配置目录的 dictation.settings.json。</summary>
    public sealed class DictationSettings
    {
        /// <summary>当前学科：english / chinese。</summary>
        public string ActiveSubject { get; set; } = "english";

        public SubjectSetting English { get; set; } = new SubjectSetting
        {
            DisplayName = "英语",
            Language = "en-US"
        };

        public SubjectSetting Chinese { get; set; } = new SubjectSetting
        {
            DisplayName = "语文",
            Language = "zh-CN"
        };

        /// <summary>用户自己添加的词库源。官方源不在这里，由代码内置。</summary>
        public List<WordBookSource> Sources { get; set; } = new List<WordBookSource>();

        /// <summary>随机顺序听写。</summary>
        public bool RandomOrder { get; set; } = true;

        /// <summary>卡片显示格式：text / text-translation / translation / hidden。</summary>
        public string DisplayMode { get; set; } = DisplayModes.Text;

        /// <summary>读完一个词后自动跳到下一个。</summary>
        public bool AutoAdvance { get; set; } = true;

        /// <summary>自动跳词间隔（秒）。</summary>
        public int IntervalSeconds { get; set; } = 4;

        /// <summary>每个词朗读遍数。</summary>
        public int RepeatCount { get; set; } = 1;

        /// <summary>语速，SAPI 范围 -10 ~ 10。</summary>
        public int Rate { get; set; }

        /// <summary>音量 0 ~ 100。</summary>
        public int Volume { get; set; } = 100;

        /// <summary>报读内容：text / translation / both / spell。</summary>
        public string PromptMode { get; set; } = PromptModes.Text;

        /// <summary>中文语音（按 SAPI 语音描述匹配，留空则自动选第一个中文语音）。</summary>
        public string VoiceChinese { get; set; } = "";

        /// <summary>英文语音。</summary>
        public string VoiceEnglish { get; set; } = "";

        #region TTS 引擎（通用格式）

        /// <summary>
        /// 朗读引擎：<c>system</c> = Windows 自带 SAPI；<c>external</c> = 用户配置的外部 TTS 程序。
        /// </summary>
        public string TtsEngine { get; set; } = TtsEngines.System;

        /// <summary>
        /// 外部 TTS 的可执行文件（完整路径，或 PATH 里的命令名，如 <c>edge-tts</c>、<c>piper.exe</c>）。
        /// </summary>
        public string TtsCommand { get; set; } = "";

        /// <summary>
        /// 参数模板。可用占位符：
        /// <c>{text}</c> 要读的文本（已带引号）、<c>{voice}</c> 语音名、<c>{out}</c> 输出音频路径（已带引号）、
        /// <c>{rate}</c> 语速 -10~10、<c>{ratePct}</c> 语速百分比（+30% 这种）、<c>{volume}</c> 音量 0~100、
        /// <c>{lang}</c> zh-CN / en-US。
        /// </summary>
        public string TtsArguments { get; set; } = "--voice {voice} --text {text} --write-media {out}";

        /// <summary>外部程序输出的音频扩展名（mp3 / wav / m4a …），决定临时文件的写法。</summary>
        public string TtsOutputExt { get; set; } = "mp3";

        /// <summary>外部程序最长等多久（秒）。在线 TTS 慢的话可以调大。</summary>
        public int TtsTimeoutSeconds { get; set; } = 60;

        #endregion

        /// <summary>一轮听写结束后，按实际报读顺序自动导出 txt。</summary>
        public bool AutoExport { get; set; } = true;

        /// <summary>大屏窗口的缩放倍数（0.6 ~ 2.0），只影响列表与副标题，主词始终最大化。</summary>
        public double BigScreenZoom { get; set; } = 1.0;

        /// <summary>大屏窗口上次用的模式：prepare / follow。</summary>
        public string BigScreenMode { get; set; } = BigScreenModes.Follow;

        /// <summary>大屏窗口置顶：默认开，免得被主界面压住；讲课时要切到别的应用可以关掉。</summary>
        public bool BigScreenTopmost { get; set; } = true;

        /// <summary>跟读模式：每个词朗读遍数。</summary>
        public int FollowRepeatCount { get; set; } = 1;

        /// <summary>跟读模式：两个词之间停多久（秒）。</summary>
        public int FollowIntervalSeconds { get; set; } = 3;

        /// <summary>跟读模式：大字下面显示释义。</summary>
        public bool FollowShowTranslation { get; set; } = true;

        /// <summary>听写面板是独立窗口，默认置顶：它是老师手里的工具面板，不该被主界面压住。</summary>
        public bool PanelTopmost { get; set; } = true;

        /// <summary>听写窗口上次的大小与位置；宽/高为 0 表示还没记过（第一次打开时自动摆位）。</summary>
        public double PanelWidth { get; set; }

        public double PanelHeight { get; set; }

        public double PanelLeft { get; set; }

        public double PanelTop { get; set; }

        /// <summary>取指定学科的配置。</summary>
        public SubjectSetting GetSubject(string key)
        {
            return string.Equals(key, "chinese", StringComparison.OrdinalIgnoreCase) ? Chinese : English;
        }

        /// <summary>取当前学科的配置。</summary>
        public SubjectSetting GetActiveSubject()
        {
            return GetSubject(ActiveSubject);
        }

        /// <summary>补齐缺失字段，避免旧配置文件反序列化后出现 null。</summary>
        public void Normalize()
        {
            if (English == null) English = new SubjectSetting { DisplayName = "英语", Language = "en-US" };
            if (Chinese == null) Chinese = new SubjectSetting { DisplayName = "语文", Language = "zh-CN" };

            if (string.IsNullOrWhiteSpace(English.DisplayName)) English.DisplayName = "英语";
            if (string.IsNullOrWhiteSpace(Chinese.DisplayName)) Chinese.DisplayName = "语文";
            if (string.IsNullOrWhiteSpace(English.Language)) English.Language = "en-US";
            if (string.IsNullOrWhiteSpace(Chinese.Language)) Chinese.Language = "zh-CN";

            if (!string.Equals(ActiveSubject, "chinese", StringComparison.OrdinalIgnoreCase))
                ActiveSubject = "english";

            if (Sources == null) Sources = new List<WordBookSource>();
            PromptMode = PromptModes.Normalize(PromptMode);
            DisplayMode = DisplayModes.Normalize(DisplayMode);

            if (IntervalSeconds < 1) IntervalSeconds = 1;
            if (IntervalSeconds > 60) IntervalSeconds = 60;
            if (RepeatCount < 1) RepeatCount = 1;
            if (RepeatCount > 3) RepeatCount = 3;
            if (Rate < -10) Rate = -10;
            if (Rate > 10) Rate = 10;
            if (Volume < 0) Volume = 0;
            if (Volume > 100) Volume = 100;

            BigScreenMode = BigScreenModes.Normalize(BigScreenMode);
            if (double.IsNaN(BigScreenZoom) || BigScreenZoom < 0.6) BigScreenZoom = 0.6;
            if (BigScreenZoom > 2.0) BigScreenZoom = 2.0;
            if (FollowRepeatCount < 1) FollowRepeatCount = 1;
            if (FollowRepeatCount > 3) FollowRepeatCount = 3;
            if (FollowIntervalSeconds < 1) FollowIntervalSeconds = 1;
            if (FollowIntervalSeconds > 60) FollowIntervalSeconds = 60;

            // TTS 引擎：外部程序的配置可能是从别人的机器导进来的，做一遍温和的清洗
            TtsEngine = TtsEngines.Normalize(TtsEngine);
            TtsCommand = (TtsCommand ?? "").Trim();
            if (string.IsNullOrWhiteSpace(TtsArguments))
                TtsArguments = "--voice {voice} --text {text} --write-media {out}";

            TtsOutputExt = (TtsOutputExt ?? "").Trim().TrimStart('.').ToLowerInvariant();
            if (TtsOutputExt.Length == 0) TtsOutputExt = "mp3";
            if (TtsOutputExt.Length > 8) TtsOutputExt = "mp3";
            if (TtsTimeoutSeconds < 5) TtsTimeoutSeconds = 5;
            if (TtsTimeoutSeconds > 600) TtsTimeoutSeconds = 600;

            // 窗口尺寸：旧配置里没有这几项（都是 0），保持 0 让窗口自己摆；
            // 数值脏了就退回默认，别开出一个比屏幕还大的窗口
            if (double.IsNaN(PanelWidth) || double.IsInfinity(PanelWidth) || PanelWidth < 440 || PanelWidth > 3000)
                PanelWidth = 0;
            if (double.IsNaN(PanelHeight) || double.IsInfinity(PanelHeight) || PanelHeight < 360 || PanelHeight > 3000)
                PanelHeight = 0;
            if (double.IsNaN(PanelLeft) || double.IsInfinity(PanelLeft)) PanelLeft = 0;
            if (double.IsNaN(PanelTop) || double.IsInfinity(PanelTop)) PanelTop = 0;
        }

        /// <summary>兼容旧配置：没有源、也没有本地文件时，指向内置示例词库。</summary>
        public void EnsureDefaultBooks()
        {
            if (!English.UsesSource && string.IsNullOrWhiteSpace(English.SourcePath))
                English.SourcePath = "words/english.json";
            if (!Chinese.UsesSource && string.IsNullOrWhiteSpace(Chinese.SourcePath))
                Chinese.SourcePath = "words/chinese.json";
        }
    }
}
