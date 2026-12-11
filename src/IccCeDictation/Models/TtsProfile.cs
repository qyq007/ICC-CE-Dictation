using System;

namespace IccCeDictation.Models
{
    /// <summary>
    /// 可导入 / 导出的 TTS 配置。
    ///
    /// 只带「引擎怎么调」这一层，不含路径相关的本机信息（临时目录、源配置等），
    /// 所以可以直接发给同事，或者拷到另一台电脑上导入。
    /// </summary>
    public sealed class TtsProfile
    {
        /// <summary>引擎：system / external。</summary>
        public string Engine { get; set; } = TtsEngines.System;

        /// <summary>外部程序（完整路径或命令名）。</summary>
        public string Command { get; set; } = "";

        /// <summary>参数模板，占位符见 <see cref="DictationSettings.TtsArguments"/>。</summary>
        public string Arguments { get; set; } = "--voice {voice} --text {text} --write-media {out}";

        /// <summary>输出音频扩展名。</summary>
        public string OutputExt { get; set; } = "mp3";

        /// <summary>外部程序超时（秒）。</summary>
        public int TimeoutSeconds { get; set; } = 60;

        public string VoiceChinese { get; set; } = "";

        public string VoiceEnglish { get; set; } = "";

        public static TtsProfile From(DictationSettings settings)
        {
            if (settings == null) return new TtsProfile();

            return new TtsProfile
            {
                Engine = TtsEngines.Normalize(settings.TtsEngine),
                Command = settings.TtsCommand ?? "",
                Arguments = settings.TtsArguments ?? "",
                OutputExt = settings.TtsOutputExt ?? "mp3",
                TimeoutSeconds = settings.TtsTimeoutSeconds <= 0 ? 60 : settings.TtsTimeoutSeconds,
                VoiceChinese = settings.VoiceChinese ?? "",
                VoiceEnglish = settings.VoiceEnglish ?? ""
            };
        }

        public void ApplyTo(DictationSettings settings)
        {
            if (settings == null) return;

            settings.TtsEngine = TtsEngines.Normalize(Engine);
            settings.TtsCommand = (Command ?? "").Trim();
            if (!string.IsNullOrWhiteSpace(Arguments)) settings.TtsArguments = Arguments.Trim();
            settings.TtsOutputExt = (OutputExt ?? "").Trim().TrimStart('.');
            settings.TtsTimeoutSeconds = TimeoutSeconds <= 0 ? 60 : TimeoutSeconds;
            settings.VoiceChinese = VoiceChinese ?? "";
            settings.VoiceEnglish = VoiceEnglish ?? "";

            settings.Normalize();
            EnsureCommand(settings);
        }

        /// <summary>选了外部引擎却没填程序：退回系统语音，免得导入后一读就报错。</summary>
        private static void EnsureCommand(DictationSettings settings)
        {
            if (TtsEngines.Normalize(settings.TtsEngine) == TtsEngines.External
                && string.IsNullOrWhiteSpace(settings.TtsCommand))
            {
                settings.TtsEngine = TtsEngines.System;
            }
        }
    }
}
