using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace IccCeDictation.Views
{
    /// <summary>
    /// 让插件自己的窗口（词库源管理、选择词库…）浮在听写面板之上。
    ///
    /// 面板是挂在宿主的 Popup（或置顶浮窗）里的，那是另一个顶层 HWND；
    /// 普通 Window 只以 Application.MainWindow 为 Owner 时，会被这个 Popup 压住——
    /// 表现就是"设置源"的窗口一打开就被听写面板挡住、点不到。
    ///
    /// 解决办法是把对话框的 Owner 直接设成面板所在的 HWND（WindowInteropHelper 支持
    /// 传 HWND 而不是 Window），这样窗口管理器保证它永远在面板上面；
    /// 如果宿主那块是置顶窗口（WS_EX_TOPMOST），对话框也一起置顶。
    /// </summary>
    internal static class DialogHost
    {
        private const int GwlExStyle = -20;
        private const int WsExTopmost = 0x00000008;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        /// <summary>
        /// 以模态方式打开对话框：挂好 Owner，并在对话框关掉之前把面板禁用。
        /// WPF 的 ShowDialog 只会禁用 Window，面板挂在 Popup 里禁不到，不禁用的话
        /// 用户在弹窗期间还能点面板上的按钮（比如再开一个源管理窗口）。
        /// </summary>
        public static bool? Show(Window dialog, FrameworkElement anchor)
        {
            if (dialog == null) return null;

            Attach(dialog, anchor);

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

        /// <summary>把对话框挂到 <paramref name="anchor"/> 所在的那个顶层窗口上。</summary>
        public static void Attach(Window dialog, Visual anchor)        {
            if (dialog == null) return;

            var hwnd = HandleOf(anchor);
            if (hwnd != IntPtr.Zero)
            {
                AttachToHandle(dialog, hwnd);

                // 宿主窗口是置顶浮窗时，对话框也得置顶，否则照样被压住
                try
                {
                    if ((GetWindowLong(hwnd, GwlExStyle) & WsExTopmost) != 0) dialog.Topmost = true;
                }
                catch (Exception)
                {
                    // 读不到扩展样式就按普通窗口处理
                }

                return;
            }

            // 面板还没上屏（自测里直接构造）时退回宿主主窗口
            try
            {
                var owner = Application.Current == null ? null : Application.Current.MainWindow;
                if (owner != null && !ReferenceEquals(owner, dialog) && owner.IsVisible)
                {
                    dialog.Owner = owner;
                    return;
                }
            }
            catch (Exception)
            {
                // 宿主窗口拿不到就让对话框自己居中
            }

            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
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
