using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace IccCeDictation.Views
{
    /// <summary>
    /// 让插件自己开的窗口浮在主界面之上，且**不做任何周期性抢 Z 序的动作**。
    ///
    /// 之前的版本有两处定时器（一次是每 0.7s 把自己提到最上，一次是每 0.9s 把宿主降下来），
    /// 两边和宿主的置顶浮层来回拉锯，屏幕上就是两个窗口一闪一闪——这就是「抢窗口」。
    /// 定时器全部删掉，改成静态规则：
    ///
    ///   1. 窗口的 Owner 设成面板所在的顶层 HWND（WindowInteropHelper 可以直接收 HWND）；
    ///   2. 窗口创建时进一次置顶层，之后不再重排；
    ///   3. 短弹窗打开期间把宿主主窗口 EnableWindow(false)：它既点不到也不会被激活，
    ///      自然升不到弹窗上面（标准模态的做法），关掉立刻恢复；
    ///   4. 宿主的置顶状态不碰——它要留着盖住 PPT 放映窗口。
    ///
    /// 词库源管理、选择词库这两个最常用的界面已经改成面板内的 <see cref="PanelSheet"/>，
    /// 连窗口都不是了，宿主怎么置顶都压不到。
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
        /// 短弹窗（自测、以及将来可能需要的独立窗口）：模态打开。
        /// 期间宿主主窗口被禁用，弹窗只管在上面待着；不做任何定时重排。
        /// </summary>
        public static bool? Show(Window dialog, FrameworkElement anchor)
        {
            if (dialog == null) return null;

            Attach(dialog, anchor, true, false);
            return RunModal(dialog, anchor, true);
        }

        /// <summary>
        /// 长窗口（大屏）：宿主保持可用，只按 <paramref name="topmost"/> 决定是否置顶；
        /// 被别的窗口激活后提回来一次（事件驱动，不会来回闪）。
        /// </summary>
        public static bool? ShowFloating(Window dialog, FrameworkElement anchor, bool topmost)
        {
            if (dialog == null) return null;

            Attach(dialog, anchor, topmost, true);

            // WPF 的 ShowDialog 是「线程模态」：会把宿主主窗口也一起禁用。
            // 大屏要开一整节课，白板必须还能用，所以一上屏就把宿主重新启用。
            RoutedEventHandler reenable = (s, e) =>
            {
                var host = HostHandleOf(anchor);
                if (host != IntPtr.Zero)
                {
                    try { EnableWindow(host, true); }
                    catch (Exception) { /* 宿主已退出 */ }
                }
            };

            dialog.Loaded += reenable;

            try
            {
                // 只停用面板本身（避免和大屏同时朗读），主界面保持可用
                return RunModal(dialog, anchor, false);
            }
            finally
            {
                dialog.Loaded -= reenable;
            }
        }

        /// <summary>
        /// 系统文件选择框（不是 WPF Window，没法直接设 Owner）：
        /// 先开一个 1×1 透明窗口当它的 Owner，再把宿主临时禁用。
        /// </summary>
        public static bool PickFile(Microsoft.Win32.OpenFileDialog dialog, FrameworkElement anchor)
        {
            if (dialog == null) return false;

            Window proxy = null;

            try
            {
                var restore = DisableHost(anchor);
                try
                {
                    proxy = CreateProxyOwner(anchor);
                    return proxy == null ? dialog.ShowDialog() == true : dialog.ShowDialog(proxy) == true;
                }
                finally
                {
                    restore();
                }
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

        /// <summary>把窗口挂到 <paramref name="anchor"/> 所在的那个顶层窗口上，并按需置顶。</summary>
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

        /// <summary>窗口开了置顶开关之后，手动把它提回最上层（用户点按钮时用）。</summary>
        public static void Reassert(Window dialog)
        {
            if (dialog != null && dialog.Topmost) PushToTop(dialog);
        }

        private static bool? RunModal(Window dialog, FrameworkElement anchor, bool disableHost)
        {
            var restoreAnchor = anchor != null && anchor.IsEnabled;
            var restoreHost = disableHost ? DisableHost(anchor) : (Action)delegate { };

            try
            {
                if (restoreAnchor) anchor.IsEnabled = false;
                return dialog.ShowDialog();
            }
            finally
            {
                if (restoreAnchor) anchor.IsEnabled = true;
                restoreHost();
            }
        }

        /// <summary>临时禁用宿主主窗口；返回的函数负责恢复（可重复调用）。</summary>
        private static Action DisableHost(FrameworkElement anchor)
        {
            var host = HostHandleOf(anchor);
            if (host == IntPtr.Zero) return delegate { };

            var wasEnabled = IsWindowEnabled(host);
            if (wasEnabled) EnableWindow(host, false);

            return delegate
            {
                try
                {
                    if (wasEnabled && !IsWindowEnabled(host)) EnableWindow(host, true);
                }
                catch (Exception)
                {
                    // 宿主已经退出，忽略
                }
            };
        }

        private static void KeepAbove(Window dialog, bool topmost, bool reassertOnDeactivate)
        {
            if (topmost)
            {
                try { dialog.Topmost = true; }
                catch (Exception) { /* 个别宿主不允许置顶时按普通窗口处理 */ }
            }

            // 上屏/被激活时补一次：都是事件驱动，没有定时器
            dialog.SourceInitialized += (s, e) => PushToTop(dialog);
            dialog.Activated += (s, e) => PushToTop(dialog);

            // 大屏这类长窗口：被别的窗口激活后提回来一次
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
