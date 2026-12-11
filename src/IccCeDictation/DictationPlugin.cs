using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ink_Canvas.Controls;
using Ink_Canvas.Plugins;
using IccCeDictation.Models;
using IccCeDictation.Services;
using IccCeDictation.Views;
using Microsoft.Extensions.DependencyInjection;

namespace IccCeDictation
{
    /// <summary>
    /// 插件入口：往主界面浮动工具栏注册一个「听写」按钮，点击打开听写窗口。
    ///
    /// 说明：SDK 不暴露 MainWindow，往工具栏放按钮的唯一正规途径是
    /// RegisterToolbarItem + ViewFactory；但**听写面板不再住在宿主的弹层里**——
    /// 弹层是 TOPMOST 浮层，住在里面就必然和主界面抢层级（老师说"啥都要挡"）。
    /// 现在按钮点一下直接开自己的顶层窗口，Owner 是宿主主窗口，跟弹层彻底解耦。
    /// </summary>
    [PluginEntrance]
    public sealed class DictationPlugin : PluginBase
    {
        private const string ToolbarItemId = "com.iccce.dictation.panel";

        // 24x24 坐标系里的「声波柱」图标，填充路径
        private const string IconPath =
            "M3.2 10.2 H5.4 V13.8 H3.2 Z " +
            "M7.4 7.2 H9.6 V16.8 H7.4 Z " +
            "M11.6 4.4 H13.8 V19.6 H11.6 Z " +
            "M15.8 8.6 H18 V15.4 H15.8 Z " +
            "M20 6 H22 V18 H20 Z";

        private DictationSettings _settings;
        private SpeechService _speech;
        private DictationPanel _panel;
        private DictationWindow _window;
        private DateTime _lastOpen;
        private bool _disposed;

        public override int Order => 120;

        public override void Initialize(IPluginHost host, IServiceCollection services)
        {
            base.Initialize(host, services);

            try
            {
                var configRoot = ResolveConfigRoot();
                WordBookStore.Initialize(configRoot);
                WordBookStore.EnsureSampleBooks();

                _settings = WordBookStore.LoadSettings();
                _speech = new SpeechService();
                _speech.Attach(_settings);

                Log("听写助手初始化，配置目录：" + configRoot);
            }
            catch (Exception ex)
            {
                // 初始化异常不能让插件整体加载失败，退化成默认配置
                LogError("初始化配置失败，使用默认配置", ex);
                _settings = new DictationSettings();
                _settings.Normalize();
                _speech = _speech ?? new SpeechService();
            }

            host.RegisterToolbarItem(new PluginToolbarItemInfo
            {
                Id = ToolbarItemId,
                DisplayName = "听写",
                Description = "语文 / 英语听写",
                IconGeometry = IconPath,
                ViewFactory = CreateToolbarButton,
                ApplyOrientation = (view, orientation) =>
                {
                    var button = view as ToolbarImageButton;
                    if (button != null)
                        button.ApplyOrientation(orientation == Orientation.Vertical);
                }

                // 注意：这里**故意不给 PopupContentFactory**。
                // 给了它，宿主就会把面板塞进自己的 TOPMOST 弹层里（那正是"啥都要挡"的根源）。
            });

            // 浮动栏的收纳 / 展开（大屏全屏时把浮动栏让到屏幕边缘）
            try
            {
                var windows = host.GetService<IWindowService>();
                if (windows != null) HostShell.Attach(new WindowChromeAdapter(windows));
            }
            catch (Exception ex)
            {
                LogError("宿主窗口服务不可用，大屏全屏时不会自动收纳浮动栏", ex);
            }

            Log("已注册工具栏项 " + ToolbarItemId);
        }

        public override object GetMainView()
        {
            // 面板现在归独立窗口所有。这里再返回它，宿主会把它从窗口里拽走
            // （WPF 元素只能有一个父级），所以主视图就是「无」，按钮的视图由 ViewFactory 提供。
            return null;
        }

        public override object GetSettingsView()
        {
            return null;
        }

