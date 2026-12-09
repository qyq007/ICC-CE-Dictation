using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using IccCeDictation.Models;

namespace IccCeDictation.Services
{
    /// <summary>
    /// 把一轮听写按实际报读顺序导出成 txt。
    ///
    /// 用途是「默写结束后对答案」：学生在纸上写的顺序，和老师报读的顺序是一致的，
    /// 所以这里导出的是队列顺序（随机模式下就是打乱后的顺序），不是词库原始顺序。
    ///
    /// 格式（一行一个词，制表符分隔，方便直接贴进 Excel）：
    ///
    ///   # 八年级英语 Unit 1
    ///   # 2026-12-09 23:40 · 共 22 条 · 顺序同听写
    ///   1. apple	苹果
    ///   2. anywhere	任何地方
    /// </summary>
    public static class DictationExporter
    {
        /// <summary>导出目录：&lt;插件配置目录&gt;\exports</summary>
        public static string ExportsFolder => Path.Combine(WordBookStore.Root, "exports");

        /// <summary>按顺序拼出导出内容（不写文件，便于自测）。</summary>
        public static string BuildText(IList<WordEntry> entries, string bookName, DateTime time)
        {
            var list = entries ?? new List<WordEntry>();
            var name = string.IsNullOrWhiteSpace(bookName) ? "听写" : bookName.Trim();

            var builder = new StringBuilder();
            builder.Append("# ").Append(name).AppendLine();
            builder.Append("# ").Append(time.ToString("yyyy-MM-dd HH:mm"))
                .Append(" · 共 ").Append(list.Count).AppendLine(" 条 · 顺序同听写");

            for (int i = 0; i < list.Count; i++)
            {
                var entry = list[i];
                builder.Append(i + 1).Append(". ").Append((entry.Text ?? "").Trim());

                var extra = ExtraOf(entry);
                if (extra.Length > 0) builder.Append('\t').Append(extra);

                builder.AppendLine();
            }

            return builder.ToString();
        }

        /// <summary>导出到 exports 目录，返回文件完整路径。</summary>
        public static string Export(IList<WordEntry> entries, string bookName)
        {
            var time = DateTime.Now;
            Directory.CreateDirectory(ExportsFolder);

            var path = Path.Combine(ExportsFolder, BuildFileName(bookName, time));
            // 同一秒里连续导出两次时别覆盖前一份
            if (File.Exists(path)) path = Path.Combine(ExportsFolder, BuildFileName(bookName, time, 2));

            // 带 BOM：老师多半会用记事本或 Excel 打开，BOM 能让 Excel 正确认出 UTF-8 中文
            File.WriteAllText(path, BuildText(entries, bookName, time), new UTF8Encoding(true));
            return path;
        }

        /// <summary>文件名：听写-&lt;词库名&gt;-20261209-234010.txt</summary>
        public static string BuildFileName(string bookName, DateTime time, int attempt = 1)
        {
            var name = SafeName(bookName);
            var stamp = time.ToString("yyyyMMdd-HHmmss");
            var suffix = attempt > 1 ? "-" + attempt : "";
            return "听写-" + name + "-" + stamp + suffix + ".txt";
        }

        /// <summary>释义 + 备注，两者都空时返回空串。</summary>
        private static string ExtraOf(WordEntry entry)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(entry.Translation)) parts.Add(entry.Translation.Trim());
            if (!string.IsNullOrWhiteSpace(entry.Hint)) parts.Add(entry.Hint.Trim());
            return string.Join(" ", parts);
        }

        /// <summary>去掉文件名里不能用的字符，过长截断。</summary>
        public static string SafeName(string name)
        {
            var value = (name ?? "").Trim();
            if (value.Length == 0) return "听写";

            foreach (var c in Path.GetInvalidFileNameChars()) value = value.Replace(c, '_');
            value = value.Trim(' ', '.');
            if (value.Length == 0) return "听写";
            return value.Length > 50 ? value.Substring(0, 50) : value;
        }
    }
}
