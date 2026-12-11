using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using IccCeDictation.Models;
using IccCeDictation.Services;

namespace IccCeDictation.Views
{
    /// <summary>
    /// 大屏窗口：给教室投影用，两种模式。
    ///
    ///   准备模式 —— 整本书按本轮顺序铺开，当前词高亮；点任意词就跳到那里。
    ///               上课前让学生先看一遍词，或者听写中途指位置。
    ///   跟读模式 —— 左边 5 个词的滚动列（当前词在正中），右边把当前词放到最大并朗读；
    ///               遍数、间隔可调，读完自动往下走。
    ///
    /// 缩放（0.6 ~ 2.0）只影响列表、副标题这些辅助文字，主词永远铺满右侧；
    /// 全屏按钮 / F11 切全屏，Esc 退出全屏（已经不在全屏时 Esc 关窗）。
    ///
    /// 窗口由面板以模态方式打开，和面板共用同一个听写队列（DictationEngine），
    /// 所以大屏里翻到第几个，关掉大屏后面板也在第几个。
    /// </summary>
    public sealed class BigScreenWindow : Window
    {
        private const int RailSize = 5;
        private const double MinZoom = 0.6;
        private const double MaxZoom = 3.0;

        private static readonly int[] RepeatOptions = { 1, 2, 3 };
        private static readonly int[] IntervalOptions = { 2, 3, 4, 5, 6, 8, 10, 15 };

        private readonly DictationEngine _engine;
        private readonly DictationSettings _settings;
        private readonly SpeechService _speech;

        // 顶栏
        private PillButton _btnPrepare;
        private PillButton _btnFollow;
        private PillButton _btnPlay;
        private PillButton _btnFull;
        private PillButton _btnTopmost;
        private ComboBox _cmbRepeat;
        private ComboBox _cmbInterval;
        private CheckBox _chkTranslation;
        private StackPanel _followOptions;
        private TextBlock _zoomText;
        private TextBlock _status;

        // 全屏时的底部浮动控制条（屏幕最下方、原任务栏的位置）
        private UIElement _bar;
        private Border _dock;
        private PillButton _dockPlay;

        // 准备模式：整屏网格分页（字号越大，一页放的格子越少）
        private readonly Grid _prepareHost = new Grid();
        private readonly Border _pageHost = new Border();
        private readonly UniformGrid _pageGrid = new UniformGrid();
        private readonly TextBlock _pageText = new TextBlock();
        private readonly TextBlock _prepareHint = new TextBlock();
        private PillButton _btnPrevPage;
        private PillButton _btnNextPage;
        private readonly List<Border> _cells = new List<Border>();
        private readonly List<TextBlock> _cellWords = new List<TextBlock>();
        private readonly DispatcherTimer _relayout = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };

        private int _preparePage;      // 0 起
        private int _pageSize = 1;     // 每页格子数 = 列 × 行
        private int _pageColumns = 4;
        private int _pageRows = 4;
        private double _pageWordSize = 26;
        private double _pageSubSize = 13;
        private bool _prepareDirty = true;

        // 跟读模式
        private readonly Grid _followHost = new Grid();
        private readonly Border[] _railCells = new Border[RailSize];
        private readonly TextBlock[] _railWords = new TextBlock[RailSize];
        private Grid _bigStage;
        private StackPanel _bigStack;
        private readonly TextBlock _bigWord = new TextBlock();
        private readonly TextBlock _bigSub = new TextBlock();
        private readonly TextBlock _bigProgress = new TextBlock();

        // 运行时
        private CancellationTokenSource _speakCts;
        private bool _following;
        private bool _suppress;
        private bool _fullscreen;
        private WindowStyle _prevStyle;
        private WindowState _prevState;
        private ResizeMode _prevResize;
        private bool _ready;

        public BigScreenWindow(DictationEngine engine, DictationSettings settings, SpeechService speech)
        {
            _engine = engine ?? new DictationEngine();
            _settings = settings ?? new DictationSettings();
            _settings.Normalize();
            _speech = speech ?? new SpeechService();

            Title = "大屏 · 听写";
            Width = 1180;
            Height = 720;
            MinWidth = 760;
            MinHeight = 460;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Brushes.White;
            // 默认置顶：宿主主界面 / 听写面板都可能比普通窗口更靠前，不置顶就会被挡住
            Topmost = _settings.BigScreenTopmost;
            FontFamily = UiKit.UiFont;
            SnapsToDevicePixels = true;

            var root = new DockPanel { LastChildFill = true };

            _bar = BuildBar();
            DockPanel.SetDock(_bar, Dock.Top);
            root.Children.Add(_bar);

            _status = UiKit.Label("", 12, UiKit.Muted);
            _status.Margin = new Thickness(18, 0, 18, 10);
            _status.TextTrimming = TextTrimming.CharacterEllipsis;
            DockPanel.SetDock(_status, Dock.Bottom);
            root.Children.Add(_status);

            var stage = new Grid();
            BuildPrepare();
            BuildFollow();
            stage.Children.Add(_prepareHost);
            stage.Children.Add(_followHost);
            root.Children.Add(stage);

            // 外层 Grid：全屏时控制条浮在词格上方、贴着屏幕底边
            var shell = new Grid();
            shell.Children.Add(root);
            _dock = BuildFullscreenDock();
            shell.Children.Add(_dock);

            Content = shell;

            SyncFollowWidgets();
            ApplyZoom();
            SetMode(_settings.BigScreenMode, false);
            PreviewMouseWheel += OnPreviewMouseWheel;
            PreviewKeyDown += OnPreviewKeyDown;
            Loaded += (s, e) =>
            {
                _ready = true;
                RenderCurrent();
            };
            Closing += (s, e) => StopFollow();
        }

