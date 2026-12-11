using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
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
    /// 插件入口：往主界面浮动工具栏注册一个「听写」按钮，点击弹出听写面板。
    ///
    /// 说明：SDK 不暴露 MainWindow，插件往主界面放组件的唯一正规途径就是
    /// RegisterToolbarItem + PopupContentFactory，因此「主界面上的听写组件」
    /// 实现为工具栏按钮 + 弹层面板；同时 GetMainView() 返回同一个面板。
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
                },
                PopupContentFactory = CreatePopupContent,
#if NET10_0_OR_GREATER
                // 宿主 1.8+ 才有的能力：拿到「开/关弹层」的函数，大屏一打开就能把弹层收掉
                BindPopupController = HostShell.BindPopupController,
                PopupStateChanged = open => HostShell.PanelOpen = open
#endif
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
            return GetPanel();
        }

        public override object GetSettingsView()
        {
            return null;
        }

        public override void Shutdown()
        {
            if (_disposed) return;
            _disposed = true;

            // 主界面退出时把自己开的窗口一起收掉（大屏是独立窗口，不关会拖着进程不走）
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

            button.ToolTip = "语文 / 英语听写";
            button.ApplyOrientation(false);
            return button;
        }

        private FrameworkElement CreatePopupContent()
        {
            return new PopupShellContent
            {
                Title = "听写助手",
                InnerContent = GetPanel()
            };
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
