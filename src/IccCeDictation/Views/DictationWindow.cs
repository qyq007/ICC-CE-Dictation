using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using IccCeDictation.Models;
using IccCeDictation.Services;

namespace IccCeDictation.Views
{
    /// <summary>
    /// 听写面板的**独立窗口**。
    ///
    /// 以前面板住在宿主的 Popup 里：那个浮层本身是 TOPMOST 的（实测 exstyle 0x8000088），
    /// 于是主界面、浮动栏、弹层三方在同一个置顶层里打架，谁后激活谁在上——
    /// 改 Owner、加定时器、借宿主置顶状态都只能缓解，老师说"啥都要挡"。
    ///
    /// 现在面板搬进自己的顶层窗口：Owner 是宿主主窗口，默认置顶，
    /// 被本进程的窗口压住时由 <see cref="DialogHost"/> 的守卫补一次。
    /// 跟弹层彻底解耦——宿主开关弹层、调浮动栏都不会再带走它。
    ///
    /// 关窗 = 收起（Hide），不是销毁：当前的词、进度、抽屉状态都留着，
    /// 下次点工具栏的「听写」原样回来。真正销毁只在宿主退出时。
    /// </summary>
    internal sealed class DictationWindow : Window
    {
        private const double TitleHeight = 40;

        private readonly DictationPanel _panel;
        private readonly DictationSettings _settings;

        private PillButton _pin;
        private bool _allowClose;

        public DictationWindow(DictationPanel panel, DictationSettings settings)
        {
            _panel = panel ?? throw new ArgumentNullException("panel");
            _settings = settings ?? new DictationSettings();

            Title = "听写助手";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.CanResize;
            ShowInTaskbar = true;
            Background = Brushes.White;
            FontFamily = UiKit.UiFont;
            SnapsToDevicePixels = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Topmost = _settings.PanelTopmost;

            Width = _settings.PanelWidth > 0 ? _settings.PanelWidth : 520;
            Height = _settings.PanelHeight > 0 ? _settings.PanelHeight : 720;
            MinWidth = 460;
            MinHeight = 420;

            // 无系统标题栏，拖动 / 缩放交给 WindowChrome（标题条 40px，边缘 6px 可拉）
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = TitleHeight,
                ResizeBorderThickness = new Thickness(6),
                GlassFrameThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false
            });

            Content = BuildChrome();
            PlaceOnScreen();

