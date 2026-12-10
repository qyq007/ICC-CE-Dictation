using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace IccCeDictation.Views
{
    /// <summary>
    /// 让插件自己开的窗口（词库源管理、选择词库、大屏、文件选择框…）稳稳地浮在主界面之上。
    ///
    /// 关键点：不要靠「隔一会儿把自己提上来」这种抢 Z 序的办法——那会和宿主的置顶浮层
    /// 来回拉锯，屏幕上就是两个窗口一闪一闪地抢。这里换成三条静态规则：
    ///
    ///   1. 窗口的 Owner 直接设成面板所在的顶层 HWND（WindowInteropHelper 允许传 HWND）；
    ///   2. 窗口只在创建时进一次置顶层（Topmost），之后不再周期性重排；
    ///   3. 短弹窗打开期间把宿主主窗口 EnableWindow 关掉——宿主既点不到也激活不了，
    ///      自然就不会跑到对话框上面去（这就是标准模态窗口的做法）。
    ///
    /// 大屏这类要开一整节课的窗口不走第 3 条（不能让老师整节课都用不了主界面），
    /// 只保留「置顶」开关 + 被别的窗口激活后提回来一次。
    /// </summary>
    internal static class DialogHost
    {
        private static readonly IntPtr HwndTopmost = new IntPtr(-1);
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;

        private const uint GwOwner = 4;

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern bool EnableWindow(IntPtr hWnd, bool enable);

        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        /// <summary>
        /// 短弹窗（源管理、选择词库、文件框）：模态打开。
        /// 期间宿主主窗口被禁用，谁也不会跑到对话框上面去，也就不会出现窗口互相抢。
        /// </summary>
        public static bool? Show(Window dialog, FrameworkElement anchor)
        {
            if (dialog == null) return null;

            Attach(dialog, anchor, true, false);

            var host = HostHandleOf(anchor);
            var restoreHost = host != IntPtr.Zero && IsWindowEnabled(host);
            var restoreAnchor = anchor != null && anchor.IsEnabled;

            try
            {
                if (restoreAnchor) anchor.IsEnabled = false;
                if (restoreHost) EnableWindow(host, false);
                return dialog.ShowDialog();
            }
            finally
            {
                if (restoreHost) EnableWindow(host, true);
                if (restoreAnchor) anchor.IsEnabled = true;
            }
        }

        /// <summary>
        /// 长窗口（大屏）：宿主保持可用，只按 <paramref name="topmost"/> 决定是否置顶。
        /// 置顶时被别的窗口激活会把自己提回来一次（每点一次宿主只动一次，不会来回闪）。
        /// </summary>
        public static bool? ShowFloating(Window dialog, FrameworkElement anchor, bool topmost)
        {
            if (dialog == null) return null;

            Attach(dialog, anchor, topmost, true);

            var restoreAnchor = anchor != null && anchor.IsEnabled;
            try
            {
                if (restoreAnchor) anchor.IsEnabled = false;
                return dialog.ShowDialog();
            }
            finally
            {
                if (restoreAnchor) anchor.IsEnabled = true;
            }
        }

        /// <summary>
        /// 系统文件选择框（OpenFileDialog 不是 WPF 的 Window，没法直接设 Owner）。
        /// 先开一个 1×1 全透明置顶窗口当它的 Owner，文件框就跟着浮在面板上面；
        /// 期间同样禁用宿主主窗口，防止主界面被激活后盖上来。
        /// </summary>
        public static bool PickFile(Microsoft.Win32.OpenFileDialog dialog, FrameworkElement anchor)
        {
            if (dialog == null) return false;

            var host = HostHandleOf(anchor);
            var restoreHost = host != IntPtr.Zero && IsWindowEnabled(host);
            var restoreAnchor = anchor != null && anchor.IsEnabled;

            Window proxy = null;
            try
            {
                if (restoreAnchor) anchor.IsEnabled = false;
                if (restoreHost) EnableWindow(host, false);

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

                if (restoreHost) EnableWindow(host, true);
                if (restoreAnchor) anchor.IsEnabled = true;
            }
        }

        /// <summary>把对话框挂到 <paramref name="anchor"/> 所在的那个顶层窗口上。</summary>
        public static void Attach(Window dialog, Visual anchor)
        {
            Attach(dialog, anchor, true, false);
        }

        public static void Attach(Window dialog, Visual anchor, bool topmost, bool reassertOnDeactivate)
        {
            if (dialog == null) return;

            var hwnd = HandleOf(anchor);
            if (hwnd != IntPtr.Zero)
            {
                AttachToHandle(dialog, hwnd);
                KeepAbove(dialog, topmost, reassertOnDeactivate);
                return;
            }

            // 面板还没上屏（自测里直接构造）时退回宿主主窗口
            try
            {
                var owner = Application.Current == null ? null : Application.Current.MainWindow;
                if (owner != null && !ReferenceEquals(owner, dialog) && owner.IsVisible)
                {
                    dialog.Owner = owner;
                    KeepAbove(dialog, topmost, reassertOnDeactivate);
                    return;
                }
            }
            catch (Exception)
            {
                // 宿主窗口拿不到就让对话框自己居中
            }

            KeepAbove(dialog, topmost, reassertOnDeactivate);
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        /// <summary>窗口开了置顶开关之后，手动把它提回最上层。</summary>
        public static void Reassert(Window dialog)
        {
            if (dialog != null && dialog.Topmost) PushToTop(dialog);
        }

        private static void KeepAbove(Window dialog, bool topmost, bool reassertOnDeactivate)
        {
            if (topmost)
            {
                try { dialog.Topmost = true; }
                catch (Exception) { /* 个别宿主不允许置顶时按普通窗口处理 */ }
            }

            dialog.SourceInitialized += (s, e) => PushToTop(dialog);
            dialog.Activated += (s, e) => PushToTop(dialog);

            // 大屏这类长窗口：被别的窗口激活后提回来一次。
            // 只做一次补偿、不设定时器，所以不会出现两个窗口来回抢的闪烁。
            if (reassertOnDeactivate)
            {
                dialog.Deactivated += (s, e) => PushToTop(dialog);
            }
        }

        private static void PushToTop(Window dialog)
        {
            // 用户主动关掉「置顶」时不要再抢回去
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
            proxy.Show();
            return proxy;
        }

        /// <summary>宿主主窗口的 HWND：先问 WPF 的 MainWindow，再顺着 Popup 的 owner 往上找。</summary>
        private static IntPtr HostHandleOf(Visual anchor)
        {
            try
            {
                var main = Application.Current == null ? null : Application.Current.MainWindow;
                if (main != null && main.IsVisible)
                {
                    var handle = new WindowInteropHelper(main).Handle;
                    if (handle != IntPtr.Zero) return handle;
                }
            }
            catch (Exception)
            {
                // 宿主没设 MainWindow，往下走
            }

            try
            {
                var hwnd = HandleOf(anchor);
                if (hwnd == IntPtr.Zero) return IntPtr.Zero;

                var owner = GetWindow(hwnd, GwOwner);
                return owner == hwnd ? IntPtr.Zero : owner;
            }
            catch (Exception)
            {
                return IntPtr.Zero;
            }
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