        #region 顶栏

        private UIElement BuildBar()
        {
            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };

            _btnPrepare = new PillButton("准备", () => SetMode(BigScreenModes.Prepare), PillStyle.Toggle, 12.5);
            _btnFollow = new PillButton("跟读", () => SetMode(BigScreenModes.Follow), PillStyle.Toggle, 12.5);
            wrap.Children.Add(_btnPrepare);
            wrap.Children.Add(_btnFollow);

            wrap.Children.Add(new PillButton("上一个", () => Step(-1), PillStyle.Default, 12.5));
            wrap.Children.Add(new PillButton("下一个", () => Step(1), PillStyle.Default, 12.5));

            _btnPlay = new PillButton("开始跟读", ToggleFollow, PillStyle.Primary, 12.5);
            _btnPlay.Margin = new Thickness(6, 0, 10, 0);
            wrap.Children.Add(_btnPlay);

            var followOptions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var repeatLabel = UiKit.Label("每词", 12, UiKit.Muted);
            repeatLabel.Margin = new Thickness(0, 0, 5, 0);
            followOptions.Children.Add(repeatLabel);

            _cmbRepeat = UiKit.Combo(56, OnFollowSettingChanged);
            _cmbRepeat.Margin = new Thickness(0, 0, 10, 0);
            foreach (var value in RepeatOptions) _cmbRepeat.Items.Add(value + " 遍");
            followOptions.Children.Add(_cmbRepeat);

            var intervalLabel = UiKit.Label("间隔", 12, UiKit.Muted);
            intervalLabel.Margin = new Thickness(0, 0, 5, 0);
            followOptions.Children.Add(intervalLabel);

            _cmbInterval = UiKit.Combo(64, OnFollowSettingChanged);
            _cmbInterval.Margin = new Thickness(0, 0, 10, 0);
            foreach (var value in IntervalOptions) _cmbInterval.Items.Add(value + " 秒");
            followOptions.Children.Add(_cmbInterval);

            _chkTranslation = UiKit.Check("释义", _settings.FollowShowTranslation, v => OnFollowSettingChanged());
            _chkTranslation.Margin = new Thickness(0, 0, 10, 0);
            followOptions.Children.Add(_chkTranslation);

            _followOptions = followOptions;
            wrap.Children.Add(followOptions);

            wrap.Children.Add(new PillButton("−", () => ChangeZoom(-0.1), PillStyle.Default, 13));
            _zoomText = UiKit.Label("100%", 12, UiKit.Muted);
            _zoomText.Width = 46;
            _zoomText.TextAlignment = TextAlignment.Center;
            wrap.Children.Add(_zoomText);
            wrap.Children.Add(new PillButton("+", () => ChangeZoom(0.1), PillStyle.Default, 13));

            _btnTopmost = new PillButton("置顶", ToggleTopmost, PillStyle.Toggle, 12.5);
            _btnTopmost.SetActive(_settings.BigScreenTopmost);
            _btnTopmost.Margin = new Thickness(4, 0, 0, 0);
            wrap.Children.Add(_btnTopmost);

