using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
        private const double MaxZoom = 2.0;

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

        // 准备模式
        private readonly ScrollViewer _prepareScroll = new ScrollViewer();
        private readonly StackPanel _prepareList = new StackPanel();
        private readonly List<Border> _prepareRows = new List<Border>();
        private readonly List<TextBlock> _prepareWords = new List<TextBlock>();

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

            var bar = BuildBar();
            DockPanel.SetDock(bar, Dock.Top);
            root.Children.Add(bar);

            _status = UiKit.Label("", 12, UiKit.Muted);
            _status.Margin = new Thickness(18, 0, 18, 10);
            _status.TextTrimming = TextTrimming.CharacterEllipsis;
            DockPanel.SetDock(_status, Dock.Bottom);
            root.Children.Add(_status);

            var stage = new Grid();
            BuildPrepare();
            BuildFollow();
            stage.Children.Add(_prepareScroll);
            stage.Children.Add(_followHost);
            root.Children.Add(stage);

            Content = root;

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

        #endregion

        #region 准备模式

        private void BuildPrepare()
        {
            _prepareScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _prepareScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _prepareScroll.Padding = new Thickness(24, 10, 24, 24);
            _prepareScroll.Content = _prepareList;
            _prepareScroll.Background = Brushes.White;
        }

        private void BuildPrepareRows()
        {
            _prepareList.Children.Clear();
            _prepareRows.Clear();
            _prepareWords.Clear();

            var order = _engine.PlayOrder;
            if (order.Count == 0)
            {
                _prepareList.Children.Add(UiKit.Label("词库为空", 22, UiKit.Muted));
                return;
            }

            for (int i = 0; i < order.Count; i++)
            {
                var index = i;
                var entry = order[i];

                var row = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 6, 12, 6),
                    Margin = new Thickness(0, 1, 0, 1),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand
                };

                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var number = UiKit.Label((i + 1).ToString(), 15 * Zoom, UiKit.Faint);
                number.TextAlignment = TextAlignment.Right;
                number.Margin = new Thickness(0, 0, 14, 0);
                Grid.SetColumn(number, 0);
                grid.Children.Add(number);

                var word = UiKit.Label(entry.Text, 24 * Zoom, UiKit.TextBrush, FontWeights.Medium);
                Grid.SetColumn(word, 1);
                grid.Children.Add(word);

                var translation = UiKit.Label(entry.GetSubtitle(), 15 * Zoom, UiKit.Muted);
                translation.Margin = new Thickness(16, 0, 0, 0);
                translation.TextTrimming = TextTrimming.CharacterEllipsis;
                Grid.SetColumn(translation, 2);
                grid.Children.Add(translation);

                row.Child = grid;
                row.MouseLeftButtonUp += (s, e) => JumpTo(index);

                _prepareRows.Add(row);
                _prepareWords.Add(word);
                _prepareList.Children.Add(row);
            }
        }

        private void UpdatePrepareHighlight(bool scroll)
        {
            var current = Math.Max(0, _engine.Position - 1);

            for (int i = 0; i < _prepareRows.Count; i++)
            {
                var active = i == current;
                _prepareRows[i].Background = active ? UiKit.Hex("#DCE8FF") : Brushes.Transparent;
                _prepareWords[i].Foreground = active ? UiKit.Accent : UiKit.TextBrush;
                _prepareWords[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium;
            }

            if (scroll && current >= 0 && current < _prepareRows.Count)
            {
                try { _prepareRows[current].BringIntoView(); }
                catch (Exception) { /* 还没布局好就算了 */ }
            }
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
                _railWords[i].FontSize = (active ? 30 : 23) * Zoom;
                _railWords[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                _railWords[i].Foreground = active ? UiKit.Accent : UiKit.Muted;
                _railCells[i].Background = active ? UiKit.Hex("#DCE8FF") : Brushes.Transparent;
            }

            var entry = _engine.Current;
            _bigWord.Text = started && entry != null ? entry.Text : "准备就绪";

            var showSub = started && entry != null && _settings.FollowShowTranslation;
            _bigSub.Text = showSub ? entry.GetSubtitle() : (started ? "" : "点「开始跟读」");
            _bigSub.FontSize = 30 * Zoom;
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

        private void SetMode(string mode, bool announce = true)
        {
            var value = BigScreenModes.Normalize(mode);
            var changed = !string.Equals(_settings.BigScreenMode, value, StringComparison.OrdinalIgnoreCase);
            _settings.BigScreenMode = value;
            if (changed) WordBookStore.SaveSettings(_settings);

            var follow = value == BigScreenModes.Follow;
            _btnPrepare.SetActive(!follow);
            _btnFollow.SetActive(follow);

            _prepareScroll.Visibility = follow ? Visibility.Collapsed : Visibility.Visible;
            _followHost.Visibility = follow ? Visibility.Visible : Visibility.Collapsed;

            // 遍数 / 间隔 / 释义只在跟读模式有用
            _followOptions.Visibility = follow ? Visibility.Visible : Visibility.Collapsed;

            if (!follow) StopFollow();

            UpdatePlayLabel();

            if (follow) RenderFollow();
            else
            {
                if (_prepareRows.Count == 0) BuildPrepareRows();
                UpdatePrepareHighlight(true);
            }

            if (announce)
                SetStatus(follow ? "跟读模式：左边 5 个词滚动，右边大字朗读" : "准备模式：点任意词可跳到那里");
        }

        private void RenderCurrent()
        {
            if (!_ready) return;

            if (BigScreenModes.Normalize(_settings.BigScreenMode) == BigScreenModes.Follow) RenderFollow();
            else
            {
                if (_prepareRows.Count == 0) BuildPrepareRows();
                UpdatePrepareHighlight(true);
            }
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
            if (on) DialogHost.Reassert(this);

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

        /// <summary>缩放：辅助文字按倍数放大；主词始终铺满右侧，靠留白变多/变少体现。</summary>
        private void ApplyZoom()
        {
            var zoom = Zoom;
            if (_zoomText != null) _zoomText.Text = (int)Math.Round(zoom * 100) + "%";

            _bigProgress.FontSize = 15 * zoom;
            _bigSub.FontSize = 30 * zoom;

            if (_prepareRows.Count > 0)
            {
                BuildPrepareRows();
                UpdatePrepareHighlight(false);
            }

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
            }
            else
            {
                _fullscreen = false;
                WindowStyle = _prevStyle;
                ResizeMode = _prevResize;
                WindowState = _prevState == WindowState.Maximized ? WindowState.Normal : _prevState;
                _btnFull.Text = "全屏";
            }
        }

        private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            // Ctrl + 滚轮调缩放，和浏览器一致
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;

            ChangeZoom(e.Delta > 0 ? 0.1 : -0.1);
            e.Handled = true;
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
                case Key.PageDown:
                    Step(1);
                    e.Handled = true;
                    break;

                case Key.Left:
                case Key.PageUp:
                    Step(-1);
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
            if (_btnPlay == null) return;

            if (BigScreenModes.Normalize(_settings.BigScreenMode) != BigScreenModes.Follow)
                _btnPlay.Text = "朗读";
            else
                _btnPlay.Text = _following ? "暂停" : "开始跟读";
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
