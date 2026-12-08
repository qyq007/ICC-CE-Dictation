using System;
using System.Text.RegularExpressions;
using IccCeDictation.Models;

namespace IccCeDictation.Services
{
    /// <summary>
    /// 把一行文本解析成 "原文 + 译文"。
    /// 支持的常见写法（按优先级尝试）：
    ///   apple\t苹果              （制表符，docx 表格行也用这个）
    ///   apple  -  苹果           （带空格的短横线 / 破折号）
    ///   apple—苹果  apple–苹果   （不带空格的破折号）
    ///   apple：苹果  apple: 苹果 （冒号，中英文均可）
    ///   apple, 苹果  apple，苹果 （逗号，中英文均可）
    ///   apple    苹果            （连续空格）
    ///   apple苹果                （中英文边界，最常见的无分隔符写法）
    ///   1. apple 苹果            （自动去掉行首序号）
    /// </summary>
    public static class TextLineParser
    {
        // 行首序号：1. 1、 (1) （1） 1)
        private static readonly Regex LeadingIndex = new Regex(
            @"^\s*(?:[（(]\s*\d{1,3}\s*[）)]|\d{1,3}\s*[.、．)）])\s*",
            RegexOptions.Compiled);

        // 带空格的短横线 / 破折号 / 等号
        private static readonly Regex SpacedDash = new Regex(
            @"\s+(?:-{1,2}|—{1,2}|–{1,2}|=|＝)\s+",
            RegexOptions.Compiled);

        // 不带空格的破折号（英文连字符不算，避免拆坏 ice-cream）
        private static readonly Regex TightDash = new Regex(
            @"[—–]{1,2}",
            RegexOptions.Compiled);

        private static readonly Regex MultiSpace = new Regex(@"[ \u00A0]{2,}", RegexOptions.Compiled);

