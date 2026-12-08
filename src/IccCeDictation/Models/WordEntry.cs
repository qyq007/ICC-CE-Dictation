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

        /// <summary>按报读模式取要朗读的文本。</summary>
        public string GetSpeakText(string promptMode)
        {
            if (!string.IsNullOrWhiteSpace(Prompt)) return Prompt.Trim();
            if (string.Equals(promptMode, "translation", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(Translation))
                return Translation.Trim();
            return (Text ?? "").Trim();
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
