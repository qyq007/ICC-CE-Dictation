using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace IccCeDictation.Views
{
    /// <summary>
    /// 面板用的一套轻量控件工厂。全部用代码构建，不走 XAML ——
    /// 插件由宿主在独立的 AssemblyLoadContext 里加载，代码构建能避开 BAML / pack URI 的定位问题。
    /// </summary>
    internal static class UiKit
    {
        public static readonly Brush Accent = Hex("#2F6FEB");
        public static readonly Brush AccentHover = Hex("#1F5BD0");
        public static readonly Brush TextBrush = Hex("#1B1F24");
        public static readonly Brush Muted = Hex("#6B7280");
        public static readonly Brush Faint = Hex("#9AA3AF");
        public static readonly Brush BorderBrush = Hex("#E3E8EF");
        public static readonly Brush Chip = Hex("#F1F4F9");
        public static readonly Brush ChipHover = Hex("#E4EBF7");
        public static readonly Brush Card = Hex("#F8FAFD");
        public static readonly Brush Danger = Hex("#D93025");
        public static readonly Brush Success = Hex("#1A7F45");

        public static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Segoe UI, sans-serif");

        public static Brush Hex(string value)
        {
            var brush = new BrushConverter().ConvertFromString(value) as Brush;
            return brush ?? Brushes.Gray;
        }

        public static TextBlock Label(string text, double size = 12.5, Brush foreground = null, FontWeight? weight = null)
        {
            return new TextBlock
            {
                Text = text ?? "",
                FontSize = size,
                Foreground = foreground ?? TextBrush,
                FontFamily = UiFont,
                FontWeight = weight ?? FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.NoWrap
            };
        }

        public static StackPanel Row(double topMargin = 0, double spacing = 0)
        {
            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, topMargin, 0, 0)
            };
            return panel;
        }

        public static StackPanel VStack(double topMargin = 0)
        {
            return new StackPanel
            {
                Orientation = Orientation.Vertical,
                Margin = new Thickness(0, topMargin, 0, 0)
            };
        }

        public static CheckBox Check(string text, bool isChecked, Action<bool> changed)
        {
            var box = new CheckBox
            {
                Content = text,
                IsChecked = isChecked,
                FontSize = 12.5,
                FontFamily = UiFont,
                Foreground = TextBrush,
                VerticalAlignment = VerticalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 14, 0),
                Cursor = Cursors.Hand
            };
            box.Checked += (s, e) => changed?.Invoke(true);
            box.Unchecked += (s, e) => changed?.Invoke(false);
            return box;
        }

        public static ComboBox Combo(double width, Action changed)
        {
            var combo = new ComboBox
            {
                Width = width,
                FontSize = 12.5,
                FontFamily = UiFont,
                Height = 27,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            if (changed != null)
                combo.SelectionChanged += (s, e) => changed();
            return combo;
        }

        public static Border CardBox(UIElement child, double height)
        {
            return new Border
            {
                Height = height,
                Background = Card,
                BorderBrush = BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Margin = new Thickness(0, 10, 0, 10),
                Child = child
            };
        }

        public static Border Separator()
        {
            return new Border
            {
                Height = 1,
                Background = BorderBrush,
                Margin = new Thickness(0, 10, 0, 0)
            };
        }
    }

    internal enum PillStyle
    {
        Default,
        Primary,
        Toggle,
        Danger
    }

    /// <summary>扁平胶囊按钮。用 Border 实现，避免 WPF 默认按钮主题在宿主里显得突兀。</summary>
    internal sealed class PillButton : Border
    {
        private readonly TextBlock _label;
        private readonly Action _onClick;
        private readonly Brush _normalBackground;
        private readonly Brush _hoverBackground;
        private readonly Brush _normalForeground;
        private readonly PillStyle _style;

        private bool _active;
        private bool _enabled = true;

        public PillButton(string text, Action onClick, PillStyle style = PillStyle.Default, double fontSize = 12.5)
        {
            _onClick = onClick;
            _style = style;

            switch (style)
            {
                case PillStyle.Primary:
                    _normalBackground = UiKit.Accent;
                    _hoverBackground = UiKit.AccentHover;
                    _normalForeground = Brushes.White;
                    break;
                case PillStyle.Danger:
                    _normalBackground = UiKit.Chip;
                    _hoverBackground = UiKit.Hex("#FBE3E1");
                    _normalForeground = UiKit.Danger;
                    break;
                default:
                    _normalBackground = UiKit.Chip;
                    _hoverBackground = UiKit.ChipHover;
                    _normalForeground = UiKit.TextBrush;
                    break;
            }

            _label = new TextBlock
            {
                Text = text ?? "",
                FontSize = fontSize,
                FontFamily = UiKit.UiFont,
                FontWeight = FontWeights.Medium,
                Foreground = _normalForeground,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            Background = _normalBackground;
            CornerRadius = new CornerRadius(7);
            Padding = new Thickness(13, 7, 13, 7);
            Margin = new Thickness(0, 0, 6, 0);
            Cursor = Cursors.Hand;
            VerticalAlignment = VerticalAlignment.Center;
            SnapsToDevicePixels = true;
            Child = _label;

            MouseLeftButtonUp += (s, e) =>
            {
                if (!_enabled) return;
                _onClick?.Invoke();
            };
            MouseEnter += (s, e) =>
            {
                if (_enabled && !_active) Background = _hoverBackground;
            };
            MouseLeave += (s, e) =>
            {
                if (_enabled && !_active) Background = _normalBackground;
            };
        }

        public string Text
        {
            get { return _label.Text; }
            set { _label.Text = value ?? ""; }
        }

        public void SetActive(bool active)
        {
            _active = active;
            if (_style == PillStyle.Toggle || _style == PillStyle.Primary)
            {
                Background = active ? UiKit.Accent : _normalBackground;
                _label.Foreground = active ? Brushes.White : _normalForeground;
                _label.FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium;
            }
        }

        public void SetEnabled(bool enabled)
        {
            _enabled = enabled;
            Opacity = enabled ? 1.0 : 0.42;
            Cursor = enabled ? Cursors.Hand : Cursors.Arrow;
        }
    }
}
