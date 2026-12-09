using System;

namespace IccCeDictation.Models
{
    /// <summary>报读模式的取值与别名归一化。</summary>
    public static class PromptModes
    {
        public const string Text = "text";
        public const string Translation = "translation";
        public const string Both = "both";
        public const string Spell = "spell";

        public static readonly string[] All = { Text, Translation, Both, Spell };

        public static readonly string[] Labels = { "原文", "释义", "原文+释义", "拼读" };

        /// <summary>把各种写法归一到标准值；无法识别时返回 fallback。</summary>
        public static string Normalize(string value, string fallback = Text)
        {
            var v = (value ?? "").Trim().ToLowerInvariant();
            switch (v)
            {
                case "":
                    return fallback;
                case "text":
                case "word":
                case "原文":
                case "单词":
                case "词语":
                    return Text;
                case "translation":
                case "meaning":
                case "cn":
                case "zh":
                case "释义":
                case "中文":
                case "翻译":
                    return Translation;
                case "both":
                case "text+translation":
                case "text-translation":
                case "原文+释义":
                case "双语":
                    return Both;
                case "spell":
                case "spelling":
                case "拼读":
                case "拼写":
                case "字母":
                    return Spell;
                default:
                    return fallback;
            }
        }

        public static int IndexOf(string value)
        {
            var normalized = Normalize(value);
            for (int i = 0; i < All.Length; i++)
            {
                if (All[i] == normalized) return i;
            }
            return 0;
        }

        public static string LabelOf(string value)
        {
            return Labels[IndexOf(value)];
        }
    }

    /// <summary>卡片显示格式的取值与别名归一化。</summary>
    public static class DisplayModes
    {
        /// <summary>只显示原文。</summary>
        public const string Text = "text";

        /// <summary>原文 + 释义（原文大字，释义小字）。</summary>
        public const string TextTranslation = "text-translation";

        /// <summary>只显示释义（听原文写中文时用）。</summary>
        public const string Translation = "translation";

        /// <summary>什么都不显示，只朗读。</summary>
        public const string Hidden = "hidden";

        public static readonly string[] All = { Text, TextTranslation, Translation, Hidden };

        public static readonly string[] Labels = { "文字", "文字+释义", "仅释义", "不显示" };

        public static string Normalize(string value, string fallback = Text)
        {
            var v = (value ?? "").Trim().ToLowerInvariant();
            switch (v)
            {
                case "":
                    return fallback;
                case "text":
                case "word":
                case "文字":
                case "原文":
                    return Text;
                case "text-translation":
                case "text+translation":
                case "both":
                case "文字+释义":
                case "双语":
                    return TextTranslation;
                case "translation":
                case "meaning":
                case "释义":
                case "中文":
                case "仅释义":
                    return Translation;
                case "hidden":
                case "none":
                case "hide":
                case "不显示":
                case "隐藏":
                    return Hidden;
                default:
                    return fallback;
            }
        }

        public static int IndexOf(string value)
        {
            var normalized = Normalize(value);
            for (int i = 0; i < All.Length; i++)
            {
                if (All[i] == normalized) return i;
            }
            return 0;
        }

        public static string LabelOf(string value)
        {
            return Labels[IndexOf(value)];
        }
    }

    /// <summary>大屏窗口的两种模式。</summary>
    public static class BigScreenModes
    {
        /// <summary>准备模式：整本书按顺序铺开，当前词高亮，可点词跳转。</summary>
        public const string Prepare = "prepare";

        /// <summary>跟读模式：左边 5 个词的滚动列，右边大字 + 自动朗读。</summary>
        public const string Follow = "follow";

        public static readonly string[] All = { Prepare, Follow };

        public static readonly string[] Labels = { "准备", "跟读" };

        public static string Normalize(string value, string fallback = Follow)
        {
            var v = (value ?? "").Trim().ToLowerInvariant();
            switch (v)
            {
                case "prepare":
                case "ready":
                case "准备":
                case "准备模式":
                    return Prepare;
                case "follow":
                case "repeat":
                case "跟读":
                case "跟读模式":
                    return Follow;
                default:
                    return fallback;
            }
        }
    }
}
