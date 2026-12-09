using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace IccCeDictation.Views
{
    /// <summary>
    /// 面板上「当前词库」的那个框：显示「人教版 / 八年级 / Unit 1」，点一下弹出目录树。
    /// 之所以不用 ComboBox：词库现在按 版本/年级/单元 分级，下拉框放不下层级。
    /// </summary>
    internal sealed class BookPathButton : Border
    {
        private readonly TextBlock _label;
        private readonly TextBlock _chevron;
        private readonly Action _onClick;

        private bool _enabled = true;
        private bool _hover;

        public BookPathButton(string text, Action onClick, double width)
        {
            _onClick = onClick;

            Width = width;
            Height = 27;
            CornerRadius = new CornerRadius(7);
            Background = Brushes.White;
            BorderBrush = UiKit.BorderBrush;
            BorderThickness = new Thickness(1);
            Cursor = Cursors.Hand;
            SnapsToDevicePixels = true;
            VerticalAlignment = VerticalAlignment.Center;
            Margin = new Thickness(0, 0, 8, 0);

            _label = new TextBlock
            {
                Text = text ?? "",
                FontSize = 12.5,
                FontFamily = UiKit.UiFont,
                Foreground = UiKit.TextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };

            _chevron = new TextBlock
            {
                Text = "▾",
                FontSize = 10,
                FontFamily = UiKit.UiFont,
                Foreground = UiKit.Muted,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Grid.SetColumn(_label, 0);
            Grid.SetColumn(_chevron, 1);
            grid.Children.Add(_label);
            grid.Children.Add(_chevron);

            Padding = new Thickness(9, 0, 8, 0);
            Child = grid;

            MouseLeftButtonUp += (s, e) =>
            {
                if (_enabled) _onClick?.Invoke();
            };
            MouseEnter += (s, e) =>
            {
                _hover = true;
                ApplyBackground();
            };
            MouseLeave += (s, e) =>
            {
                _hover = false;
                ApplyBackground();
            };
        }

        public string Text
        {
            get { return _label.Text; }
            set
            {
                _label.Text = value ?? "";
                ToolTip = string.IsNullOrWhiteSpace(value) ? null : value;
            }
        }

        public void SetEnabled(bool enabled)
        {
            _enabled = enabled;
            Opacity = enabled ? 1.0 : 0.55;
            Cursor = enabled ? Cursors.Hand : Cursors.Arrow;
            _chevron.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            ApplyBackground();
        }

        private void ApplyBackground()
        {
            Background = _enabled && _hover ? UiKit.ChipHover : Brushes.White;
        }
    }
}
