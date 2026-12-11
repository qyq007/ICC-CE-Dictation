using System;
using System.Runtime.InteropServices;

namespace IccCeDictation.Services
{
    /// <summary>
    /// 宿主浮动栏的收纳 / 展开。SDK 类型只出现在入口类里，
    /// 视图与服务层不直接引用 <c>Ink_Canvas.Plugins</c>（测试项目不引用 SDK，会编译不过）。
    /// </summary>
    internal interface IHostChrome
    {
        bool IsCollapsed { get; }

        void Collapse();

        void Expand();

        bool IsTopMost { get; }

        void SetTopMost(bool topMost);
    }

    /// <summary>
    /// 插件与宿主外壳（浮动栏 / 听写弹层）之间的唯一通道。
    ///
    /// 大屏是独立窗口，光靠"自己置顶"永远赢不了宿主的浮层（浮层也是 TOPMOST，
    /// 谁后激活谁在上）。所以这里改用宿主自己给的三个开关：
    ///
    ///   * <see cref="ClosePanel"/>：宿主 1.8+ 通过 <c>BindPopupController</c> 给的「开/关弹层」函数，
    ///     大屏一打开就把听写弹层收掉——主界面不该跟大屏抢地方；
    ///   * <see cref="CollapseChrome"/> / <see cref="ExpandChrome"/>：<see cref="IWindowService"/> 的
    ///     收纳 / 展开浮动栏，大屏全屏时把浮动栏收到屏幕边缘，不挡词格；
    ///   * <see cref="PanelOpen"/>：弹层真正开着时告诉 <c>DialogHost</c> 的置顶守卫"让一让"，
    ///     否则老师刚点开「听写」就会在 0.7 秒后被大屏重新盖住。
    ///
    /// 所有调用都吞异常：宿主版本高低不一，能力缺失时退化成"什么都不做"，不能让插件崩。
    /// </summary>
    internal static class HostShell
    {
        private static IHostChrome _windows;
        private static Action<bool> _popup;
        private static bool _collapsedByUs;
        private static bool _topMostLowered;

        // 弹层窗口句柄：宿主 1.7.x 没有 BindPopupController，靠它兜底把弹层藏起来
        private static IntPtr _popupHwnd;
        private static bool _popupHiddenByUs;

        private const int SwHide = 0;
        private const int SwShow = 5;

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        /// <summary>听写弹层是不是正开着（宿主通知 + 面板 Loaded/Unloaded 双路维护）。</summary>
        public static bool PanelOpen { get; set; }

        public static void Attach(IHostChrome chrome)
        {
            if (chrome != null) _windows = chrome;
        }

        /// <summary>面板 Loaded 时把它所在的弹层窗口句柄记下来（老宿主没有关弹层的 API 时要用）。</summary>
        public static void AttachPopupWindow(IntPtr hwnd)
        {
            if (hwnd != IntPtr.Zero) _popupHwnd = hwnd;
        }

        /// <summary>宿主创建弹层后回调，参数是「开/关弹层」的函数。</summary>
        public static void BindPopupController(Action<bool> controller)
        {
            if (controller != null) _popup = controller;
        }

        /// <summary>关掉听写弹层。返回是否真的关得掉（连兜底都失败才是 false）。</summary>
        public static bool ClosePanel()
        {
            PanelOpen = false;

            var apiOk = false;
            if (_popup != null)
            {
                try
                {
                    _popup(false);
                    apiOk = true;
                }
                catch (Exception)
                {
                    // 往下走兜底
                }
            }

            if (_popupHwnd == IntPtr.Zero) return apiOk;

            // 不管宿主有没有那个 API，都以「弹层窗口是不是真的看不见了」为准。
            // 老宿主（1.7.x）没有 BindPopupController；新宿主也可能只是异步关。
            try
            {
                if (!IsWindowVisible(_popupHwnd))
                {
                    _popupHiddenByUs = false;
                    return true;
                }

                ShowWindow(_popupHwnd, SwHide);
                _popupHiddenByUs = !IsWindowVisible(_popupHwnd);
                return _popupHiddenByUs || apiOk;
            }
            catch (Exception)
            {
                return apiOk;
            }
        }

        /// <summary>重新打开听写弹层（大屏关掉后回到面板；全屏控制条上的「听写」也用它）。</summary>
        public static bool OpenPanel()
        {
            if (_popup != null)
            {
                try
                {
                    _popup(true);
                    PanelOpen = true;
                    return true;
                }
                catch (Exception)
                {
                    // 往下走兜底
                }
            }

            if (_popupHwnd == IntPtr.Zero) return false;

            try
            {
                ShowWindow(_popupHwnd, SwShow);
                SetForegroundWindow(_popupHwnd);
                _popupHiddenByUs = false;
                PanelOpen = true;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>弹层是不是被我们藏起来的（大屏关掉时才需要恢复，用户自己收的不管）。</summary>
        public static bool PanelHiddenByUs
        {
            get { return _popupHiddenByUs; }
        }

        /// <summary>把浮动栏收纳到屏幕边缘（大屏全屏时用）。原本就收着的记下来，别乱展开。</summary>
        public static void CollapseChrome()
        {
            if (_windows == null) return;

            try
            {
                if (_windows.IsCollapsed) return;
                _collapsedByUs = true;
                _windows.Collapse();
            }
            catch (Exception)
            {
                // 宿主不支持就算了
            }
        }

        /// <summary>把我们收起来的浮动栏展开回去；老师自己收的就不动。</summary>
        public static void ExpandChrome()
        {
            if (_windows == null || !_collapsedByUs) return;

            _collapsedByUs = false;

            try
            {
                if (_windows.IsCollapsed) _windows.Expand();
            }
            catch (Exception)
            {
                // 宿主不支持就算了
            }
        }

        /// <summary>
        /// 让宿主主窗口临时退出置顶层：这样它是 TOPMOST 也压不住置顶的大屏，
        /// 用宿主自己的 API 改状态，不是两边抢 Z 序（那才会闪）。
        /// </summary>
        public static void LowerHostTopMost()
        {
            if (_windows == null || _topMostLowered) return;

            try
            {
                if (!_windows.IsTopMost) return;

                _windows.SetTopMost(false);
                _topMostLowered = true;
            }
            catch (Exception)
            {
                _topMostLowered = false;
            }
        }

        /// <summary>大屏关掉（或老师关掉「置顶」）后，把宿主原来的置顶状态还回去。</summary>
        public static void RestoreHostTopMost()
        {
            if (_windows == null || !_topMostLowered) return;

            _topMostLowered = false;

            try
            {
                _windows.SetTopMost(true);
            }
            catch (Exception)
            {
                // 宿主不支持就算了
            }
        }
    }
}
