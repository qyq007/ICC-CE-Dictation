using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace IccCeDictation.Views
{
    /// <summary>
    /// 让插件自己开的窗口（词库源管理、选择词库、大屏、文件选择框…）永远浮在主界面之上。
    ///
    /// 面板是挂在宿主的 Popup（或置顶浮窗）里的，那是另一个顶层 HWND。
    /// 只把对话框的 Owner 设成这个 Popup 还不够稳——宿主主界面本身可能是置顶窗口，
    /// 或者宿主会把自己的浮层重新提到最上，结果就是「对话框一开就被主界面挡住」。
    ///
    /// 所以这里做三件事：
    ///   1. Owner 直接挂到面板所在的顶层 HWND（WindowInteropHelper 允许传 HWND）；
    ///   2. 无条件把对话框放进置顶层（Topmost），非置顶窗口再也压不住它；
    ///   3. 窗口显示期间隔一会儿再摆一次 Z 序（宿主重新置顶自己的浮层时能抢回来）。
    /// </summary>
    internal static class DialogHost
    {
        private static readonly IntPtr HwndTopmost = new IntPtr(-1);
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint flags);

        /// <summary>
        /// 以模态方式打开对话框：挂好 Owner、置顶，并在对话框关掉之前把面板禁用。
        /// WPF 的 ShowDialog 只会禁用 Window，面板挂在 Popup 里禁不到，不禁用的话
        /// 用户在弹窗期间还能点面板上的按钮（比如再开一个源管理窗口）。
        /// </summary>
        public static bool? Show(Window dialog, FrameworkElement anchor)
        {
            return Show(dialog, anchor, true);
        }

        /// <param name="keepAbove">是否强制置顶。大屏按用户自己的「置顶」开关来传。</param>
        public static bool? Show(Window dialog, FrameworkElement anchor, bool keepAbove)
        {
            if (dialog == null) return null;

            Attach(dialog, anchor, keepAbove);

            var restore = anchor != null && anchor.IsEnabled;
            try
            {
                if (restore) anchor.IsEnabled = false;
                return dialog.ShowDialog();
            }
            finally
            {
                if (restore) anchor.IsEnabled = true;
            }
        }

        /// <summary>把对话框挂到 <paramref name="anchor"/> 所在的那个顶层窗口上，并保持置顶。</summary>
        public static void Attach(Window dialog, Visual anchor)
        {
            Attach(dialog, anchor, true);
        }

        public static void Attach(Window dialog, Visual anchor, bool keepAbove)
        {
            if (dialog == null) return;

            var hwnd = HandleOf(anchor);
            if (hwnd != IntPtr.Zero)
            {
                AttachToHandle(dialog, hwnd);
                KeepAbove(dialog, keepAbove);
                return;
            }

            // 面板还没上屏（自测里直接构造）时退回宿主主窗口
            try
            {
                var owner = Application.Current == null ? null : Application.Current.MainWindow;
                if (owner != null && !ReferenceEquals(owner, dialog) && owner.IsVisible)
                {
                    dialog.Owner = owner;
                    KeepAbove(dialog, keepAbove);
                    return;
                }
            }
            catch (Exception)
            {
                // 宿主窗口拿不到就让对话框自己居中
            }

            KeepAbove(dialog, keepAbove);
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        /// <summary>
        /// 系统文件选择框（OpenFileDialog 不是 WPF 的 Window，没法直接设 Owner/Topmost）。
        /// 这里先开一个透明的 1×1 置顶窗口当它的 Owner，文件框就跟着浮在面板上面了。
        /// </summary>
        public static bool PickFile(Microsoft.Win32.OpenFileDialog dialog, FrameworkElement anchor)
        {
            if (dialog == null) return false;

            Window proxy = null;
            try
            {
                proxy = CreateProxyOwner(anchor);
                return proxy == null ? dialog.ShowDialog() == true : dialog.ShowDialog(proxy) == true;
            }
            finally
            {
                if (proxy != null)
                {
                    try { proxy.Close(); }
                    catch (Exception) { /* 关窗失败不影响结果 */ }
                }
            }
        }

        /// <summary>窗口开了置顶开关之后，手动把它提回最上层。</summary>
        public static void Reassert(Window dialog)
        {
            if (dialog != null && dialog.Topmost) PushToTop(dialog);
        }

        private static void KeepAbove(Window dialog, bool keepAbove)
        {
            // 置顶层是唯一不会被「宿主主界面 + 宿主浮层」压住的地方
            if (keepAbove)
            {
                try { dialog.Topmost = true; }
                catch (Exception) { /* 个别宿主不允许置顶时按普通窗口处理 */ }
            }

            dialog.SourceInitialized += (s, e) => PushToTop(dialog);
            dialog.Activated += (s, e) => PushToTop(dialog);
            dialog.IsVisibleChanged += (s, e) => { if (dialog.IsVisible) PushToTop(dialog); };

            // 宿主会把自己的浮层重新提到最上（点工具栏、切页都会），
            // 这里隔一会儿确认一次，保证窗口开着就一直盖在上面。
            // 用户在大屏上主动关掉「置顶」后 PushToTop 会直接跳过，不会抢回来。
            var timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(700)
            };

            timer.Tick += (s, e) =>
            {
                if (!dialog.IsVisible)
                {
                    if (!dialog.IsLoaded) timer.Stop();
                    return;
                }

                PushToTop(dialog);
            };

            dialog.Loaded += (s, e) => timer.Start();
            dialog.Closed += (s, e) => timer.Stop();
        }

        private static void PushToTop(Window dialog)
        {
            // 用户在大屏上主动关掉「置顶」时不要再抢回去
            if (dialog == null || !dialog.Topmost) return;

            try
            {
                var hwnd = new WindowInteropHelper(dialog).Handle;
                if (hwnd == IntPtr.Zero) return;

                SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            }
            catch (Exception)
            {
                // 窗口正在销毁，忽略
            }
        }

        private static void AttachToHandle(Window dialog, IntPtr hwnd)
        {
            var helper = new WindowInteropHelper(dialog);

            try
            {
                helper.Owner = hwnd;
            }
            catch (Exception)
            {
                // 还没建 HWND 时个别宿主会抛，下面 SourceInitialized 再补一次
            }

            // 窗口建出来之后再设一遍：不管前面那次有没有生效，这里都保证 Owner 是对的
            dialog.SourceInitialized += (s, e) =>
            {
                try
                {
                    new WindowInteropHelper(dialog).Owner = hwnd;
                }
                catch (Exception)
                {
                    // 宿主窗口已经销毁就维持原样
                }
            };
        }

        private static Window CreateProxyOwner(FrameworkElement anchor)
        {
            var hwnd = HandleOf(anchor);
            if (hwnd == IntPtr.Zero) return null;

            var proxy = new Window
            {
                Title = "Dictation.DialogOwner",
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Opacity = 0,
                Width = 1,
                Height = 1,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Topmost = true
            };

            AttachToHandle(proxy, hwnd);
            // 和普通对话框一样保持置顶：系统文件框是它的从属窗口，靠它一起浮在上面
            KeepAbove(proxy, true);
            proxy.Show();
            return proxy;
        }

        /// <summary>取控件所在顶层窗口的 HWND（Popup 里就是 Popup 自己的 HWND）。</summary>
        private static IntPtr HandleOf(Visual visual)
        {
            if (visual == null) return IntPtr.Zero;

            try
            {
                var source = PresentationSource.FromVisual(visual) as HwndSource;
                return source == null ? IntPtr.Zero : source.Handle;
            }
            catch (Exception)
            {
                return IntPtr.Zero;
            }
        }
    }
}
