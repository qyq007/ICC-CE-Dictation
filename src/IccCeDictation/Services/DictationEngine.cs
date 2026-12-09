using System;
using System.Collections.Generic;
using IccCeDictation.Models;

namespace IccCeDictation.Services
{
    /// <summary>
    /// 听写队列：维护词条顺序与当前位置。
    /// 随机模式下整轮打乱，并且不会让新一轮的第一个词和上一轮最后一个词重复。
    /// </summary>
    public sealed class DictationEngine
    {
        private readonly List<WordEntry> _items = new List<WordEntry>();
        private readonly List<int> _order = new List<int>();
        private readonly Random _random = new Random();
        private int _position = -1;
        private string _lastPlayedText;

        public int Count => _order.Count;

        /// <summary>当前进度（从 1 开始，未开始时为 0）。</summary>
        public int Position => _position < 0 ? 0 : Math.Min(_position + 1, _order.Count);

        public WordEntry Current
        {
            get
            {
                if (_position < 0 || _position >= _order.Count) return null;
                return _items[_order[_position]];
            }
        }

        public bool IsFinished => _position >= _order.Count - 1;

        /// <summary>本轮顺序（随机模式下就是打乱后的顺序），大屏按它铺开。</summary>
        public IReadOnlyList<WordEntry> PlayOrder
        {
            get
            {
                var list = new List<WordEntry>(_order.Count);
                foreach (var index in _order) list.Add(_items[index]);
                return list;
            }
        }

        /// <summary>
        /// 本轮已经报读过的词条，顺序与实际听写顺序一致（用于结束后导出 txt）。
        /// 跳到第 N 个就导出前 N 个——和学生在纸上写的顺序对得上。
        /// </summary>
        public List<WordEntry> PlayedEntries()
        {
            var list = new List<WordEntry>();
            for (int i = 0; i <= _position && i < _order.Count; i++) list.Add(_items[_order[i]]);
            return list;
        }

        /// <summary>跳到第 index 个（从 0 开始）。大屏里点词条用。</summary>
        public bool MoveTo(int index)
        {
            if (index < 0 || index >= _order.Count) return false;
            _position = index;
            return true;
        }

        public void Load(IReadOnlyList<WordEntry> items, bool shuffle)
        {
            _items.Clear();
            if (items != null) _items.AddRange(items);
            Reset(shuffle);
        }

        public void Reset(bool shuffle)
        {
            _order.Clear();
            for (int i = 0; i < _items.Count; i++) _order.Add(i);

            if (shuffle && _order.Count > 1)
                Shuffle();

            _position = -1;
        }

        /// <summary>是否打乱顺序。切换开关后立即生效（保持当前词不变）。</summary>
        public void SetShuffle(bool shuffle)
        {
            var current = Current;
            _order.Clear();
            for (int i = 0; i < _items.Count; i++) _order.Add(i);

            if (shuffle && _order.Count > 1)
                Shuffle();

            if (current != null)
            {
                int index = _items.IndexOf(current);
                int orderIndex = index >= 0 ? _order.IndexOf(index) : -1;
                if (orderIndex >= 0)
                {
                    // 把当前词挪到队首，保证「下一词」从它之后开始
                    _order.RemoveAt(orderIndex);
                    _order.Insert(0, index);
                    _position = 0;
                    return;
                }
            }

            _position = -1;
        }

        public WordEntry MoveNext()
        {
            if (_position + 1 >= _order.Count) return null;
            _position++;
            var entry = _items[_order[_position]];
            _lastPlayedText = entry?.Text;
            return entry;
        }

        public WordEntry MovePrevious()
        {
            if (_position <= 0) return null;
            _position--;
            return _items[_order[_position]];
        }

        private void Shuffle()
        {
            for (int i = _order.Count - 1; i > 0; i--)
            {
                int j = _random.Next(i + 1);
                int tmp = _order[i];
                _order[i] = _order[j];
                _order[j] = tmp;
            }

            // 避免新一轮开头撞上上一轮结尾
            if (_order.Count > 1 && !string.IsNullOrEmpty(_lastPlayedText)
                && string.Equals(_items[_order[0]].Text, _lastPlayedText, StringComparison.OrdinalIgnoreCase))
            {
                int swap = _random.Next(1, _order.Count);
                int tmp = _order[0];
                _order[0] = _order[swap];
                _order[swap] = tmp;
            }
        }
    }
}