        // 表头 / 说明行
        private static readonly Regex HeaderLike = new Regex(
            @"^(?:unit|lesson|module|part|chapter)\s*\d|词汇表|单词表|生字表|听写单|序号\s*$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static bool TryParse(string raw, out WordEntry entry)
        {
            entry = null;
            if (raw == null) return false;

            var line = raw.Replace('\u3000', ' ').Trim();
            if (line.Length == 0) return false;

            line = LeadingIndex.Replace(line, "").Trim();
            if (line.Length == 0) return false;
            if (!HasWordChar(line)) return false;
            if (LooksLikeHeader(line)) return false;

            string left, right;

            // 1) 制表符（docx 表格、Excel 粘贴）
            if (TrySplitAt(line, '\t', out left, out right))
                return Build(left, right, out entry);

            // 2) 带空格的短横线 / 破折号
            var m = SpacedDash.Match(line);
            if (m.Success)
                return Build(line.Substring(0, m.Index), line.Substring(m.Index + m.Length), out entry);

            // 3) 不带空格的破折号
            m = TightDash.Match(line);
            if (m.Success)
                return Build(line.Substring(0, m.Index), line.Substring(m.Index + m.Length), out entry);

            // 4) 冒号
            if (TrySplitAt(line, '：', out left, out right) || TrySplitAt(line, ':', out left, out right))
                return Build(left, right, out entry);

            // 5) 逗号（两侧不能都是纯中文，否则 "苹果，苹果树" 会被拆坏）
            if ((TrySplitAt(line, ',', out left, out right) || TrySplitAt(line, '，', out left, out right))
                && !(IsAllCjk(left) && IsAllCjk(right)))
                return Build(left, right, out entry);

            // 6) 连续空格
            m = MultiSpace.Match(line);
            if (m.Success)
                return Build(line.Substring(0, m.Index), line.Substring(m.Index + m.Length), out entry);

            // 7) 单个空格，且两侧一边是拉丁字母一边是中文
            int space = line.IndexOf(' ');
            if (space > 0 && space < line.Length - 1)
            {
                left = line.Substring(0, space);
                right = line.Substring(space + 1);
                if (IsScriptBoundaryPair(left, right))
                    return Build(left, right, out entry);
            }

            // 8) 直接相连的中英文边界："apple苹果"
            if (TrySplitAtScriptBoundary(line, out left, out right))
                return Build(left, right, out entry);

            // 9) 只有一项
            entry = new WordEntry { Text = Clean(line), Translation = "" };
            return entry.Text.Length > 0;
        }

        private static bool Build(string left, string right, out WordEntry entry)
        {
            left = Clean(left);
            right = Clean(right);
            if (left.Length == 0 && right.Length == 0)
            {
                entry = null;
                return false;
            }

            // 中文写前面（"苹果 apple"）时自动对调，保证 Text 是被听写的那一侧
            if (left.Length > 0 && right.Length > 0 && IsAllCjk(left) && HasLatin(right))
            {
                var tmp = left;
                left = right;
                right = tmp;
            }

            entry = new WordEntry { Text = left, Translation = right };
            return left.Length > 0 || right.Length > 0;
        }

        private static bool TrySplitAt(string line, char separator, out string left, out string right)
        {
            int i = line.IndexOf(separator);
            if (i <= 0 || i >= line.Length - 1)
            {
                left = right = null;
                return false;
            }

            left = line.Substring(0, i);
            right = line.Substring(i + 1);
            return true;
        }

        private static bool TrySplitAtScriptBoundary(string line, out string left, out string right)
        {
            for (int i = 1; i < line.Length; i++)
            {
                char cur = line[i];
                if (!IsCjk(cur) && !IsLatinLetter(cur)) continue;

                // 往回跳过空格，找到真正的上一个非空白字符，
                // 这样 "take part in 参加" 这种多词短语也能在中文处切开
                int j = i - 1;
                while (j >= 0 && (line[j] == ' ' || line[j] == '\t')) j--;
                if (j < 0) continue;

                char prev = line[j];
                if ((IsLatinLetter(prev) && IsCjk(cur)) || (IsCjk(prev) && IsLatinLetter(cur)))
                {
                    left = line.Substring(0, j + 1);
                    right = line.Substring(i);
                    return true;
                }
            }

            left = right = null;
            return false;
        }

        private static bool IsScriptBoundaryPair(string left, string right)
        {
            return (HasLatin(left) && IsAllCjk(right)) || (IsAllCjk(left) && HasLatin(right));
        }

        private static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Trim().Trim('\t', ' ');
            // 去掉成对的引号和尾部句号，保留词性括号
            s = s.Trim('"', '\'', '“', '”', '‘', '’');
            if (s.Length > 0 && (s[s.Length - 1] == '。' || s[s.Length - 1] == ';' || s[s.Length - 1] == '；'))
                s = s.Substring(0, s.Length - 1);
            return s.Trim();
        }

        private static bool LooksLikeHeader(string line)
        {
            if (HeaderLike.IsMatch(line)) return true;
            // "英文 中文" / "单词 释义" 这类表头
            if (line.Length <= 16)
            {
                bool hasWordCol = line.Contains("单词") || line.Contains("英文") || line.Contains("拼音") || line.Contains("生字");
                bool hasMeanCol = line.Contains("释义") || line.Contains("词义") || line.Contains("中文") || line.Contains("翻译") || line.Contains("意思");
                if (hasWordCol && hasMeanCol) return true;
            }
            return false;
        }

        private static bool HasWordChar(string s)
        {
            foreach (char c in s)
            {
                if (char.IsLetterOrDigit(c)) return true;
            }
            return false;
        }

        public static bool IsCjk(char c)
        {
            return (c >= 0x4E00 && c <= 0x9FFF)
                || (c >= 0x3400 && c <= 0x4DBF)
                || (c >= 0xF900 && c <= 0xFAFF);
        }

        private static bool IsLatinLetter(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
        }

        private static bool HasLatin(string s)
        {
            foreach (char c in s)
                if (IsLatinLetter(c)) return true;
            return false;
        }

        private static bool IsAllCjk(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            bool any = false;
            foreach (char c in s)
            {
                if (IsLatinLetter(c)) return false;
                if (IsCjk(c)) any = true;
            }
            return any;
        }

        /// <summary>文本是否包含中文（用于挑选中文 / 英文语音）。</summary>
        public static bool ContainsChinese(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (char c in s)
            {
                if (c >= 0x4E00 && c <= 0x9FFF) return true;
                if (c >= 0x3400 && c <= 0x4DBF) return true;
            }
            return false;
        }
    }
}
