using System;
using System.Collections.Generic;

namespace IccCeDictation.Models
{
    /// <summary>一个词库文件（对应一个 json）。</summary>
    public sealed class WordBook
    {
        /// <summary>格式标识，例如 iccce-dictation-book/1。</summary>
        public string Schema { get; set; } = "";

        /// <summary>词库标识（在源里唯一）。本地文件可留空，用文件名代替。</summary>
        public string Id { get; set; } = "";

        public string Name { get; set; } = "";
        public string Subject { get; set; } = "";
        public string Language { get; set; } = "";
        public string Description { get; set; } = "";
        public string Version { get; set; } = "";

        /// <summary>词库自带的听写设置，可空。</summary>
        public BookSettings Settings { get; set; }

        public List<WordEntry> Items { get; set; } = new List<WordEntry>();

        public int Count
        {
            get { return Items == null ? 0 : Items.Count; }
        }
    }
}