            _btnFull = new PillButton("全屏", ToggleFullscreen, PillStyle.Default, 12.5);
            _btnFull.Margin = new Thickness(8, 0, 6, 0);
            wrap.Children.Add(_btnFull);
            wrap.Children.Add(new PillButton("关闭", Close, PillStyle.Default, 12.5));
            return new Border
            {
                Background = UiKit.Hex("#F8FAFD"),
                BorderBrush = UiKit.BorderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(14, 10, 14, 10),
                Child = wrap
            };
        }

        /// <summary>
        /// 全屏时屏幕最下方（原任务栏位置）浮出来的控制条。
        /// 全屏把顶栏藏了，退出全屏和关闭必须留一个常驻入口，否则老师只能靠记快捷键。
        /// </summary>
        private Border BuildFullscreenDock()
        {
            // 教室里离得远，按钮比顶栏大一号
            PillButton Make(string text, Action action, PillStyle style)
            {
                var button = new PillButton(text, action, style, 14);
                button.Padding = new Thickness(20, 9, 20, 9);
                button.Margin = new Thickness(0, 0, 8, 0);
                return button;
            }

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            row.Children.Add(Make("上一个", () => Step(-1), PillStyle.Default));
            row.Children.Add(Make("下一个", () => Step(1), PillStyle.Default));

            _dockPlay = Make("开始跟读", ToggleFollow, PillStyle.Primary);
            _dockPlay.Margin = new Thickness(4, 0, 10, 0);
            row.Children.Add(_dockPlay);

            var exit = Make("退出全屏", ToggleFullscreen, PillStyle.Default);
            exit.Margin = new Thickness(4, 0, 8, 0);
            row.Children.Add(exit);

            row.Children.Add(Make("关闭", Close, PillStyle.Danger));

            var dock = new Border
            {
                Background = UiKit.Hex("#F8FAFD"),
                BorderBrush = UiKit.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(12, 8, 12, 8),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 18),
                Visibility = Visibility.Collapsed,
                Child = row
            };

            dock.Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 18,
                ShadowDepth = 3,
                Direction = 270,
                Opacity = 0.18,
                Color = Colors.Black
            };

            return dock;
        }

        #endregion

        #region 准备模式（整屏网格分页）

        /// <summary>
        /// 准备模式不再是一列长列表：整块屏切成「列 × 行」的格子墙，一页放满一屏，
        /// 词多了就分页。字号（顶栏 −/+/Ctrl+滚轮）变大会让格子变少、页数变多，
        /// 反过来字号变小一页能塞下更多词——始终把屏幕用满。
        /// </summary>
        private void BuildPrepare()
        {
            _prepareHost.Background = Brushes.White;

            var dock = new DockPanel { LastChildFill = true, Margin = new Thickness(16, 10, 16, 8) };

            // 页脚：左边说明，右边翻页
            var footer = new Grid { Margin = new Thickness(4, 8, 4, 0) };
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _prepareHint.FontSize = 12.5;
            _prepareHint.FontFamily = UiKit.UiFont;
            _prepareHint.Foreground = UiKit.Muted;
            _prepareHint.VerticalAlignment = VerticalAlignment.Center;
            _prepareHint.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(_prepareHint, 0);
            footer.Children.Add(_prepareHint);

            var nav = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };

            _btnPrevPage = new PillButton("上一页", () => ChangePage(-1), PillStyle.Default, 12.5);
            _btnNextPage = new PillButton("下一页", () => ChangePage(1), PillStyle.Default, 12.5);

            _pageText.FontSize = 12.5;
            _pageText.FontFamily = UiKit.UiFont;
            _pageText.Foreground = UiKit.TextBrush;
            _pageText.VerticalAlignment = VerticalAlignment.Center;
            _pageText.TextAlignment = TextAlignment.Center;
            _pageText.MinWidth = 76;
            _pageText.Margin = new Thickness(2, 0, 4, 0);

            nav.Children.Add(_btnPrevPage);
            nav.Children.Add(_pageText);
            nav.Children.Add(_btnNextPage);
            Grid.SetColumn(nav, 1);
            footer.Children.Add(nav);

            DockPanel.SetDock(footer, Dock.Bottom);
            dock.Children.Add(footer);

            _pageHost.ClipToBounds = true;
            _pageHost.Child = _pageGrid;
            _pageHost.SizeChanged += OnPageSizeChanged;
            dock.Children.Add(_pageHost);

            _prepareHost.Children.Add(dock);

            // 拖窗口 / 切全屏时连续触发 SizeChanged，防抖一下再重排，免得每帧重造几百个格子
            _relayout.Tick += (s, e) =>
            {
                _relayout.Stop();
                RenderPrepare(true);
            };
        }

        private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!IsPrepareMode) return;

            _prepareDirty = true;
            _relayout.Stop();
            _relayout.Start();
        }

        private bool IsPrepareMode
        {
            get { return BigScreenModes.Normalize(_settings.BigScreenMode) != BigScreenModes.Follow; }
        }

        /// <summary>总页数（每页格子数由当前字号和窗口尺寸决定）。</summary>
        private int PageCount
        {
            get
            {
                var count = _engine.PlayOrder.Count;
                if (count <= 0 || _pageSize <= 0) return 1;
                return Math.Max(1, (int)Math.Ceiling(count / (double)_pageSize));
            }
        }

        /// <summary>重画准备模式；<paramref name="followCurrent"/> 为 true 时自动翻到当前词所在页。</summary>
        private void RenderPrepare(bool followCurrent)
        {
            var order = _engine.PlayOrder;

            if (order.Count == 0)
            {
                _pageGrid.Children.Clear();
                _cells.Clear();
                _cellWords.Clear();
                _pageGrid.Children.Add(UiKit.Label("词库为空", 24, UiKit.Muted));
                _pageText.Text = "";
                _prepareHint.Text = "";
                return;
            }

            if (_prepareDirty || _cells.Count == 0)
            {
                BuildPage(followCurrent);
                return;
            }

            var pages = PageCount;
            var target = followCurrent && _engine.Position > 0
                ? Math.Min(pages - 1, (_engine.Position - 1) / _pageSize)
                : Math.Min(_preparePage, pages - 1);

            if (target != _preparePage)
            {
                _preparePage = target;
                BuildPage(false);
                return;
            }

            UpdatePrepareHighlight();
            UpdatePrepareFooter();
        }

        /// <summary>按当前字号和可用区域算出「列 × 行」，再把这一页的格子填进去。</summary>
        private void BuildPage(bool followCurrent)
        {
            var order = _engine.PlayOrder;
            MeasurePage(order);

            var pages = PageCount;

            if (followCurrent && _engine.Position > 0)
                _preparePage = Math.Min(pages - 1, (_engine.Position - 1) / _pageSize);
            if (_preparePage < 0) _preparePage = 0;
            if (_preparePage > pages - 1) _preparePage = pages - 1;

            _pageGrid.Children.Clear();
            _cells.Clear();
            _cellWords.Clear();

            _pageGrid.Columns = _pageColumns;
            _pageGrid.Rows = _pageRows;

            var start = _preparePage * _pageSize;
            var end = Math.Min(order.Count, start + _pageSize);

            for (int i = start; i < end; i++)
                AddCell(i, order[i]);

            _prepareDirty = false;
            UpdatePrepareHighlight();
            UpdatePrepareFooter();
        }

        /// <summary>算格子的宽高：按全书最长的词来定列宽，字形不会互相挤。</summary>
        private void MeasurePage(IReadOnlyList<WordEntry> order)
        {
            var availW = _pageHost.ActualWidth > 40 ? _pageHost.ActualWidth : 900;
            var availH = _pageHost.ActualHeight > 40 ? _pageHost.ActualHeight : 600;

            var wordSize = Math.Max(12, 26 * Zoom);
            var subSize = Math.Max(9, wordSize * 0.52);

            var typeface = new Typeface(UiKit.UiFont, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            double widest = 0;
            string widestText = "";
            for (int i = 0; i < order.Count; i++)
            {
                var text = order[i].Text ?? "";
                if (text.Length == 0) continue;

                var formatted = new FormattedText(text, CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight, typeface, wordSize, Brushes.Black, dpi);

                if (formatted.Width > widest)
                {
                    widest = formatted.Width;
                    widestText = text;
                }
            }

            if (widest <= 0)
            {
                widest = wordSize * 3;
                widestText = "词";
            }

            var cellWidth = widest + wordSize * 1.1 + 26;   // 左右留白 + 序号
            var cellHeight = wordSize * 1.42 + subSize * 1.5 + 20;

            var cols = (int)Math.Floor(availW / Math.Max(60, cellWidth));
            var rows = (int)Math.Floor(availH / Math.Max(48, cellHeight));

            if (cols < 1) cols = 1;
            if (rows < 1) rows = 1;
            if (cols > 14) cols = 14;
            if (rows > 12) rows = 12;

            // 词少的时候（一页就能放下）摆成接近方形的一整块，别拉成一条
            var count = order.Count;
            if (count < cols * rows)
            {
                var side = (int)Math.Ceiling(Math.Sqrt(count));
                cols = Math.Max(1, Math.Min(cols, side));
                rows = Math.Max(1, Math.Min(rows, (int)Math.Ceiling(count / (double)cols)));
            }

            _pageColumns = cols;
            _pageRows = rows;
            _pageSize = cols * rows;

            // 格子定了之后，再把字号往上顶到刚好塞满格子——
            // 词少的时候一页只有几格，字就该跟着变大，而不是缩在中间一小团。
            var cellW = availW / cols;
            var cellH = availH / rows;
            _pageWordSize = FitPageWordSize(widestText, wordSize, cellW, cellH);
            _pageSubSize = Math.Max(9, _pageWordSize * 0.5);
        }

        /// <summary>在「用户字号」到「用户字号 × 2.2」之间，取能塞进格子的最大字号。</summary>
        private double FitPageWordSize(string widestText, double baseSize, double cellWidth, double cellHeight)
        {
            if (string.IsNullOrEmpty(widestText)) return baseSize;

            var limit = baseSize * 2.2;
            var maxWidth = Math.Max(48, cellWidth - 34);        // 左右留白 + 序号

            // 格子够高就预留一行释义的位置
            var reserve = cellHeight > baseSize * 2.4 ? baseSize * 0.5 * 1.6 + 6 : 0;
            var maxHeight = Math.Max(24, cellHeight - 16 - reserve);

            var typeface = new Typeface(UiKit.UiFont, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            var best = baseSize;
            for (double size = baseSize; size <= limit + 0.01; size += 2)
            {
                var formatted = new FormattedText(widestText, CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight, typeface, size, Brushes.Black, dpi);

                if (formatted.Width > maxWidth || formatted.Height > maxHeight) break;
                best = size;
            }

            return best;
        }

        private void AddCell(int index, WordEntry entry)
        {
            var wordSize = _pageWordSize;
            var subSize = _pageSubSize;

            var cellWidth = _pageHost.ActualWidth / Math.Max(1, _pageColumns);
            var cellHeight = _pageHost.ActualHeight / Math.Max(1, _pageRows);

            // 格子太矮就不放释义了，把词放大更实用
            var showSub = cellHeight > wordSize * 1.5 + subSize * 1.6 + 16
                && !string.IsNullOrWhiteSpace(entry.GetSubtitle());

            var cell = new Border
            {
                Margin = new Thickness(3),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 4, 8, 4),
                Background = Brushes.Transparent,
                BorderBrush = UiKit.BorderBrush,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                SnapsToDevicePixels = true
            };

            var layout = new Grid();

            var number = UiKit.Label((index + 1).ToString(), Math.Max(9, wordSize * 0.4), UiKit.Faint);
            number.HorizontalAlignment = HorizontalAlignment.Left;
            number.VerticalAlignment = VerticalAlignment.Top;
            number.Margin = new Thickness(2, 1, 0, 0);
            layout.Children.Add(number);

            var stack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var maxText = Math.Max(48, cellWidth - 26);

            var word = UiKit.Label(entry.Text, wordSize, UiKit.TextBrush, FontWeights.Medium);
            word.TextAlignment = TextAlignment.Center;
            word.HorizontalAlignment = HorizontalAlignment.Center;
            word.TextTrimming = TextTrimming.CharacterEllipsis;
            word.MaxWidth = maxText;
            stack.Children.Add(word);

            if (showSub)
            {
                var sub = UiKit.Label(entry.GetSubtitle(), subSize, UiKit.Muted);
                sub.TextAlignment = TextAlignment.Center;
                sub.HorizontalAlignment = HorizontalAlignment.Center;
                sub.TextTrimming = TextTrimming.CharacterEllipsis;
                sub.MaxWidth = maxText;
                sub.Margin = new Thickness(0, 2, 0, 0);
                stack.Children.Add(sub);
            }

            layout.Children.Add(stack);
            cell.Child = layout;

            var target = index;
            cell.MouseLeftButtonUp += (s, e) => JumpTo(target);

            _pageGrid.Children.Add(cell);
            _cells.Add(cell);
            _cellWords.Add(word);
        }

        private void UpdatePrepareHighlight()
        {
            var current = _engine.Position - 1;
            var start = _preparePage * _pageSize;

            for (int i = 0; i < _cells.Count; i++)
            {
                var active = start + i == current;

                _cells[i].Background = active ? UiKit.Hex("#DCE8FF") : Brushes.Transparent;
                _cells[i].BorderBrush = active ? UiKit.Accent : UiKit.BorderBrush;
                _cellWords[i].Foreground = active ? UiKit.Accent : UiKit.TextBrush;
                _cellWords[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium;
            }
        }

        private void UpdatePrepareFooter()
        {
            var pages = PageCount;
            _pageText.Text = (_preparePage + 1) + " / " + pages;

            _prepareHint.Text = string.Format("共 {0} 个词 · 每页 {1} 列 × {2} 行 · 字号 {3}% · 点词语可跳转",
                _engine.PlayOrder.Count, _pageColumns, _pageRows, (int)Math.Round(Zoom * 100));

            if (_btnPrevPage != null) _btnPrevPage.SetEnabled(_preparePage > 0);
            if (_btnNextPage != null) _btnNextPage.SetEnabled(_preparePage < pages - 1);
        }

        private void ChangePage(int delta)
        {
            if (!IsPrepareMode) return;

            if (_prepareDirty || _cells.Count == 0)
            {
                RenderPrepare(true);
                return;
            }

            var pages = PageCount;
            var target = _preparePage + delta;

            if (target < 0)
            {
                SetStatus("已经是第一页");
                return;
            }

            if (target >= pages)
            {
                SetStatus("已经是最后一页");
                return;
            }

            _preparePage = target;
            BuildPage(false);
            SetStatus(string.Format("第 {0} 页 / 共 {1} 页", _preparePage + 1, pages));
        }

        #endregion

        #region 跟读模式

        private void BuildFollow()
        {
            _followHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.85, GridUnitType.Star) });
            _followHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.15, GridUnitType.Star) });

            // 左：5 个词的滚动列
            var railGrid = new Grid();
            for (int i = 0; i < RailSize; i++)
                railGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            for (int i = 0; i < RailSize; i++)
            {
                var cell = new Border
                {
                    Background = Brushes.Transparent,
                    Margin = new Thickness(10, 4, 10, 4),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(10, 4, 10, 4)
                };

                var text = UiKit.Label("", 24, UiKit.Muted);
                text.TextAlignment = TextAlignment.Center;
                text.TextWrapping = TextWrapping.Wrap;
                text.HorizontalAlignment = HorizontalAlignment.Center;
                cell.Child = text;

                Grid.SetRow(cell, i);
                railGrid.Children.Add(cell);
                _railCells[i] = cell;
                _railWords[i] = text;
            }

            var rail = new Border
            {
                Background = UiKit.Hex("#F8FAFD"),
                BorderBrush = UiKit.BorderBrush,
                BorderThickness = new Thickness(0, 0, 1, 0),
                Child = railGrid
            };
            Grid.SetColumn(rail, 0);
            _followHost.Children.Add(rail);

            // 右：当前词放到最大 + 释义（整组垂直居中）+ 右下角进度
            var stageGrid = new Grid();
            _bigStage = stageGrid;

            _bigWord.FontSize = 150;
            _bigWord.FontWeight = FontWeights.Bold;
            _bigWord.FontFamily = UiKit.UiFont;
            _bigWord.Foreground = UiKit.TextBrush;
            _bigWord.TextWrapping = TextWrapping.NoWrap;
            _bigWord.TextAlignment = TextAlignment.Center;
            _bigWord.HorizontalAlignment = HorizontalAlignment.Center;

            _bigSub.FontSize = 30;
            _bigSub.FontFamily = UiKit.UiFont;
            _bigSub.Foreground = UiKit.Muted;
            _bigSub.TextAlignment = TextAlignment.Center;
            _bigSub.TextWrapping = TextWrapping.Wrap;
            _bigSub.HorizontalAlignment = HorizontalAlignment.Center;
            _bigSub.Margin = new Thickness(24, 18, 24, 0);

            _bigStack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(24, 12, 24, 36)
            };
            _bigStack.Children.Add(_bigWord);
            _bigStack.Children.Add(_bigSub);
            stageGrid.Children.Add(_bigStack);

            _bigProgress.FontSize = 15;
            _bigProgress.FontFamily = UiKit.UiFont;
            _bigProgress.Foreground = UiKit.Faint;
            _bigProgress.HorizontalAlignment = HorizontalAlignment.Right;
            _bigProgress.VerticalAlignment = VerticalAlignment.Bottom;
            _bigProgress.Margin = new Thickness(0, 0, 20, 12);
            stageGrid.Children.Add(_bigProgress);

            stageGrid.SizeChanged += (s, e) => FitBigWord();

            Grid.SetColumn(stageGrid, 1);
            _followHost.Children.Add(stageGrid);
        }

        /// <summary>
        /// 让主词尽量大：按可用宽高算出能放下的字号（等宽字体不需要 Viewbox，
        /// 这样主词和释义能贴在一起、整组垂直居中，不会一个在中间一个在底下）。
        /// </summary>
        private void FitBigWord()
        {
            if (_bigStage == null) return;

            var text = _bigWord.Text ?? "";
            if (text.Length == 0) return;

            var available = _bigStack.Margin;
            var width = _bigStage.ActualWidth - available.Left - available.Right;
            var height = _bigStage.ActualHeight - available.Top - available.Bottom;

            if (_bigSub.Text.Length > 0)
                height -= _bigSub.FontSize * 1.7 + _bigSub.Margin.Top;

            if (width <= 20 || height <= 20) return;

            var typeface = new Typeface(UiKit.UiFont, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            var size = Math.Min(height, 360);
            for (; size > 14; size -= 4)
            {
                var formatted = new FormattedText(text, CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight, typeface, size, Brushes.Black, dpi);

                if (formatted.Width <= width && formatted.Height <= height) break;
            }

            _bigWord.FontSize = size;
        }

        private void RenderFollow()
        {
            var order = _engine.PlayOrder;

            if (order.Count == 0)
            {
                _bigWord.Text = "词库为空";
                _bigSub.Text = "";
                _bigProgress.Text = "";
                for (int i = 0; i < RailSize; i++)
                {
                    _railWords[i].Text = "";
                    _railCells[i].Background = Brushes.Transparent;
                }
                return;
            }

            var started = _engine.Position > 0;
            var current = _engine.Position - 1;
            var anchor = started ? current : 0;

            // 当前词放在正中（第 3 格），上下各两个
            for (int i = 0; i < RailSize; i++)
            {
                var index = anchor + (i - RailSize / 2);
                var inRange = index >= 0 && index < order.Count;
                var active = started && index == current;

                _railWords[i].Text = inRange ? order[index].Text : "";
                _railWords[i].FontSize = (active ? 30 : 23) * RailZoom;
                _railWords[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                _railWords[i].Foreground = active ? UiKit.Accent : UiKit.Muted;
                _railCells[i].Background = active ? UiKit.Hex("#DCE8FF") : Brushes.Transparent;
            }

            var entry = _engine.Current;
            _bigWord.Text = started && entry != null ? entry.Text : "准备就绪";

            var showSub = started && entry != null && _settings.FollowShowTranslation;
            _bigSub.Text = showSub ? entry.GetSubtitle() : (started ? "" : "点「开始跟读」");
            _bigSub.FontSize = 30 * RailZoom;
            _bigProgress.Text = string.Format("{0} / {1}", _engine.Position, _engine.Count);

            FitBigWord();
        }

        #endregion

        #region 模式与导航

        private double Zoom
        {
            get
            {
                var value = _settings.BigScreenZoom;
                if (double.IsNaN(value) || value < MinZoom) return MinZoom;
                return value > MaxZoom ? MaxZoom : value;
            }
        }

        /// <summary>跟读模式的辅助文字用这个（封顶 2.0，300% 时副标题不会压住主词）。</summary>
        private double RailZoom
        {
            get { return Math.Min(Zoom, 2.0); }
        }

        private void SetMode(string mode, bool announce = true)
        {
            var value = BigScreenModes.Normalize(mode);
            var changed = !string.Equals(_settings.BigScreenMode, value, StringComparison.OrdinalIgnoreCase);
            _settings.BigScreenMode = value;
            if (changed) WordBookStore.SaveSettings(_settings);

            var follow = value == BigScreenModes.Follow;
            _btnPrepare.SetActive(!follow);
            _btnFollow.SetActive(follow);

            _prepareHost.Visibility = follow ? Visibility.Collapsed : Visibility.Visible;
            _followHost.Visibility = follow ? Visibility.Visible : Visibility.Collapsed;

            // 遍数 / 间隔 / 释义只在跟读模式有用
            _followOptions.Visibility = follow ? Visibility.Visible : Visibility.Collapsed;

            if (!follow) StopFollow();

            UpdatePlayLabel();

            if (follow) RenderFollow();
            else
            {
                // 刚从隐藏变可见时实际尺寸才知道，标记成脏让下一次布局重排
                _prepareDirty = true;
                RenderPrepare(true);
            }

            if (announce)
                SetStatus(follow
                    ? "跟读模式：左边 5 个词滚动，右边大字朗读"
                    : "准备模式：整屏分页显示，点词语跳到那里，PageUp/PageDown 翻页");
        }

        private void RenderCurrent()
        {
            if (!_ready) return;

            if (IsPrepareMode) RenderPrepare(true);
            else RenderFollow();
        }

        private void Step(int delta)
        {
            var wasFollowing = _following;
            StopFollow();

            var moved = delta > 0 ? _engine.MoveNext() != null : _engine.MovePrevious() != null;
            if (!moved)
            {
                SetStatus(delta > 0 ? "已经是最后一个词" : "已经是第一个词");
                RenderCurrent();
                return;
            }

            RenderCurrent();
            if (wasFollowing) StartFollow();
        }

        private void JumpTo(int index)
        {
            var wasFollowing = _following;
            StopFollow();

            if (!_engine.MoveTo(index)) return;

            RenderCurrent();
            if (wasFollowing) StartFollow();
        }

        #endregion

        #region 跟读播放

        private void ToggleFollow()
        {
            if (BigScreenModes.Normalize(_settings.BigScreenMode) != BigScreenModes.Follow)
            {
                // 准备模式下这个按钮是「朗读当前词」
                _ = ReadCurrentOnceAsync();
                return;
            }

            if (_following) StopFollow();
            else StartFollow();
        }

        private void StartFollow()
        {
            if (_following) return;
            if (_engine.Count == 0)
            {
                SetStatus("词库为空，先选词库", true);
                return;
            }

            _following = true;
            UpdatePlayLabel();

            var cts = new CancellationTokenSource();
            _speakCts = cts;
            SetStatus("跟读中… 每词 " + _settings.FollowRepeatCount + " 遍，间隔 "
                + _settings.FollowIntervalSeconds + " 秒");

            _ = FollowLoopAsync(cts.Token);
        }

        private void StopFollow()
        {
            var wasFollowing = _following;
            _following = false;

            try
            {
                if (_speakCts != null)
                {
                    _speakCts.Cancel();
                    _speakCts.Dispose();
                    _speakCts = null;
                }
            }
            catch (Exception)
            {
                // 忽略
            }

            try { _speech.Stop(); } catch (Exception) { /* 忽略 */ }

            UpdatePlayLabel();
            if (wasFollowing) SetStatus("已暂停");
        }

        private async Task FollowLoopAsync(CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var entry = _engine.Current;
                    if (entry == null)
                    {
                        if (_engine.MoveNext() == null)
                        {
                            FinishFollow();
                            return;
                        }
                        entry = _engine.Current;
                    }

                    RenderFollow();
                    await SpeakEntryAsync(entry, ct);

                    if (ct.IsCancellationRequested) return;

                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, _settings.FollowIntervalSeconds)), ct);

                    if (ct.IsCancellationRequested) return;

                    if (_engine.MoveNext() == null)
                    {
                        RenderFollow();
                        FinishFollow();
                        return;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // 暂停 / 关窗
            }
            catch (Exception ex)
            {
                _following = false;
                UpdatePlayLabel();
                SetStatus("跟读失败：" + ex.Message, true);
            }
        }

        private void FinishFollow()
        {
            _following = false;
            UpdatePlayLabel();
            SetStatus(string.Format("跟读完成，共 {0} 个词", _engine.Count));
        }

        private async Task ReadCurrentOnceAsync()
        {
            var entry = _engine.Current;
            if (entry == null)
            {
                SetStatus("还没有词可读", true);
                return;
            }

            StopFollow();
            var cts = new CancellationTokenSource();
            _speakCts = cts;

            try
            {
                await SpeakEntryAsync(entry, cts.Token);
                SetStatus("已朗读：" + entry.Text);
            }
            catch (OperationCanceledException)
            {
                // 被打断
            }
            catch (Exception ex)
            {
                SetStatus("朗读失败：" + ex.Message, true);
            }
            finally
            {
                UpdatePlayLabel();
            }
        }

        /// <summary>跟读读的是词本身（原文），遍数用大屏自己的设置。</summary>
        private async Task SpeakEntryAsync(WordEntry entry, CancellationToken ct)
        {
            var segments = entry.GetSpeakSegments(PromptModes.Text);
            if (segments.Count == 0) return;

            var repeat = Math.Max(1, _settings.FollowRepeatCount);

            for (int round = 0; round < repeat; round++)
            {
                if (round > 0) await Task.Delay(900, ct);

                foreach (var text in segments)
                {
                    var voice = TextLineParser.ContainsChinese(text)
                        ? _settings.VoiceChinese
                        : _settings.VoiceEnglish;

                    await _speech.SpeakAsync(text, voice, _settings.Rate, _settings.Volume, ct);
                }
            }
        }

        #endregion

        #region 缩放与全屏

        /// <summary>置顶开关：置顶时不会被主界面压住；讲课时要切到别的软件可以关掉。</summary>
        private void ToggleTopmost()
        {
            var on = !Topmost;
            Topmost = on;
            _settings.BigScreenTopmost = on;
            WordBookStore.SaveSettings(_settings);

            if (_btnTopmost != null) _btnTopmost.SetActive(on);

            if (on)
            {
                DialogHost.Reassert(this);
                // 若开，宿主主窗口也退出置顶层，大屏才真的在上面
                HostShell.LowerHostTopMost();
            }
            else
            {
                HostShell.RestoreHostTopMost();
            }

            SetStatus(on ? "已置顶：不会被主界面挡住" : "已取消置顶：切到别的窗口时大屏可能被盖住");
        }

        private void ChangeZoom(double delta)
        {
            var value = Math.Round(Zoom + delta, 2);
            if (value < MinZoom) value = MinZoom;
            if (value > MaxZoom) value = MaxZoom;
            if (Math.Abs(value - Zoom) < 0.001) return;

            _settings.BigScreenZoom = value;
            WordBookStore.SaveSettings(_settings);
            ApplyZoom();
        }

        /// <summary>缩放：准备模式的格子数、跟读模式的辅助文字都跟着变；主词永远铺满右侧。</summary>
        private void ApplyZoom()
        {
            var zoom = Zoom;
            if (_zoomText != null) _zoomText.Text = (int)Math.Round(zoom * 100) + "%";

            _bigProgress.FontSize = 15 * RailZoom;
            _bigSub.FontSize = 30 * zoom;

            // 字号变了 → 每页能放的格子也变了，整页重排
            _prepareDirty = true;
            if (IsPrepareMode) RenderPrepare(true);

            RenderFollow();
        }

        private void ToggleFullscreen()
        {
            if (!_fullscreen)
            {
                _prevStyle = WindowStyle;
                _prevState = WindowState;
                _prevResize = ResizeMode;

                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                WindowState = WindowState.Normal;   // 先还原再最大化，否则 Maximized 的无边框窗口会留边
                WindowState = WindowState.Maximized;
                _fullscreen = true;
                _btnFull.Text = "退出全屏";

                // 顶栏让位给词格，改成屏幕最下方那根浮动控制条（有「退出全屏」「关闭」）
                if (_bar != null) _bar.Visibility = Visibility.Collapsed;
                if (_status != null) _status.Visibility = Visibility.Collapsed;
                if (_dock != null) _dock.Visibility = Visibility.Visible;
                UpdatePlayLabel();

                // 全屏时整块屏都要给词格：把宿主的浮动栏收到屏幕边缘（点一下还能展开、点「听写」）
                HostShell.CollapseChrome();
            }
            else
            {
                _fullscreen = false;
                WindowStyle = _prevStyle;
                ResizeMode = _prevResize;
                WindowState = _prevState == WindowState.Maximized ? WindowState.Normal : _prevState;
                _btnFull.Text = "全屏";

                if (_bar != null) _bar.Visibility = Visibility.Visible;
                if (_status != null) _status.Visibility = Visibility.Visible;
                if (_dock != null) _dock.Visibility = Visibility.Collapsed;

                HostShell.ExpandChrome();
            }
        }

        private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            // Ctrl + 滚轮调缩放，和浏览器一致
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                ChangeZoom(e.Delta > 0 ? 0.1 : -0.1);
                e.Handled = true;
                return;
            }

            // 准备模式没有滚动条了：滚轮直接翻页
            if (IsPrepareMode)
            {
                ChangePage(e.Delta > 0 ? -1 : 1);
                e.Handled = true;
            }
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    if (_fullscreen) ToggleFullscreen();
                    else Close();
                    e.Handled = true;
                    break;

                case Key.F11:
                    ToggleFullscreen();
                    e.Handled = true;
                    break;

                case Key.Right:
                    Step(1);
                    e.Handled = true;
                    break;

                case Key.Left:
                    Step(-1);
                    e.Handled = true;
                    break;

                case Key.PageDown:
                    // 准备模式下按页翻；跟读模式还是一词一步
                    if (IsPrepareMode) ChangePage(1);
                    else Step(1);
                    e.Handled = true;
                    break;

                case Key.PageUp:
                    if (IsPrepareMode) ChangePage(-1);
                    else Step(-1);
                    e.Handled = true;
                    break;

                case Key.Home:
                    if (IsPrepareMode && _engine.MoveTo(0)) RenderCurrent();
                    e.Handled = true;
                    break;

                case Key.End:
                    if (IsPrepareMode && _engine.MoveTo(_engine.Count - 1)) RenderCurrent();
                    e.Handled = true;
                    break;

                case Key.Space:
                    ToggleFollow();
                    e.Handled = true;
                    break;

                case Key.OemPlus:
                case Key.Add:
                    ChangeZoom(0.1);
                    e.Handled = true;
                    break;

                case Key.OemMinus:
                case Key.Subtract:
                    ChangeZoom(-0.1);
                    e.Handled = true;
                    break;
            }
        }

        #endregion

        #region 设置

        private void OnFollowSettingChanged()
        {
            if (_suppress) return;

            var repeat = _cmbRepeat.SelectedIndex;
            if (repeat >= 0 && repeat < RepeatOptions.Length) _settings.FollowRepeatCount = RepeatOptions[repeat];

            var interval = _cmbInterval.SelectedIndex;
            if (interval >= 0 && interval < IntervalOptions.Length)
                _settings.FollowIntervalSeconds = IntervalOptions[interval];

            _settings.FollowShowTranslation = _chkTranslation.IsChecked == true;
            WordBookStore.SaveSettings(_settings);

            RenderFollow();
        }

        /// <summary>把设置里的遍数 / 间隔 / 释义回填到顶栏控件。</summary>
        private void SyncFollowWidgets()
        {
            _suppress = true;
            try
            {
                var repeat = Array.IndexOf(RepeatOptions, _settings.FollowRepeatCount);
                _cmbRepeat.SelectedIndex = repeat >= 0 ? repeat : 0;

                var interval = Array.IndexOf(IntervalOptions, _settings.FollowIntervalSeconds);
                _cmbInterval.SelectedIndex = interval >= 0 ? interval : 1;

                _chkTranslation.IsChecked = _settings.FollowShowTranslation;
            }
            finally
            {
                _suppress = false;
            }
        }

        /// <summary>「开始跟读 / 暂停」在准备模式下是「朗读」。</summary>
        private void UpdatePlayLabel()
        {
            string text;
            if (BigScreenModes.Normalize(_settings.BigScreenMode) != BigScreenModes.Follow)
                text = "朗读";
            else
                text = _following ? "暂停" : "开始跟读";

            if (_btnPlay != null) _btnPlay.Text = text;
            if (_dockPlay != null) _dockPlay.Text = text;
        }

        private void SetStatus(string text, bool isError = false)
        {
            if (_status == null) return;
            _status.Text = text ?? "";
            _status.Foreground = isError ? UiKit.Danger : UiKit.Muted;
        }

        #endregion
    }
}