            Closing += OnClosing;
        }

        /// <summary>把窗口叫出来（点工具栏「听写」、或大屏关掉后自动回来）。</summary>
        public void ShowPanel()
        {
            if (IsVisible)
            {
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;

                Activate();
                DialogHost.Reassert(this);
                return;
            }

            Topmost = _settings.PanelTopmost;
            if (_pin != null) _pin.SetActive(_settings.PanelTopmost);

            // Owner = 宿主主窗口：Windows 保证被拥有的窗口在拥有者之上
            DialogHost.ShowFloating(this, null, _settings.PanelTopmost);
        }

        /// <summary>收起来（大屏打开时用；状态一律保留）。</summary>
        public void HidePanel()
        {
            SaveBounds();

            if (IsVisible) Hide();
        }

        /// <summary>宿主退出时真正关掉，不走「关闭 = 收起」那条路。</summary>
        public void CloseForShutdown()
        {
            _allowClose = true;

            try
            {
                Close();
            }
            catch (Exception)
            {
                // 退出阶段忽略
            }
        }

        #region 外观

        private UIElement BuildChrome()
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TitleHeight) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var bar = BuildTitleBar();
            Grid.SetRow(bar, 0);
            grid.Children.Add(bar);

            var content = new Border
            {
                Background = Brushes.White,
                Child = _panel
            };
            Grid.SetRow(content, 1);
            grid.Children.Add(content);

            // 无边框窗口自己画一圈边，跟白底内容区分开
            return new Border
            {
                BorderBrush = UiKit.Hex("#D5DCE6"),
                BorderThickness = new Thickness(1),
                Background = Brushes.White,
                Child = grid
            };
        }

        private UIElement BuildTitleBar()
        {
            var bar = new Border
            {
                Background = UiKit.Hex("#F4F7FC"),
                BorderBrush = UiKit.BorderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(12, 0, 8, 0)
            };

            var row = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center };

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            _pin = new PillButton("置顶", TogglePin, PillStyle.Toggle, 11.5);
            _pin.Padding = new Thickness(9, 5, 9, 5);
            _pin.SetActive(_settings.PanelTopmost);
            _pin.ToolTip = "置顶：始终浮在主界面之上（再点一次取消）";
            buttons.Children.Add(_pin);

            var minimize = new PillButton("—", Minimize, PillStyle.Default, 12);
            minimize.Padding = new Thickness(9, 4, 9, 5);
            minimize.ToolTip = "最小化";
            buttons.Children.Add(minimize);

            var close = new PillButton("✕", HidePanel, PillStyle.Danger, 12);
            close.Padding = new Thickness(9, 4, 9, 5);
            close.Margin = new Thickness(0);
            close.ToolTip = "收起（词和进度都留着，下次点「听写」接着用）";
            buttons.Children.Add(close);

            // 标题条整体是 caption（可拖动），按钮要单独放开命中测试才点得到
            WindowChrome.SetIsHitTestVisibleInChrome(_pin, true);
            WindowChrome.SetIsHitTestVisibleInChrome(minimize, true);
            WindowChrome.SetIsHitTestVisibleInChrome(close, true);

            DockPanel.SetDock(buttons, Dock.Right);
            row.Children.Add(buttons);

            var title = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            title.Children.Add(new Border
            {
                Width = 3,
                Height = 15,
                CornerRadius = new CornerRadius(2),
                Background = UiKit.Accent,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            });

            title.Children.Add(UiKit.Label("听写助手", 13, UiKit.TextBrush, FontWeights.SemiBold));
            row.Children.Add(title);

            bar.Child = row;
            return bar;
        }

        #endregion

        #region 摆位与状态

        /// <summary>
        /// 记住的位置必须还落在某块屏幕里（换显示器 / 拔掉投影之后常变），
        /// 否则第一次摆到屏幕右侧居中——那里不挡白板中间。
        /// </summary>
        private void PlaceOnScreen()
        {
            var area = SystemParameters.WorkArea;
            var recorded = _settings.PanelWidth > 0 && _settings.PanelHeight > 0;

            if (recorded && IsOnScreen(_settings.PanelLeft, _settings.PanelTop, Width, Height))
            {
                Left = _settings.PanelLeft;
                Top = _settings.PanelTop;
                return;
            }

            Left = Math.Max(area.Left + 24, area.Right - Width - 48);
            Top = area.Top + Math.Max(24, (area.Height - Height) / 2);
        }

        private static bool IsOnScreen(double left, double top, double width, double height)
        {
            if (double.IsNaN(left) || double.IsNaN(top)) return false;

            var virtualLeft = SystemParameters.VirtualScreenLeft;
            var virtualTop = SystemParameters.VirtualScreenTop;
            var virtualWidth = SystemParameters.VirtualScreenWidth;
            var virtualHeight = SystemParameters.VirtualScreenHeight;

            // 用窗口中心点判断：至少中心还在可见的桌面里，老师才找得到它
            var centerX = left + width / 2;
            var centerY = top + height / 2;

            return centerX >= virtualLeft && centerX <= virtualLeft + virtualWidth
                && centerY >= virtualTop && centerY <= virtualTop + virtualHeight;
        }

        private void TogglePin()
        {
            _settings.PanelTopmost = !_settings.PanelTopmost;

            Topmost = _settings.PanelTopmost;
            _pin.SetActive(_settings.PanelTopmost);

            if (Topmost) DialogHost.Reassert(this);

            SaveBounds();
        }

        private void Minimize()
        {
            WindowState = WindowState.Minimized;
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (!_allowClose)
            {
                // 「关闭」= 收起：当前的词、进度、抽屉状态都留着
                e.Cancel = true;
                HidePanel();
                return;
            }

            SaveBounds();
        }

        private void SaveBounds()
        {
            try
            {
                var bounds = WindowState == WindowState.Normal
                    ? new Rect(Left, Top, ActualWidth, ActualHeight)
                    : RestoreBounds;

                if (bounds.Width <= 0 || bounds.Height <= 0) return;

                _settings.PanelLeft = bounds.Left;
                _settings.PanelTop = bounds.Top;
                _settings.PanelWidth = bounds.Width;
                _settings.PanelHeight = bounds.Height;

                WordBookStore.SaveSettings(_settings);
            }
            catch (Exception)
            {
                // 存不下来不影响使用
            }
        }

        #endregion
    }
}
