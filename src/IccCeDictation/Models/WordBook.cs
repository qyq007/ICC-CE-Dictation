using System;
using System.Collections.Generic;

namespace IccCeDictation.Models
{
    /// <summary>一个词库文件（对应一个 json）。</summary>
    public sealed class WordBook
    {
        public string Name { get; set; } = "";
        public string Subject { get; set; } = "";
        public string Language { get; set; } = "";
        public string Description { get; set; } = "";
        public List<WordEntry> Items { get; set; } = new List<WordEntry>();
    }
}
