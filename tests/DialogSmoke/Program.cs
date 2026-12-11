using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using IccCeDictation.Services;
using IccCeDictation.Views;

namespace DialogSmoke
{
    /// <summary>
    /// 验证 DialogHost：插件的窗口永远浮在宿主主界面之上，同时**不锁死主界面**。
    ///
    /// 面板在宿主的 Popup 里（那个 Popup 是 TOPMOST|TOOLWINDOW|NOACTIVATE 的浮层），
    /// 所以这里照原样搭一个「宿主窗口 + Popup + 面板」的场景，真的把窗口显示出来，
    /// 再查 Win32 的 Owner 句柄、Z 序，以及关掉宿主主窗口时插件窗口有没有跟着走。
    /// </summary>
    internal static class Program
    {
        private const int GwOwner = 4;
        private const uint GwHwndNext = 2;
        private const int GwlExStyle = -20;
        private const int WsExTopmost = 0x00000008;
        private const uint GaRootOwner = 3;

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetTopWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter,
            int x, int y, int cx, int cy, uint flags);

        /// <summary>把一个窗口直接插到置顶层最前面（比 Activate 更确定，没有异步时序）。</summary>
        private static void RaiseTopmost(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }

        [STAThread]
        private static int Main()
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;

            // OnLastWindowClose 会在第一个窗口关掉时把整个 Application 收掉，后面就建不出 HWND 了
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var failed = 0;

            Section("面板在普通 Popup 里");
            RunScene(false, ref failed);

            Section("面板在置顶浮窗里");
            RunScene(true, ref failed);

            Section("面板还没上屏（自测里直接构造窗口）");
            var orphanDialog = new Window { Width = 200, Height = 120 };
            DialogHost.Attach(orphanDialog, new Border());
            Check("不抛异常，退回屏幕居中", WindowStartupLocation.CenterScreen,
                orphanDialog.WindowStartupLocation, ref failed);

            Section("模态期间禁用面板，关掉后恢复");
            RunModalScene(ref failed);

            Section("大屏（ShowFloating）不禁用宿主");
            RunFloatingScene(ref failed);

            Section("大屏被压住时自己提回来");
            RunGuardScene(ref failed);

            Section("宿主外壳：置顶 / 收纳是借来的，用完要还");
            RunShellScene(ref failed);

            Section("听写窗口：独立窗口，宿主压不住、收起再叫回来");
            RunPanelWindowScene(ref failed);

