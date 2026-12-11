using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using IccCeDictation.Services;

namespace IccCeDictation.Views
{
    /// <summary>
    /// 插件自己开的窗口怎么活在宿主主界面之上，且**不做无脑抢 Z 序的动作**。
    ///
    /// 三条硬规矩：
    ///
    ///   1. **Owner 只认宿主主窗口，不认 Popup。** 宿主把听写面板放在一个 Popup 里，
    ///      那个 Popup 是 TOPMOST|TOOLWINDOW|NOACTIVATE 的浮层，面板自己的 HWND 就是它。
    ///      以前把窗口挂在这个 Popup 上，于是：Popup 一关/一藏，被它拥有的窗口跟着消失；
    ///      而它一重新弹出来，又永远压在别人上面——这就是「大屏还是被挡住」。
    ///      现在顺着 owner 链找到真正的顶层宿主窗口（白板主窗口）当 Owner：
    ///      Windows 保证「被拥有的窗口永远在拥有者之上」，主界面再怎么提到最前也压不住它。
    ///
    ///   2. **长窗口（大屏）不用 ShowDialog，直接 Show。** ShowDialog 是线程模态，
    ///      WPF 会把同线程的其它顶层窗口一起禁用，主界面就点不动、也关不掉了。
    ///      大屏一开就是一节课，必须让老师继续用白板、也能随手关掉主界面。
    ///
    ///   3. **只在真被压住时纠正一次。** 以前是两个定时器互相拉锯，屏幕上就是闪。
    ///      现在每 0.7 秒用 WindowFromPoint 看一眼自己中心点还在不在最上面，
    ///      被压住了才提一次（不提也不做任何事），连续纠正 3 次就退到 3 秒一次，
    ///      免得宿主自己反复提层级时打成乒乓。
    ///
    /// 短弹窗（文件选择框、自测）仍然是模态的：这类交互必须挡住后面，
    /// 打开期间临时禁用宿主主窗口，关掉立刻恢复。
    /// </summary>
    internal static class DialogHost
    {
        private static readonly IntPtr HwndTop = IntPtr.Zero;
        private static readonly IntPtr HwndTopmost = new IntPtr(-1);
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;

        private const uint GwOwner = 4;
        private const uint GaRoot = 2;
        private const uint GaRootOwner = 3;

        private static readonly TimeSpan GuardFast = TimeSpan.FromMilliseconds(700);
        private static readonly TimeSpan GuardSlow = TimeSpan.FromMilliseconds(3000);

        /// <summary>当前还开着的插件窗口，宿主退出时统一收掉。</summary>
        private static readonly List<Window> Live = new List<Window>();

        /// <summary>最近一次认准的宿主顶层窗口（控件离开视觉树后还能当 Owner）。</summary>
        private static IntPtr _hostRoot;

        /// <summary>宿主进程号（和插件同进程）：只有本进程的窗口压上来才去抢层级。</summary>
        private static readonly uint HostProcessId = ResolveHostProcessId();

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;

