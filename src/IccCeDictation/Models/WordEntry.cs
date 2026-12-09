using System;
using System.Collections.Generic;

namespace IccCeDictation.Models
{
    /// <summary>
    /// 一条听写词条。Text 是被听写的内容（英文单词 / 中文词语），
    /// Translation 是释义（英语听写时常作为提示或"听中文写英文"的报读内容）。
    /// </summary>
    public sealed class WordEntry
    {
        /// <summary>原文，例如 "apple" 或 "静谧"。</summary>
        public string Text { get; set; } = "";

        /// <summary>译文 / 释义，例如 "苹果" 或 "安静、宁静"。</summary>
        public string Translation { get; set; } = "";

        /// <summary>可选备注，例如词性 "n." 或出处。</summary>
        public string Hint { get; set; } = "";

        /// <summary>可选：自定义报读文本。留空则按报读模式自动选取。</summary>
        public string Prompt { get; set; } = "";

        public bool IsEmpty =>
            string.IsNullOrWhiteSpace(Text) && string.IsNullOrWhiteSpace(Translation);

        /// <summary>按报读模式取要朗读的文本（单段，兼容旧调用）。</summary>
        public string GetSpeakText(string promptMode)
        {
            var segments = GetSpeakSegments(promptMode);
            return segments.Count == 0 ? "" : string.Join(" ", segments);
        }

        /// <summary>
        /// 按报读模式拆成若干朗读段。多段会依次朗读，每段自动挑对应语言的语音，
        /// 所以「原文+释义」会是英文读一遍、中文再读一遍。
        /// </summary>
        public List<string> GetSpeakSegments(string promptMode)
        {
            var segments = new List<string>();
            var mode = PromptModes.Normalize(promptMode);

            if (!string.IsNullOrWhiteSpace(Prompt))
            {
                segments.Add(Prompt.Trim());
                return segments;
            }

            var text = (Text ?? "").Trim();
            var translation = (Translation ?? "").Trim();

            switch (mode)
            {
                case PromptModes.Translation:
                    if (translation.Length > 0) segments.Add(translation);
                    else if (text.Length > 0) segments.Add(text);
                    break;

                case PromptModes.Both:
                    if (text.Length > 0) segments.Add(text);
                    if (translation.Length > 0
                        && !string.Equals(translation, text, StringComparison.OrdinalIgnoreCase))
                        segments.Add(translation);
                    break;

                case PromptModes.Spell:
                    if (text.Length > 0) segments.Add(BuildSpelling(text));
                    break;

                default:
                    if (text.Length > 0) segments.Add(text);
                    else if (translation.Length > 0) segments.Add(translation);
                    break;
            }

            return segments;
        }

        /// <summary>
        /// 拼读文本："apple" → "apple, A P P L E"。
        /// 字母用大写，SAPI 才会读字母名而不是把单个小写字母读成音素。
        /// 中文词没有字母可拼，原样返回。
        /// </summary>
        public static string BuildSpelling(string text)
        {
            var value = (text ?? "").Trim();
            if (value.Length == 0) return "";

            var letters = new List<string>();
            foreach (var c in value)
            {
                if (char.IsLetter(c) && c < 128) letters.Add(char.ToUpperInvariant(c).ToString());
            }

            if (letters.Count == 0) return value;
            if (letters.Count == 1) return value + ", " + letters[0];

            return value + ", " + string.Join(" ", letters);
        }

        /// <summary>卡片副标题：释义 + 备注。</summary>
        public string GetSubtitle()
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Translation)) parts.Add(Translation.Trim());
            if (!string.IsNullOrWhiteSpace(Hint)) parts.Add(Hint.Trim());
            return string.Join("  ·  ", parts);
        }

        public WordEntry Clone()
        {
            return new WordEntry
            {
                Text = Text ?? "",
                Translation = Translation ?? "",
                Hint = Hint ?? "",
                Prompt = Prompt ?? ""
            };
        }

        public override string ToString()
        {
            return string.IsNullOrWhiteSpace(Translation) ? Text : Text + " - " + Translation;
        }
    }
}
