using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using IccCeDictation.Views;

namespace DialogSmoke
{
    /// <summary>
    /// 验证 DialogHost：插件的窗口（词库源管理 / 选择词库）必须浮在听写面板之上。
    /// 面板在宿主的 Popup 里，所以这里照原样搭一个「宿主窗口 + Popup + 面板」的场景，
    /// 真的把对话框显示出来，然后查 Win32 的 Owner 句柄和顶层窗口的 Z 序。
    /// </summary>
    internal static class Program
    {
        private const int GwOwner = 4;
        private const uint GwHwndNext = 2;
        private const int GwlExStyle = -20;
        private const int WsExTopmost = 0x00000008;

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetTopWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr hWnd);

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

        /// <summary>大屏这类长窗口：只停用面板本身，主界面必须一直可用（老师还要用白板）。</summary>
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
            var hostHwnd = new WindowInteropHelper(host).EnsureHandle();

            var dialog = new Window { Width = 240, Height = 160, Title = "大屏" };
            var hostEnabledDuringShow = false;
            var panelEnabledDuringShow = true;

            dialog.Loaded += (s, e) => Dispatcher.CurrentDispatcher.BeginInvoke(
                new Action(() =>
                {
                    hostEnabledDuringShow = IsWindowEnabled(hostHwnd);
                    panelEnabledDuringShow = panel.IsEnabled;
                    dialog.Close();
                }),
                DispatcherPriority.Background);

            DialogHost.ShowFloating(dialog, panel, true);

            Check("大屏期间宿主主窗口仍可用", true, hostEnabledDuringShow, ref failed);
            Check("大屏期间面板被停用（避免两边同时朗读）", false, panelEnabledDuringShow, ref failed);
            Check("大屏置顶", true, dialog.Topmost, ref failed);

            popup.IsOpen = false;
            host.Close();
            Pump();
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
                + "，exstyle = 0x" + GetWindowLong(popupHwnd, GwlExStyle).ToString("X"));

            var dialog = new Window { Width = 260, Height = 180, Title = "词库源管理" };
            DialogHost.Attach(dialog, panel);

            var dialogHwnd = new WindowInteropHelper(dialog).EnsureHandle();
            dialog.Show();
            Pump();

            Check("对话框的 Win32 Owner 就是 Popup", popupHwnd, GetWindow(dialogHwnd, GwOwner), ref failed);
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
