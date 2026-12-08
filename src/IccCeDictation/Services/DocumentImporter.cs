using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using IccCeDictation.Models;

namespace IccCeDictation.Services
{
    /// <summary>导入结果。</summary>
    public sealed class ImportResult
    {
        public string SourcePath { get; set; } = "";
        public List<WordEntry> Items { get; } = new List<WordEntry>();
        public List<string> Warnings { get; } = new List<string>();
        public int SkippedLines { get; set; }
    }

    /// <summary>
    /// 从 .txt / .docx 读取 "英文 - 中文" 形式的词表。
    /// 只用框架自带的 ZipArchive + XLinq，不依赖任何第三方库（插件包不允许带 DLL）。
    /// </summary>
    public static class DocumentImporter
    {
        private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        public static bool IsSupported(string path)
        {
            var ext = Path.GetExtension(path)?.ToLowerInvariant();
            return ext == ".txt" || ext == ".text" || ext == ".csv" || ext == ".docx";
        }

        public static ImportResult Import(string path)
        {
            var result = new ImportResult { SourcePath = path };

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                result.Warnings.Add("文件不存在：" + path);
                return result;
            }

            var ext = Path.GetExtension(path).ToLowerInvariant();
            List<string> lines;

            try
            {
                if (ext == ".docx")
                {
                    lines = ReadDocxLines(path, result.Warnings);
                }
                else if (ext == ".doc")
                {
                    result.Warnings.Add("不支持旧版 .doc 格式，请在 Word 中另存为 .docx 后再导入。");
                    return result;
                }
                else
                {
                    lines = ReadTextLines(path, result.Warnings);
                }
            }
            catch (Exception ex)
            {
                result.Warnings.Add("读取失败：" + ex.Message);
                return result;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;

                WordEntry entry;
                if (!TextLineParser.TryParse(line, out entry) || entry == null || entry.IsEmpty)
                {
                    result.SkippedLines++;
                    continue;
                }

                var key = entry.Text.Trim();
                if (key.Length == 0 || !seen.Add(key))
                {
                    result.SkippedLines++;
                    continue;
                }

                result.Items.Add(entry);
            }

            if (result.Items.Count == 0)
                result.Warnings.Add("没有解析到词条，请确认每行是「英文 中文」形式。");

            return result;
        }

        #region 纯文本

        private static List<string> ReadTextLines(string path, List<string> warnings)
        {
            var text = ReadAllTextSmart(path, warnings);
            var lines = new List<string>();
            using (var reader = new StringReader(text))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                    lines.Add(line);
            }
            return lines;
        }

        /// <summary>优先 UTF-8 / 带 BOM 的 UTF-16，失败后回退到 GB18030（中文 Windows 记事本的常见编码）。</summary>
        private static string ReadAllTextSmart(string path, List<string> warnings)
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0) return "";

            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);

            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

            try
            {
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                // 不是合法 UTF-8，按 GB18030 再试
            }

            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding("GB18030").GetString(bytes);
            }
            catch (Exception)
            {
                warnings.Add("文件不是 UTF-8 / GB18030 编码，可能出现乱码，建议另存为 UTF-8。");
                return Encoding.Latin1.GetString(bytes);
            }
        }

        #endregion

        #region docx

        private static List<string> ReadDocxLines(string path, List<string> warnings)
        {
            var lines = new List<string>();

            using (var archive = ZipFile.OpenRead(path))
            {
                var entry = archive.GetEntry("word/document.xml");
                if (entry == null)
                {
                    warnings.Add("不是有效的 Word 文档（缺少 word/document.xml）。");
                    return lines;
                }

                XDocument doc;
                using (var stream = entry.Open())
                    doc = XDocument.Load(stream);

                var body = doc.Root?.Element(W + "body");
                if (body == null)
                {
                    warnings.Add("Word 文档内容为空。");
                    return lines;
                }

                foreach (var node in body.Elements())
                {
                    if (node.Name == W + "p")
                    {
                        var text = ReadParagraph(node);
                        if (!string.IsNullOrWhiteSpace(text)) lines.Add(text);
                    }
                    else if (node.Name == W + "tbl")
                    {
                        // 表格：一行表格当一行词条，单元格之间用制表符分隔，
                        // 这样「单词 | 释义」两列表格能被正确配对。
                        foreach (var row in node.Elements(W + "tr"))
                        {
                            var cells = new List<string>();
                            foreach (var cell in row.Elements(W + "tc"))
                            {
                                var parts = new List<string>();
                                foreach (var p in cell.Elements(W + "p"))
                                {
                                    var t = ReadParagraph(p);
                                    if (!string.IsNullOrWhiteSpace(t)) parts.Add(t);
                                }
                                cells.Add(string.Join(" ", parts));
                            }

                            var line = string.Join("\t", cells).Trim('\t', ' ');
                            if (!string.IsNullOrWhiteSpace(line)) lines.Add(line);
                        }
                    }
                }
            }

            return lines;
        }

        private static string ReadParagraph(XElement paragraph)
        {
            var sb = new StringBuilder();
            foreach (var el in paragraph.Descendants())
            {
                if (el.Name == W + "t")
                {
                    sb.Append(el.Value);
                }
                else if (el.Name == W + "tab")
                {
                    sb.Append('\t');
                }
                else if (el.Name == W + "br" || el.Name == W + "cr")
                {
                    sb.Append(' ');
                }
            }
            return sb.ToString().Trim();
        }

        #endregion
    }
}