            public POINT(int x, int y)
            {
                X = x;
                Y = y;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern bool EnableWindow(IntPtr hWnd, bool enable);

        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT point);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        private static uint ResolveHostProcessId()
        {
            try
            {
                return (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        #region 对外入口

        /// <summary>
        /// 短弹窗：模态打开。期间宿主主窗口被临时禁用，弹窗只管在上面待着。
        /// </summary>
        public static bool? Show(Window dialog, FrameworkElement anchor)
        {
            if (dialog == null) return null;

            Attach(dialog, anchor, true, false);
            return RunModal(dialog, anchor, true);
        }

        /// <summary>
        /// 长窗口（大屏 / 跟读）：**非模态**打开。
        /// 主界面完全可用、随时能关；窗口挂在宿主主窗口下面，主界面压不住它。
        /// </summary>
        public static void ShowFloating(Window dialog, FrameworkElement anchor, bool topmost)
        {
            if (dialog == null) return;

            if (dialog.IsVisible)
            {
                Reassert(dialog);
                return;
            }

            Attach(dialog, anchor, topmost, true);
            Track(dialog);

            // 关键：Show 而不是 ShowDialog。ShowDialog 会把同线程顶层窗口一起禁用，
            // 主界面就关不掉了（以前的「主界面被锁死」就是这么来的）。
            dialog.Show();

            StartGuard(dialog);
        }

        /// <summary>
        /// 系统文件选择框（不是 WPF Window，没法直接设 Owner）：
        /// 先开一个 1×1 透明窗口当它的 Owner，再把宿主临时禁用。
        /// </summary>
        public static bool PickFile(Microsoft.Win32.OpenFileDialog dialog, FrameworkElement anchor)
        {
            return PickCommon(dialog, anchor);
        }

        /// <summary>保存文件框，和 PickFile 一样挂在代理窗口下（否则会被主界面压住）。</summary>
        public static bool PickSave(Microsoft.Win32.SaveFileDialog dialog, FrameworkElement anchor)
        {
            return PickCommon(dialog, anchor);
        }

        private static bool PickCommon(Microsoft.Win32.CommonDialog dialog, FrameworkElement anchor)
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

        /// <summary>把窗口挂到宿主主窗口上，并按需置顶。</summary>
        public static void Attach(Window dialog, Visual anchor)
        {
            Attach(dialog, anchor, true, false);
        }

        public static void Attach(Window dialog, Visual anchor, bool topmost, bool reassertOnDeactivate)
        {
            if (dialog == null) return;

            var owner = HostRootOf(anchor);
            if (owner != IntPtr.Zero)
            {
                AttachToHandle(dialog, owner);
                KeepAbove(dialog, topmost, reassertOnDeactivate);
                return;
            }

            // 宿主窗口拿不到就让窗口自己居中（自测里直接构造的情况）
            KeepAbove(dialog, topmost, reassertOnDeactivate);
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        /// <summary>把窗口提到最前（用户点「大屏」时用；置顶开关关着就只在普通层里提到最前）。</summary>
        public static void Reassert(Window dialog)
        {
            if (dialog == null) return;

            if (dialog.Topmost)
            {
                PushToTop(dialog);
                return;
            }

            try
            {
                var hwnd = new WindowInteropHelper(dialog).Handle;
                if (hwnd != IntPtr.Zero)
                    SetWindowPos(hwnd, HwndTop, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            }
            catch (Exception)
            {
                // 窗口正在销毁，忽略
            }
        }

        /// <summary>把某个控件所在的顶层窗口（弹层就是 Popup 的 HWND）提到置顶层最前面。</summary>
        public static void RaiseAbove(Visual anchor)
        {
            var hwnd = HandleOf(anchor);
            if (hwnd == IntPtr.Zero) return;

            try
            {
                SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
            }
            catch (Exception)
            {
                // 弹层已经关掉了，忽略
            }
        }

        /// <summary>关掉所有还开着的插件窗口（宿主退出时调用）。</summary>
        public static void CloseAll()
        {
            Window[] snapshot;

            lock (Live)
            {
                snapshot = Live.ToArray();
            }

            foreach (var window in snapshot)
            {
                try
                {
                    if (window.IsVisible) window.Close();
                }
                catch (Exception)
                {
                    // 宿主正在退出，关不掉就算了
                }
            }
        }

        #endregion

        #region 模态 / 宿主禁用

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
            var host = HostRootOf(anchor);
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

        #endregion

        #region 层级

        private static void KeepAbove(Window dialog, bool topmost, bool reassertOnDeactivate)
        {
            if (topmost)
            {
                try { dialog.Topmost = true; }
                catch (Exception) { /* 个别宿主不允许置顶时按普通窗口处理 */ }
            }

            // 上屏/被激活时补一次：都是事件驱动，没有定时器。
            // 注意：听写面板开着的时候不补——那时该是主界面在上面（老师刚把面板叫出来）
            dialog.SourceInitialized += (s, e) => PushUnlessPanelOpen(dialog);
            dialog.Activated += (s, e) => PushUnlessPanelOpen(dialog);

            if (reassertOnDeactivate)
            {
                // 被别的窗口抢了激活之后提回来一次
                dialog.Deactivated += (s, e) => PushUnlessPanelOpen(dialog);
            }
        }

        /// <summary>
        /// 被压住了才提一次。窗口不是置顶的（老师自己关掉了「置顶」）就彻底不管，
        /// 那时它只靠 Owner 关系待在主界面之上，面板盖住它是允许的。
        /// </summary>
        private static void StartGuard(Window dialog)
        {
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = GuardFast };
            var strikes = 0;

            timer.Tick += (s, e) =>
            {
                if (!dialog.IsVisible)
                {
                    timer.Stop();
                    return;
                }

                // 老师正开着听写面板操作：这次是主界面该在上面，让一让，别把它抢回去
                if (HostShell.PanelOpen)
                {
                    strikes = 0;
                    timer.Interval = GuardFast;
                    return;
                }

                if (!dialog.Topmost || !IsCovered(dialog))
                {
                    strikes = 0;
                    timer.Interval = GuardFast;
                    return;
                }

                PushUnlessPanelOpen(dialog);
                strikes++;

                // 宿主也在反复提自己的话，慢下来，别在屏幕上打乒乓
                timer.Interval = strikes >= 3 ? GuardSlow : GuardFast;
            };

            dialog.Closed += (s, e) => timer.Stop();
            timer.Start();
        }

        /// <summary>
        /// 窗口被**本进程自己的**顶层窗口压住了 = 被主界面盖住，该提回来。
        /// 采样中宫 + 四个角内缩 15% 的点：浮动栏 / 弹层常常只压住一角，
        /// 只看中心点会漏掉，老师看到的就是"还是被挡住"。
        /// 别的程序的窗口（PPT 放映、浏览器全屏……）压上来就让它压着——
        /// 那不是「抢窗口」，是老师真的切到别的软件去了。
        /// </summary>
        private static bool IsCovered(Window dialog)
        {
            try
            {
                var hwnd = new WindowInteropHelper(dialog).Handle;
                if (hwnd == IntPtr.Zero) return false;

                // 最小化时窗口矩形是 ±32000，别拿它去判断
                if (dialog.WindowState == WindowState.Minimized) return false;

                RECT rect;
                if (!GetWindowRect(hwnd, out rect)) return false;

                int left = rect.Left, top = rect.Top, right = rect.Right, bottom = rect.Bottom;
                if (right - left <= 0 || bottom - top <= 0) return false;

                int dx = (right - left) * 15 / 100;
                int dy = (bottom - top) * 15 / 100;

                var probes = new[]
                {
                    new POINT((left + right) / 2, (top + bottom) / 2),
                    new POINT(left + dx, top + dy),
                    new POINT(right - dx, top + dy),
                    new POINT(left + dx, bottom - dy),
                    new POINT(right - dx, bottom - dy)
                };

                for (int i = 0; i < probes.Length; i++)
                {
                    var hit = WindowFromPoint(probes[i]);
                    if (hit == IntPtr.Zero) continue;

                    var root = GetAncestor(hit, GaRoot);
                    if (root == hwnd) continue;

                    uint processId;
                    GetWindowThreadProcessId(root, out processId);
                    if (processId == HostProcessId) return true;
                }

                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>自动补层级用：老师正开着听写面板时让位，别的窗口压上来照旧提回。</summary>
        private static void PushUnlessPanelOpen(Window dialog)
        {
            if (HostShell.PanelOpen) return;
            PushToTop(dialog);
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
            var hwnd = HostRootOf(anchor);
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

        private static void Track(Window dialog)
        {
            lock (Live)
            {
                if (!Live.Contains(dialog)) Live.Add(dialog);
            }

            dialog.Closed += (s, e) =>
            {
                lock (Live)
                {
                    Live.Remove(dialog);
                }
            };
        }

        #endregion

        #region 句柄

        /// <summary>
        /// 宿主**顶层主窗口**的 HWND。面板挂在 Popup 里时，面板自己的 HWND 是那个浮层，
        /// 不能拿来当 Owner（浮层一关就带走插件的窗口，浮层一弹又压住插件的窗口）。
        /// 顺着 owner 链一路往上找，找不到再退回 Application.MainWindow。
        /// </summary>
        private static IntPtr HostRootOf(Visual anchor)
        {
            var hwnd = HandleOf(anchor);

            if (hwnd != IntPtr.Zero)
            {
                try
                {
                    var rootOwner = GetAncestor(hwnd, GaRootOwner);
                    if (rootOwner != IntPtr.Zero && rootOwner != hwnd) return Remember(rootOwner);

                    var root = GetAncestor(hwnd, GaRoot);
                    if (root != IntPtr.Zero && root != hwnd) return Remember(root);
                }
                catch (Exception)
                {
                    // 往下退
                }
            }

            try
            {
                var main = Application.Current == null ? null : Application.Current.MainWindow;
                if (main != null && main.IsVisible)
                {
                    var handle = new WindowInteropHelper(main).Handle;
                    if (handle != IntPtr.Zero && handle != hwnd) return Remember(handle);
                }
            }
            catch (Exception)
            {
                // 宿主没设 MainWindow，退回缓存
            }

            // 控件这会儿已经离开视觉树了（比如先把听写弹层关掉再开大屏）：用上次认准的那个
            if (_hostRoot != IntPtr.Zero && IsWindow(_hostRoot)) return _hostRoot;

            return hwnd;
        }

        /// <summary>
        /// 先把宿主顶层窗口认下来。检测不到时靠下面的缓存兜底，
        /// 例如「大屏打开时顺手把听写弹层关掉」——那之后面板就离开视觉树了。
        /// </summary>
        public static void RememberHost(Visual anchor)
        {
            HostRootOf(anchor);
        }

        private static IntPtr Remember(IntPtr hwnd)
        {
            if (hwnd != IntPtr.Zero) _hostRoot = hwnd;
            return hwnd;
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

        #endregion
    }
}
