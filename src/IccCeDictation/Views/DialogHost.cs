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
    /// 四条硬规矩：
    ///
    ///   1. **Owner 只认宿主主窗口。** 听写面板以前住在宿主的 Popup 里，那个 Popup 是
    ///      TOPMOST|TOOLWINDOW|NOACTIVATE 的浮层，面板自己的 HWND 就是它；把窗口挂在浮层上，
    ///      浮层一关/一藏就带走插件的窗口，浮层一弹又永远压在上面。
    ///      现在听写面板已经搬进独立窗口，插件窗口的 Owner 一律是宿主主窗口（同进程，
    ///      `Process.MainWindowHandle` 就是它），Windows 保证「被拥有的窗口在拥有者之上」。
    ///
    ///   2. **长窗口不用 ShowDialog，直接 Show。** ShowDialog 是线程模态，
    ///      WPF 会把同线程的其它顶层窗口一起禁用，主界面就点不动、也关不掉了。
    ///
    ///   3. **只在真被压住时纠正一次。** 每 0.7 秒用 WindowFromPoint 采五个点，
    ///      被压住了才提一次，连续纠正 3 次退到 3 秒一次，免得和宿主的置顶逻辑打成乒乓。
    ///
    ///   4. **听写窗口开着时，其它插件窗口（大屏）让位。** 老师此刻在操作面板，
    ///      大屏的守卫不能 0.7 秒后又把它盖回去；面板自己关掉，守卫自然恢复。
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

        /// <summary>已经接过层级事件的窗口（窗口会反复 Hide / Show，接线只能做一次）。</summary>
        private static readonly HashSet<Window> Wired = new HashSet<Window>();

        /// <summary>已经跑着置顶守卫的窗口（同上，否则每叫一次就多一个定时器）。</summary>
        private static readonly HashSet<Window> Guarded = new HashSet<Window>();

        /// <summary>每个窗口最后一次用的宿主 Owner 句柄（HWND 重建时要再设一遍）。</summary>
        private static readonly Dictionary<Window, IntPtr> Owners = new Dictionary<Window, IntPtr>();

        /// <summary>最近一次认准的宿主顶层窗口（控件离开视觉树后还能当 Owner）。</summary>
        private static IntPtr _hostRoot;

        /// <summary>听写面板的独立窗口；它开着的时候，别的插件窗口（大屏）让位。</summary>
        public static Window DictationWindow { get; set; }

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
        /// 长窗口（大屏 / 听写面板）：**非模态**打开。
        /// 主界面完全可用、随时能关；窗口挂在宿主主窗口下面，宿主怎么置顶都压不住它。
        /// </summary>
        public static void ShowFloating(Window dialog, FrameworkElement anchor, bool topmost)
        {
            if (dialog == null) return;

            if (dialog.IsVisible)
            {
                Reassert(dialog);
                return;
            }

            // 宿主主窗口优先，不再从面板反推（面板现在住在自己的窗口里，反推只会拿到它自己）
            var owner = HostHandle();
            if (owner == IntPtr.Zero) owner = HostRootOf(anchor);

            WireAbove(dialog, owner, topmost, true);

            if (owner == IntPtr.Zero)
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;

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
            WireAbove(dialog, owner, topmost, reassertOnDeactivate);

            if (owner == IntPtr.Zero)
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

        /// <summary>
        /// 把窗口挂到宿主主窗口上，并按需置顶。
        /// 层级事件和守卫都只接一次：听写窗口是 Hide / Show 复用的，
        /// 每叫一次就多订阅一遍、多一个定时器，最后会看到一串无意义的 PushToTop。
        /// </summary>
        private static void WireAbove(Window dialog, IntPtr owner, bool topmost, bool reassertOnDeactivate)
        {
            if (owner != IntPtr.Zero)
            {
                Owners[dialog] = owner;
                SetOwner(dialog, owner);
            }

            if (topmost)
            {
                try { dialog.Topmost = true; }
                catch (Exception) { /* 个别宿主不允许置顶时按普通窗口处理 */ }
            }

            if (!Wired.Add(dialog)) return;

            // 上屏 / 被激活时补一次：都是事件驱动，没有定时器。
            // 注意：听写窗口开着的时候不补——那时该是主界面在上面（老师刚把它叫出来）
            dialog.SourceInitialized += (s, e) =>
            {
                IntPtr saved;
                if (Owners.TryGetValue(dialog, out saved)) SetOwner(dialog, saved);
                PushUnlessPanelOpen(dialog);
            };

            dialog.Activated += (s, e) => PushUnlessPanelOpen(dialog);

            if (reassertOnDeactivate)
            {
                // 被别的窗口抢了激活之后提回来一次
                dialog.Deactivated += (s, e) => PushUnlessPanelOpen(dialog);
            }

            dialog.Closed += (s, e) =>
            {
                Wired.Remove(dialog);
                Owners.Remove(dialog);
                Guarded.Remove(dialog);
            };
        }

        private static void SetOwner(Window dialog, IntPtr hwnd)
        {
            try
            {
                new WindowInteropHelper(dialog).Owner = hwnd;
            }
            catch (Exception)
            {
                // 还没建 HWND 时个别宿主会抛，SourceInitialized 时再补一次
            }
        }

        /// <summary>
        /// 被压住了才提一次。窗口不是置顶的（老师自己关掉了「置顶」）就彻底不管，
        /// 那时它只靠 Owner 关系待在主界面之上，面板盖住它是允许的。
        /// </summary>
        private static void StartGuard(Window dialog)
        {
            // 窗口 Hide 之后又 Show：守卫还活着，别再起一个
            if (!Guarded.Add(dialog)) return;

            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = GuardFast };
            var strikes = 0;

            timer.Tick += (s, e) =>
            {
                if (!dialog.IsVisible)
                {
                    timer.Stop();
                    return;
                }

                // 老师正开着听写窗口操作：这次是主界面该在上面，让一让，别把它抢回去
                if (YieldToPanel(dialog))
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

        /// <summary>自动补层级用：老师正开着听写窗口时让位，别的窗口压上来照旧提回。</summary>
        private static void PushUnlessPanelOpen(Window dialog)
        {
            if (YieldToPanel(dialog)) return;
            PushToTop(dialog);
        }

        /// <summary>
        /// 听写窗口正开着（而且不是自己）→ 让位。老师此刻在面板上操作，
        /// 大屏 / 其它插件窗口不该 0.7 秒后又盖回去。
        /// </summary>
        private static bool YieldToPanel(Window dialog)
        {
            var panel = DictationWindow;
            return panel != null && panel.IsVisible && !ReferenceEquals(panel, dialog);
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
        /// 宿主主窗口的 HWND。插件和宿主跑在同一个进程里，所以进程主窗口就是宿主主窗口；
        /// 进程主窗口还没建出来时（插件初始化早期）退回 Application.MainWindow。
        /// </summary>
        public static IntPtr HostHandle()
        {
            // 先认准认过的那个：Process.MainWindowHandle 在同一进程有多个顶层窗口时
            // 并不保证指向宿主主窗口（自测时就指到过别的窗口），只当第一次的线索用。
            if (_hostRoot != IntPtr.Zero && IsWindow(_hostRoot)) return _hostRoot;

            try
            {
                var main = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
                if (main != IntPtr.Zero && IsWindow(main)) return Remember(main);
            }
            catch (Exception)
            {
                // 往下退
            }

            try
            {
                var app = Application.Current;
                var window = app == null ? null : app.MainWindow;
                if (window != null && window.IsVisible)
                {
                    var handle = new WindowInteropHelper(window).Handle;
                    if (handle != IntPtr.Zero) return Remember(handle);
                }
            }
            catch (Exception)
            {
                // 宿主没设 MainWindow，交给调用方处理
            }

            return IntPtr.Zero;
        }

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

            // 控件这会儿已经离开视觉树了（比如先把听写面板收起来再开大屏）：用上次认准的那个。
            // 控件还在的时候一定要用它自己的顶层窗口——以前这里无条件先返回缓存，
            // 传入的句柄恰好就是宿主主窗口时就会拿到「上一次运行/上一个场景」的旧窗口。
            if (hwnd != IntPtr.Zero) return Remember(hwnd);
            if (_hostRoot != IntPtr.Zero && IsWindow(_hostRoot)) return _hostRoot;

            return IntPtr.Zero;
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
