using System;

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
    /// 插件与宿主外壳（浮动栏 / 主窗口置顶状态）之间的唯一通道。
    ///
    /// 听写面板现在是独立窗口，不再借宿主的弹层，所以这里只剩下两个能力：
    ///
    ///   * <see cref="CollapseChrome"/> / <see cref="ExpandChrome"/>：<see cref="IWindowService"/> 的
    ///     收纳 / 展开浮动栏，大屏全屏时把浮动栏收到屏幕边缘，不挡词格；
    ///   * <see cref="LowerHostTopMost"/> / <see cref="RestoreHostTopMost"/>：大屏打开时让宿主主窗口
    ///     临时退出置顶层——它是 TOPMOST 的时候，光靠"大屏也置顶"永远是谁后激活谁在上。
    ///     用宿主自己的 API 改状态，不是两边抢 Z 序（那才会闪）。
    ///
    /// 所有调用都吞异常：宿主版本高低不一，能力缺失时退化成"什么都不做"，不能让插件崩。
    /// </summary>
    internal static class HostShell
    {
        private static IHostChrome _windows;
        private static bool _collapsedByUs;
        private static bool _topMostLowered;

        public static void Attach(IHostChrome chrome)
        {
            if (chrome != null) _windows = chrome;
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