            Console.WriteLine(failed == 0 ? "\n通过，失败 0 项" : "\n失败 " + failed + " 项");
            return failed;
        }

        /// <summary>ShowDialog 期间面板要禁用、宿主主窗口要降层级，关掉后都恢复。</summary>
        private static void RunModalScene(ref int failed)
        {
            var host = new Window { Width = 420, Height = 320, Left = 160, Top = 160, Topmost = true };
            var panel = new Border { Width = 300, Height = 200, Background = Brushes.White };
            var popup = new Popup
            {
                Child = panel,
                StaysOpen = true,
                PlacementTarget = host,
                Placement = PlacementMode.Center
            };

            host.Show();
            Pump();
            popup.IsOpen = true;
            Pump();

            var dialog = new Window { Width = 240, Height = 160, Title = "模态" };
            var enabledDuringShow = true;
            var hostEnabledDuringShow = true;
            var hostTopmostDuringShow = true;

            // 让 HostHandleOf 能认准宿主主窗口
            Application.Current.MainWindow = host;
            var hostHwnd = new WindowInteropHelper(host).EnsureHandle();

            dialog.Loaded += (s, e) => Dispatcher.CurrentDispatcher.BeginInvoke(
                new Action(() =>
                {
                    enabledDuringShow = panel.IsEnabled;
                    hostEnabledDuringShow = IsWindowEnabled(hostHwnd);
                    hostTopmostDuringShow = (GetWindowLong(hostHwnd, GwlExStyle) & WsExTopmost) != 0;
                    dialog.Close();
                }),
                DispatcherPriority.Background);

            DialogHost.Show(dialog, panel);

            Check("弹窗期间面板被禁用", false, enabledDuringShow, ref failed);
            // 宿主主窗口被禁用：点不到、也不会被激活，自然升不到弹窗上面
            Check("弹窗期间宿主主窗口被禁用", false, hostEnabledDuringShow, ref failed);
            // 不再碰宿主的置顶状态：以前每 0.9 秒降一次，正好和宿主自己的置顶互相拉锯
            Check("弹窗期间宿主置顶状态不变（不抢层级）", true, hostTopmostDuringShow, ref failed);
            Check("关掉后面板恢复可用", true, panel.IsEnabled, ref failed);
            Check("关掉后宿主恢复可用", true, IsWindowEnabled(hostHwnd), ref failed);
            Check("关掉后宿主仍是置顶（PPT 模式正常）", true,
                (GetWindowLong(hostHwnd, GwlExStyle) & WsExTopmost) != 0, ref failed);

            popup.IsOpen = false;
            host.Close();
            Pump();
        }

        /// <summary>大屏这类长窗口：**非模态**打开，主界面全程可用、能关；关掉主界面它跟着走。</summary>
        private static void RunFloatingScene(ref int failed)
        {
            var host = new Window { Width = 420, Height = 320, Left = 160, Top = 160, Topmost = true };
            var panel = new Border { Width = 300, Height = 200, Background = Brushes.White };
            var popup = new Popup
            {
                Child = panel,
                StaysOpen = true,
                PlacementTarget = host,
                Placement = PlacementMode.Center
            };

            host.Show();
            Pump();
            popup.IsOpen = true;
            Pump();

            Application.Current.MainWindow = host;
            DialogHost.RememberHost(host);
            var hostHwnd = new WindowInteropHelper(host).EnsureHandle();
            var popupHwnd = HandleOf(panel);

            var dialog = new Window { Width = 240, Height = 160, Title = "大屏", Topmost = true };

            // 非模态：这里应该立刻返回，而不是等窗口关掉才返回
            DialogHost.ShowFloating(dialog, panel, true);
            Pump();

            var dialogHwnd = new WindowInteropHelper(dialog).Handle;

            Check("大屏非模态打开（调用立刻返回，主界面没被模态锁住）", true, dialog.IsVisible, ref failed);
            Check("大屏的 Win32 Owner 是宿主主窗口（不是 Popup）", hostHwnd,
                GetWindow(dialogHwnd, GwOwner), ref failed);
            Check("大屏期间宿主主窗口仍可用", true, IsWindowEnabled(hostHwnd), ref failed);
            Check("大屏期间面板仍可用（主界面没被停用）", true, panel.IsEnabled, ref failed);
            Check("大屏置顶", true, dialog.Topmost, ref failed);
            Check("Z 序上盖住 Popup", true, IsAbove(dialogHwnd, popupHwnd), ref failed);

            // 核心诉求：主界面自己提到最前（置顶 + 激活）也不能把大屏遮住
            host.Activate();
            Pump();
            Check("主界面提到最前也遮不住大屏", true, IsAbove(dialogHwnd, hostHwnd), ref failed);

            // 关掉主界面：插件窗口必须跟着走，不能把进程拖住
            host.Close();
            Pump();
            Check("关掉主界面后大屏跟着关掉", false, IsWindow(dialogHwnd), ref failed);

            popup.IsOpen = false;
            Pump();
        }

        /// <summary>
        /// 大屏被别的置顶窗口（宿主的浮层就是这种）压住时，守卫要把它提回来；
        /// 只是「被压住才动」，没被压住一次都不该动。
        /// </summary>
        private static void RunGuardScene(ref int failed)
        {
            var host = new Window { Width = 300, Height = 200, Left = 40, Top = 40, Topmost = true };
            host.Show();
            Pump();

            Application.Current.MainWindow = host;

            // 不能占满屏：Popup 和面板要能显示出来
            var panel = new Border { Width = 120, Height = 80, Background = Brushes.White };
            var popup = new Popup
            {
                Child = panel,
                StaysOpen = true,
                PlacementTarget = host,
                Placement = PlacementMode.Bottom
            };
            popup.IsOpen = true;
            Pump();

            var dialog = new Window
            {
                Width = 400,
                Height = 300,
                Left = 200,
                Top = 200,
                Topmost = true,
                Title = "大屏"
            };

            DialogHost.ShowFloating(dialog, panel, true);
            Pump();

            var dialogHwnd = new WindowInteropHelper(dialog).Handle;
            Check("刚显示时在最上面", true, IsAbove(dialogHwnd, HandleOf(panel)), ref failed);

            // 再来一个后显示的置顶大窗口，正好压住大屏中心
            var cover = new Window { Width = 700, Height = 700, Left = 0, Top = 0, Topmost = true, Title = "挡住大屏" };
            cover.Show();
            Pump();

            // 直接进置顶层最前，避开 Activate 的异步时序（Activate 要等消息泵处理才生效）
            var coverHwnd = new WindowInteropHelper(cover).Handle;
            RaiseTopmost(coverHwnd);
            Pump();
            Check("前提：这会儿确实被压住了", false, IsAbove(dialogHwnd, coverHwnd), ref failed);

            // 守卫 0.7 秒看一次，等它动手
            PumpFor(2200);
            Check("守卫把大屏提回最上面", true, IsAbove(dialogHwnd, coverHwnd), ref failed);

            // 老师把听写窗口叫出来了：守卫必须让位，不能把大屏又抢回面板上面
            var panelWindow = new Window { Width = 260, Height = 180, Topmost = true, Title = "听写" };
            panelWindow.Show();
            Pump();
            DialogHost.DictationWindow = panelWindow;

            RaiseTopmost(coverHwnd);
            Pump();
            PumpFor(2200);
            Check("听写窗口开着时大屏不抢层级", false, IsAbove(dialogHwnd, coverHwnd), ref failed);

            // 收起听写窗口，守卫继续干活
            panelWindow.Hide();
            Pump();
            DialogHost.DictationWindow = null;
            PumpFor(2200);
            Check("听写窗口收起后守卫继续提层级", true, IsAbove(dialogHwnd, coverHwnd), ref failed);

            panelWindow.Close();
            cover.Close();
            dialog.Close();
            popup.IsOpen = false;
            host.Close();
            Pump();
        }

        /// <summary>
        /// 听写面板改成独立窗口之后：Owner 是宿主主窗口、置顶时主界面盖不住它；
        /// 「关闭」只是收起（再叫回来还是同一个窗口，进度不丢）。
        /// </summary>
        private static void RunPanelWindowScene(ref int failed)
        {
            var host = new Window { Width = 420, Height = 320, Left = 120, Top = 120, Topmost = true, Title = "宿主" };
            host.Show();
            Pump();

            Application.Current.MainWindow = host;
            var hostHwnd = new WindowInteropHelper(host).EnsureHandle();
            DialogHost.RememberHost(host);

            var panelWindow = new Window
            {
                Width = 320,
                Height = 420,
                Left = 380,
                Top = 120,
                Title = "听写助手"
            };

            DialogHost.ShowFloating(panelWindow, null, true);
            Pump();

            var panelHwnd = new WindowInteropHelper(panelWindow).Handle;

            Check("听写窗口真的显示出来", true, panelWindow.IsVisible, ref failed);
            Check("Owner 是宿主主窗口（不是某个弹层）", hostHwnd, GetWindow(panelHwnd, GwOwner), ref failed);
            Check("默认置顶", true, panelWindow.Topmost, ref failed);

            // 主界面自己提到最前，也压不住听写窗口
            RaiseTopmost(hostHwnd);
            Pump();
            Check("主界面提到最前也盖不住听写窗口", true, IsAbove(panelHwnd, hostHwnd), ref failed);

            // 「关闭」= 收起：窗口对象还在，只是不可见
            panelWindow.Hide();
            Pump();
            Check("收起后不可见", false, panelWindow.IsVisible, ref failed);

            DialogHost.ShowFloating(panelWindow, null, true);
            Pump();
            Check("再叫回来是同一个窗口（进度不丢）", true, panelWindow.IsVisible, ref failed);

            panelWindow.Close();
            host.Close();
            Pump();
        }

        /// <summary>
        /// 宿主外壳的借用逻辑：置顶借了必须还、不要重复改；浮动栏原本就收着的别乱展开。
        /// </summary>
        private static void RunShellScene(ref int failed)
        {
            var chrome = new FakeChrome { IsTopMost = true };
            HostShell.Attach(chrome);

            HostShell.LowerHostTopMost();
            Check("大屏打开时宿主退出置顶层", false, chrome.IsTopMost, ref failed);
            Check("改了一次就够（幂等）", 1, chrome.TopMostWrites, ref failed);

            HostShell.LowerHostTopMost();
            Check("重复调用不再动宿主", 1, chrome.TopMostWrites, ref failed);

            HostShell.RestoreHostTopMost();
            Check("关掉大屏后宿主置顶还原（PPT 模式正常）", true, chrome.IsTopMost, ref failed);

            HostShell.RestoreHostTopMost();
            Check("没借过就不乱还原", 2, chrome.TopMostWrites, ref failed);

            // 原本就收纳着的浮动栏：老师自己收的，不要去展开
            var collapsed = new FakeChrome { IsCollapsed = true, IsTopMost = true };
            HostShell.Attach(collapsed);

            HostShell.CollapseChrome();
            Check("原本已收纳，不重复收纳", 0, collapsed.CollapseCalls, ref failed);

            HostShell.ExpandChrome();
            Check("老师自己收的，不擅自展开", true, collapsed.IsCollapsed, ref failed);

            // 我们自己收起来的：关大屏时展开回去
            var open = new FakeChrome { IsCollapsed = false, IsTopMost = true };
            HostShell.Attach(open);

            HostShell.CollapseChrome();
            Check("全屏时收纳浮动栏", true, open.IsCollapsed, ref failed);

            HostShell.ExpandChrome();
            Check("关掉大屏后展开回去", false, open.IsCollapsed, ref failed);
        }

        private sealed class FakeChrome : IHostChrome
        {
            public bool IsCollapsed { get; set; }

            public bool IsTopMost { get; set; }

            public int CollapseCalls { get; private set; }

            public int TopMostWrites { get; private set; }

            public void Collapse()
            {
                CollapseCalls++;
                IsCollapsed = true;
            }

            public void Expand()
            {
                IsCollapsed = false;
            }

            public void SetTopMost(bool topMost)
            {
                TopMostWrites++;
                IsTopMost = topMost;
            }
        }

        /// <summary>跑一段真实的消息循环（让 DispatcherTimer 有机会跳）。</summary>
        private static void PumpFor(int milliseconds)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };

            timer.Tick += (s, e) =>
            {
                timer.Stop();
                frame.Continue = false;
            };

            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        /// <summary>搭一个宿主窗口 + Popup + 面板，开一个对话框，检查层级。</summary>
        private static void RunScene(bool topmost, ref int failed)
        {
            var host = new Window
            {
                Width = 420,
                Height = 320,
                Title = topmost ? "宿主（置顶）" : "宿主",
                Left = 120,
                Top = 120,
                Topmost = topmost
            };

            var panel = new Border { Width = 300, Height = 200, Background = Brushes.White };
            var popup = new Popup
            {
                Child = panel,
                StaysOpen = true,
                PlacementTarget = host,
                Placement = PlacementMode.Center
            };

            host.Show();
            Pump();
            host.Activate();
            Pump();
            popup.IsOpen = true;
            Pump();

            var popupHwnd = HandleOf(panel);
            if (popupHwnd == IntPtr.Zero)
            {
                Console.WriteLine("  [!!] Popup 没建出 HWND，场景无效");
                failed++;
                host.Close();
                return;
            }

            Console.WriteLine("  popup  hwnd = 0x" + popupHwnd.ToString("X")
                + "，exstyle = 0x" + GetWindowLong(popupHwnd, GwlExStyle).ToString("X")
                + "，rootOwner = 0x" + GetAncestor(popupHwnd, GaRootOwner).ToString("X"));

            // 让 HostRootOf 认准宿主主窗口
            Application.Current.MainWindow = host;
            var hostHwnd = new WindowInteropHelper(host).EnsureHandle();

            var dialog = new Window { Width = 260, Height = 180, Title = "词库源管理" };
            DialogHost.Attach(dialog, panel);

            var dialogHwnd = new WindowInteropHelper(dialog).EnsureHandle();
            dialog.Show();
            Pump();

            // Owner 必须是宿主主窗口：挂在 Popup 上时，Popup 一关就把窗口带走、一弹又压住窗口
            Check("对话框的 Win32 Owner 是宿主主窗口（不是 Popup）", hostHwnd,
                GetWindow(dialogHwnd, GwOwner), ref failed);
            // 宿主主界面 / 浮层随时可能把自己提到最上，所以对话框无条件进置顶层，
            // 不管宿主这块是不是置顶窗口（以前只在宿主置顶时才置顶，结果就是被压住）
            Check("对话框始终置顶", true, dialog.Topmost, ref failed);
            Check("Z 序上盖住 Popup", true, IsAbove(dialogHwnd, popupHwnd), ref failed);

            dialog.Close();
            popup.IsOpen = false;
            host.Close();
            Pump();
        }

        private static void Pump()
        {
            Dispatcher.CurrentDispatcher.Invoke(new Action(() => { }), DispatcherPriority.Background);
        }

        /// <summary>在顶层窗口的 Z 序链里，a 是否排在 b 前面（= 盖在 b 上面）。</summary>
        private static bool IsAbove(IntPtr a, IntPtr b)
        {
            int index = 0, indexA = -1, indexB = -1;
            var hwnd = GetTopWindow(IntPtr.Zero);

            while (hwnd != IntPtr.Zero && index < 4000)
            {
                if (hwnd == a) indexA = index;
                if (hwnd == b) indexB = index;
                hwnd = GetWindow(hwnd, GwHwndNext);
                index++;
            }

            Console.WriteLine("    Z 序：dialog = " + indexA + "，popup = " + indexB);
            return indexA >= 0 && indexB >= 0 && indexA < indexB;
        }

        private static IntPtr HandleOf(Visual visual)
        {
            var source = PresentationSource.FromVisual(visual) as HwndSource;
            return source == null ? IntPtr.Zero : source.Handle;
        }

        private static void Section(string title)
        {
            Console.WriteLine("\n[" + title + "]");
        }

        private static void Check(string label, object expected, object actual, ref int failed)
        {
            var ok = Equals(expected, actual);
            if (!ok) failed++;
            Console.WriteLine((ok ? "  [ok] " : "  [!!] ") + label + " = " + actual
                + (ok ? "" : "（期望 " + expected + "）"));
        }
    }
}