        public override void Shutdown()
        {
            if (_disposed) return;
            _disposed = true;

            // 主界面退出时把自己开的窗口一起收掉（面板 = 收起，这里是真关）
            try
            {
                if (_window != null) _window.CloseForShutdown();
            }
            catch (Exception)
            {
                // 退出阶段忽略
            }

            DialogHost.DictationWindow = null;

            // 大屏等其它窗口
            try
            {
                DialogHost.CloseAll();
            }
            catch (Exception)
            {
                // 退出阶段忽略
            }

            try
            {
                _speech?.Dispose();
            }
            catch (Exception)
            {
                // 退出阶段忽略
            }

            _speech = null;
            _panel = null;
            _window = null;
        }

        #region UI 构建

        private FrameworkElement CreateToolbarButton()
        {
            var button = new ToolbarImageButton
            {
                Label = "听写",
                IconGeometryDrawing = new GeometryDrawing
                {
                    Geometry = Geometry.Parse(IconPath),
                    Brush = UiKit.Hex("#2F6FEB")
                }
            };

            button.ToolTip = "语文 / 英语听写（独立窗口，不会被主界面挡住）";
            button.ApplyOrientation(false);

            // 没有 PopupContentFactory，点击行为要自己接。
            // 用隧道阶段的 PreviewMouseUp + handledEventsToo：按钮内部是宿主的自定义控件，
            // 它自己若把 MouseUp 标记成已处理，冒泡事件就收不到了。
            button.AddHandler(
                Mouse.PreviewMouseUpEvent,
                new MouseButtonEventHandler(OnToolbarButtonClicked),
                true);

            return button;
        }

        private void OnToolbarButtonClicked(object sender, MouseButtonEventArgs e)
        {
            if (e == null || e.ChangedButton != MouseButton.Left) return;

            // 触屏的 TouchUp 会被提升成一次鼠标事件，双击也会来两次——去个抖
            var now = DateTime.UtcNow;
            if ((now - _lastOpen).TotalMilliseconds < 300) return;
            _lastOpen = now;

            OpenPanelWindow();
        }

        /// <summary>打开（或叫回）听写窗口。窗口是单例，关掉只是收起，状态全留着。</summary>
        private void OpenPanelWindow()
        {
            try
            {
                if (_window == null)
                {
                    var window = new DictationWindow(GetPanel(), _settings);
                    window.Closed += (s, e) =>
                    {
                        if (ReferenceEquals(_window, window)) _window = null;
                        if (ReferenceEquals(DialogHost.DictationWindow, window)) DialogHost.DictationWindow = null;
                    };

                    _window = window;

                    // 告诉层级守卫「这是听写窗口」：大屏的守卫看到它开着就让位
                    DialogHost.DictationWindow = window;
                }

                _window.ShowPanel();
            }
            catch (Exception ex)
            {
                LogError("打开听写窗口失败", ex);
            }
        }

        private DictationPanel GetPanel()
        {
            if (_panel == null)
            {
                _settings = _settings ?? WordBookStore.LoadSettings();
                _speech = _speech ?? new SpeechService();
                _panel = new DictationPanel(_settings, _speech);
            }

            return _panel;
        }

        #endregion

        /// <summary>把宿主的 <see cref="IWindowService"/> 包成视图层认识的小接口（SDK 类型只留在入口类）。</summary>
        private sealed class WindowChromeAdapter : IHostChrome
        {
            private readonly IWindowService _windows;

            public WindowChromeAdapter(IWindowService windows)
            {
                _windows = windows;
            }

            public bool IsCollapsed => _windows.IsCollapsed;

            public void Collapse() => _windows.Collapse();

            public void Expand() => _windows.Expand();

            public bool IsTopMost => _windows.IsTopMost;

            public void SetTopMost(bool topMost) => _windows.SetTopMost(topMost);
        }

        private string ResolveConfigRoot()
        {
            var folder = PluginConfigFolder;

            if (string.IsNullOrWhiteSpace(folder))
            {
                // 宿主没给配置目录时，按宿主的默认布局回退
                folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PluginConfigs",
                    string.IsNullOrEmpty(Id) ? "com.iccce.dictation" : Id);
            }

            Directory.CreateDirectory(folder);
            return folder;
        }
    }
}
