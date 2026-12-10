using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace IccCeDictation.Views
{
    /// <summary>
    /// 面板内的「抽屉」：词库源管理、选择词库这类短界面不再另开顶层窗口，
    /// 直接盖在听写面板自己身上。
    ///
    /// 为什么这么做：宿主白板窗口在 PPT 模式下常驻置顶层，而且会不断把自己提回最上。
    /// 插件另外开的窗口无论怎么置顶、怎么降宿主，都会和它来回拉锯——屏幕上就是两个窗口
    /// 一闪一闪地抢。同一窗口内的两块内容之间不存在 Z 序，从根上没得抢。
    ///
    /// 用法：
    ///   sheet.Show("选择词库", content, () => window.Finish(false));
    ///   window.Finished += (s, ok) => sheet.Close();
    /// </summary>
    internal sealed class PanelSheet : Grid
    {
        private readonly TextBlock _title = new TextBlock();
        private readonly ContentControl _body = new ContentControl();
        private Action _onCancel;
        private bool _open;

        public PanelSheet()
        {
            Visibility = Visibility.Collapsed;
            Background = Brushes.White;
            Focusable = true;
            // 铺满整个面板（Grid 的高度由下面的面板内容决定），不能给固定高度，
            // 否则会缩在中间、上下露出面板原本的内容
            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Stretch;

            var dock = new DockPanel { Margin = new Thickness(16, 12, 16, 14) };

            var header = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _title.FontSize = 15;
            _title.FontWeight = FontWeights.SemiBold;
            _title.FontFamily = UiKit.UiFont;
            _title.Foreground = UiKit.TextBrush;
            _title.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_title, 0);
            header.Children.Add(_title);

            var back = new PillButton("返回", Cancel, PillStyle.Default, 12);
            Grid.SetColumn(back, 1);
            header.Children.Add(back);

            DockPanel.SetDock(header, Dock.Top);
            dock.Children.Add(header);

            _body.VerticalContentAlignment = VerticalAlignment.Stretch;
            _body.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            _body.Focusable = false;
            dock.Children.Add(_body);

            Children.Add(dock);

            PreviewKeyDown += OnKeyDown;
        }

        public bool IsOpen => _open;

        /// <summary>把 <paramref name="content"/> 盖到面板上；点「返回」或按 Esc 时回调 <paramref name="onCancel"/>。</summary>
        public void Show(string title, UIElement content, Action onCancel)
        {
            _title.Text = title ?? "";
            _body.Content = content;
            _onCancel = onCancel;

            _open = true;
            Visibility = Visibility.Visible;

            // 让 Esc、方向键先落到这一层
            Focus();
        }

        /// <summary>收起（已收起时什么也不做，可以从回调里安全地重复调用）。</summary>
        public void Close()
        {
            if (!_open) return;

            _open = false;
            _onCancel = null;
            _body.Content = null;
            Visibility = Visibility.Collapsed;
        }

        private void Cancel()
        {
            if (!_open) return;

            var callback = _onCancel;

            // 先把自己收起来再回调，避免回调里再调 Close() 绕回来
            _open = false;
            _onCancel = null;
            _body.Content = null;
            Visibility = Visibility.Collapsed;

            if (callback != null) callback();
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (!_open) return;

            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Cancel();
            }
        }
    }
}
