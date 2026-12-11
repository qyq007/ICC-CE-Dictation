using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using IccCeDictation.Models;
using IccCeDictation.Services;
using Microsoft.Win32;

namespace IccCeDictation.Views
{
    /// <summary>
    /// 听写主面板。宿主通过工具栏按钮的 PopupContentFactory 把它挂到主界面，
    /// 同时 GetMainView() 也返回同一个实例。
    /// </summary>
    public sealed class DictationPanel : UserControl
    {
        private static readonly int[] IntervalOptions = { 2, 3, 4, 5, 6, 8, 10, 15 };
        private static readonly int[] RepeatOptions = { 1, 2, 3 };

        private readonly DictationSettings _settings;
        private readonly SpeechService _speech;
        private readonly DictationEngine _engine = new DictationEngine();
        private readonly List<WordEntry> _items = new List<WordEntry>();

        private readonly WordBookSourceService _sourceService;
        private readonly WordBookSource _localSource = new WordBookSource
        {
            Id = "",
            Name = "本地文件（自己导入）",
            IsOfficial = false,
            Enabled = true
        };

        // 学科
        private PillButton _btnEnglish;
        private PillButton _btnChinese;

        // 词库源 / 词库
        private ComboBox _cmbSource;
        private BookPathButton _bookPath;
        private TextBlock _sourceInfo;
        private readonly List<BookRef> _bookRefs = new List<BookRef>();
        private WordBookSource _currentSource;
        private SourceIndex _currentIndex;
        private WordBook _currentBook;
        private BookRef _currentBookRef;

        // 卡片
        private TextBlock _cardMain;
        private TextBlock _cardSub;
        private TextBlock _cardProgress;

        // 控制
        private StackPanel _controlRow;
        private PillButton _btnPlay;
        private PillButton _btnStop;
        private PillButton _btnRepeat;
        private PillButton _btnPrevious;
        private PillButton _btnNext;

        // 大屏（同一次只听写开一个）
        private BigScreenWindow _bigScreen;

        // 选项
        private CheckBox _chkRandom;
        private CheckBox _chkAuto;
        private CheckBox _chkAutoExport;
        private ComboBox _cmbRepeat;
        private ComboBox _cmbInterval;
        private ComboBox _cmbPrompt;
        private ComboBox _cmbDisplay;
        private ComboBox _cmbVoice;
        private TextBox _txtVoice;
        private Slider _sldRate;
        private TextBlock _rateText;

        private TextBlock _status;

        // 面板内的抽屉（源管理、选词库）
        private PanelSheet _sheet;

        // 运行时状态
        private readonly DispatcherTimer _advanceTimer;
        private CancellationTokenSource _speakCts;
        private CancellationTokenSource _loadCts;
        private int _playId;
        private bool _playing;
        private bool _completed;
        private bool _suppressEvents;
        private bool _loading;
        private bool _initialized;
        private string _lastExportPath;

        public DictationPanel(DictationSettings settings, SpeechService speech)
        {
            _settings = settings ?? new DictationSettings();
            _settings.Normalize();
            _speech = speech ?? new SpeechService();
            _speech.Attach(_settings);
            _sourceService = new WordBookSourceService(WordBookStore.SourcesFolder);

            _advanceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _advanceTimer.Tick += OnAdvanceTick;

            Width = 496;
            Background = Brushes.Transparent;
            FontFamily = UiKit.UiFont;
            SnapsToDevicePixels = true;

            var scroller = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = 620,
                Focusable = false,
                Content = BuildLayout()
            };

            // 面板内容 + 盖在它上面的抽屉（源管理 / 选词库）。
            // 抽屉就在面板自己的窗口里，宿主再怎么置顶也压不到它，不存在抢 Z 序。
            var root = new Grid();
            root.Children.Add(scroller);

            _sheet = new PanelSheet();
            root.Children.Add(_sheet);

            Content = root;

            BuildSourceCombo();
            ApplySettingsToWidgets();
            UpdatePlayButtons();

            // 本地模式不需要联网，构造时就把词库读进来；源模式等 Loaded 后异步载入
            if (!_settings.GetActiveSubject().UsesSource)
                LoadLocalBook(false);
            else
                SetBookPlaceholder("正在载入…");

            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        #region 布局

        private UIElement BuildLayout()
        {
            var root = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Margin = new Thickness(16, 6, 16, 14)
            };

            // ── 学科切换 ────────────────────────────────
            var subjectRow = new StackPanel { Orientation = Orientation.Horizontal };
            var subjectLabel = UiKit.Label("学科", 12, UiKit.Muted, FontWeights.Medium);
            subjectLabel.Margin = new Thickness(0, 0, 10, 0);
            subjectRow.Children.Add(subjectLabel);

            _btnEnglish = new PillButton("英语", () => SwitchSubject("english"), PillStyle.Toggle);
            _btnChinese = new PillButton("语文", () => SwitchSubject("chinese"), PillStyle.Toggle);
            subjectRow.Children.Add(_btnEnglish);
            subjectRow.Children.Add(_btnChinese);

            root.Children.Add(subjectRow);

            // ── 词库源 ──────────────────────────────────
            var sourceRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };

            var sourceLabel = UiKit.Label("源", 12, UiKit.Muted);
            sourceLabel.Margin = new Thickness(0, 0, 8, 0);
            sourceRow.Children.Add(sourceLabel);

            _cmbSource = UiKit.Combo(200, OnSourceChanged);
            _cmbSource.Margin = new Thickness(0, 0, 8, 0);
            sourceRow.Children.Add(_cmbSource);

            sourceRow.Children.Add(new PillButton("刷新", RefreshCurrentSource, PillStyle.Default, 12));
            sourceRow.Children.Add(new PillButton("管理源…", ManageSources, PillStyle.Default, 12));

            root.Children.Add(sourceRow);

            // ── 词库 ────────────────────────────────────
            var bookRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };

            var bookLabel = UiKit.Label("词库", 12, UiKit.Muted);
            bookLabel.Margin = new Thickness(0, 0, 8, 0);
            bookRow.Children.Add(bookLabel);

            _bookPath = new BookPathButton("（未选择）", ChooseBook, 236);
            bookRow.Children.Add(_bookPath);

            bookRow.Children.Add(new PillButton("本地 json…", ChooseLocalJson, PillStyle.Default, 12));

            root.Children.Add(bookRow);

            // ── 词库信息 ────────────────────────────────
            _sourceInfo = UiKit.Label("", 11.5, UiKit.Muted);
            _sourceInfo.TextTrimming = TextTrimming.CharacterEllipsis;
            _sourceInfo.Margin = new Thickness(0, 7, 0, 0);
            root.Children.Add(_sourceInfo);

            // ── 大字卡片 ────────────────────────────────
            var cardGrid = new Grid();

            _cardMain = new TextBlock
            {
                Text = "准备就绪",
                FontSize = 22,
                FontWeight = FontWeights.SemiBold,
                Foreground = UiKit.Muted,
                FontFamily = UiKit.UiFont,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 420
            };

            _cardSub = new TextBlock
            {
                Text = "",
                FontSize = 13,
                Foreground = UiKit.Muted,
                FontFamily = UiKit.UiFont,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 400
            };

            var cardCenter = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            cardCenter.Children.Add(_cardMain);
            cardCenter.Children.Add(_cardSub);

            _cardProgress = new TextBlock
            {
                Text = "0 / 0",
                FontSize = 11.5,
                Foreground = UiKit.Faint,
                FontFamily = UiKit.UiFont,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 12, 14, 0)
            };

            cardGrid.Children.Add(cardCenter);
            cardGrid.Children.Add(_cardProgress);
            root.Children.Add(UiKit.CardBox(cardGrid, 150));

            // ── 控制按钮 ────────────────────────────────
            var controlRow = new StackPanel { Orientation = Orientation.Horizontal };
            _controlRow = controlRow;
            _btnPlay = new PillButton("开始听写", TogglePlay, PillStyle.Primary, 13);
            _btnPlay.Padding = new Thickness(18, 8, 18, 8);
            _btnStop = new PillButton("停止", StopAndReset, PillStyle.Default, 12.5);
            _btnRepeat = new PillButton("重读", () => PlayCurrent(), PillStyle.Default, 12.5);
            _btnPrevious = new PillButton("上一个", MovePrevious, PillStyle.Default, 12.5);
            _btnNext = new PillButton("下一个", MoveNext, PillStyle.Default, 12.5);

            controlRow.Children.Add(_btnPlay);
            controlRow.Children.Add(_btnStop);
            controlRow.Children.Add(_btnRepeat);
            controlRow.Children.Add(_btnPrevious);
            controlRow.Children.Add(_btnNext);
            root.Children.Add(controlRow);

            // ── 开关 ────────────────────────────────────
            var optionRow = new WrapPanel { Margin = new Thickness(0, 11, 0, 0), Orientation = Orientation.Horizontal };

            _chkRandom = UiKit.Check("随机顺序", _settings.RandomOrder, OnRandomChanged);
            _chkAuto = UiKit.Check("自动下一个", _settings.AutoAdvance, OnAutoChanged);
            _chkAutoExport = UiKit.Check("结束后导出 txt", _settings.AutoExport, OnAutoExportChanged);
            _chkRandom.Margin = new Thickness(0, 0, 16, 0);
            _chkAuto.Margin = new Thickness(0, 0, 16, 0);

            optionRow.Children.Add(_chkRandom);
            optionRow.Children.Add(_chkAuto);
            optionRow.Children.Add(_chkAutoExport);
            root.Children.Add(optionRow);

            // ── 遍数 / 间隔 / 报读 ──────────────────────
            var timingRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0), Orientation = Orientation.Horizontal };

            var repeatLabel = UiKit.Label("每词朗读", 12, UiKit.Muted);
            repeatLabel.Margin = new Thickness(0, 0, 6, 0);
            timingRow.Children.Add(repeatLabel);

            _cmbRepeat = UiKit.Combo(62, OnRepeatChanged);
            _cmbRepeat.Margin = new Thickness(0, 0, 14, 0);
            timingRow.Children.Add(_cmbRepeat);

            var intervalLabel = UiKit.Label("间隔", 12, UiKit.Muted);
            intervalLabel.Margin = new Thickness(0, 0, 6, 0);
            timingRow.Children.Add(intervalLabel);

            _cmbInterval = UiKit.Combo(70, OnIntervalChanged);
            _cmbInterval.Margin = new Thickness(0, 0, 14, 0);
            timingRow.Children.Add(_cmbInterval);

            var promptLabel = UiKit.Label("报读", 12, UiKit.Muted);
            promptLabel.Margin = new Thickness(0, 0, 6, 0);
            timingRow.Children.Add(promptLabel);

            _cmbPrompt = UiKit.Combo(104, OnPromptChanged);
            timingRow.Children.Add(_cmbPrompt);

            root.Children.Add(timingRow);

            // ── 显示格式 / 语速 ─────────────────────────
            var displayRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0), Orientation = Orientation.Horizontal };

            var displayLabel = UiKit.Label("显示", 12, UiKit.Muted);
            displayLabel.Margin = new Thickness(0, 0, 6, 0);
            displayRow.Children.Add(displayLabel);

            _cmbDisplay = UiKit.Combo(104, OnDisplayChanged);
            _cmbDisplay.Margin = new Thickness(0, 0, 14, 0);
            displayRow.Children.Add(_cmbDisplay);

            var rateLabel = UiKit.Label("语速", 12, UiKit.Muted);
            rateLabel.Margin = new Thickness(0, 0, 6, 0);
            displayRow.Children.Add(rateLabel);

            _sldRate = new Slider
            {
                Minimum = -10,
                Maximum = 10,
                Width = 96,
                IsSnapToTickEnabled = true,
                TickFrequency = 1,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            _sldRate.ValueChanged += OnRateChanged;
            displayRow.Children.Add(_sldRate);

            _rateText = UiKit.Label("0", 12, UiKit.Muted);
            _rateText.Width = 26;
            displayRow.Children.Add(_rateText);

            root.Children.Add(displayRow);

            // ── 语音 ────────────────────────────────────
            var voiceRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0), Orientation = Orientation.Horizontal };

            var voiceLabel = UiKit.Label("语音", 12, UiKit.Muted);
            voiceLabel.Margin = new Thickness(0, 0, 6, 0);
            voiceRow.Children.Add(voiceLabel);

            _cmbVoice = UiKit.Combo(248, OnVoiceChanged);
            voiceRow.Children.Add(_cmbVoice);

            // 外部 TTS 时语音名由用户自己填（各家的名字互不相同，没法做成下拉）
            _txtVoice = UiKit.Input(12.5);
            _txtVoice.Width = 248;
            _txtVoice.Visibility = Visibility.Collapsed;
            _txtVoice.TextChanged += OnVoiceTextChanged;
            _txtVoice.LostFocus += (s, e) => WordBookStore.SaveSettings(_settings);
            voiceRow.Children.Add(_txtVoice);

            voiceRow.Children.Add(new PillButton("试听", TryListen, PillStyle.Default, 12));
            voiceRow.Children.Add(new PillButton("TTS 引擎…", OpenTtsSheet, PillStyle.Default, 12));

            root.Children.Add(voiceRow);

            // ── 导入 / 大屏 / 导出 ───────────────────────
            var importRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            importRow.Children.Add(new PillButton("从 docx / txt 导入…", ImportDocuments, PillStyle.Default, 12));
            importRow.Children.Add(new PillButton("打开词库文件夹", OpenWordsFolder, PillStyle.Default, 12));
            root.Children.Add(importRow);

            var screenRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            screenRow.Children.Add(new PillButton("大屏 / 跟读…", OpenBigScreen, PillStyle.Default, 12));
            screenRow.Children.Add(new PillButton("导出本次 txt", ExportTxt, PillStyle.Default, 12));
            screenRow.Children.Add(new PillButton("打开导出文件夹", OpenExportsFolder, PillStyle.Default, 12));
            root.Children.Add(screenRow);

            // ── 状态栏 ──────────────────────────────────
            _status = UiKit.Label("", 11.5, UiKit.Muted);
            _status.Margin = new Thickness(0, 10, 0, 0);
            _status.TextWrapping = TextWrapping.Wrap;
            root.Children.Add(_status);

            return root;
        }

        #endregion

        #region 初始化与设置

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            // 面板被弹层装出来：大屏正开着的话，主界面这次是老师主动叫出来的，
            // 就该压在大屏上面（同时让大屏的置顶守卫别把它抢回去）
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!IsInPopup()) return;

                // 记下弹层窗口：宿主 1.7.x 没有「关弹层」的 API，大屏打开时靠它兜底收起
                try
                {
                    var source = PresentationSource.FromVisual(this) as HwndSource;
                    if (source != null) HostShell.AttachPopupWindow(source.Handle);
                }
                catch (Exception)
                {
                    // 拿不到句柄就算了
                }

                HostShell.PanelOpen = true;
                if (_bigScreen != null && _bigScreen.IsVisible) DialogHost.RaiseAbove(this);
            }), DispatcherPriority.Background);

            if (_initialized) return;
            _initialized = true;
            _ = InitializeAsync();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            HostShell.PanelOpen = false;

            StopPlayback();

            // 宿主把面板收起时，抽屉也别留着，下次打开是干净的面板
            if (_sheet != null) _sheet.Close();
        }

        /// <summary>面板这次是被弹层装出来的（而不是被塞进某个常驻容器）。</summary>
        private bool IsInPopup()
        {
            try
            {
                var source = PresentationSource.FromVisual(this) as HwndSource;
                var root = source == null ? null : source.RootVisual;
                return root != null && root.GetType().Name == "PopupRoot";
            }
            catch (Exception)
            {
                return false;
            }
        }

        private async Task InitializeAsync()
        {
            Status("正在加载语音…");
            try
            {
                await Task.Run(() => _speech.EnsureInitialized());
            }
            catch (Exception)
            {
                // 下面统一按 IsReady 判断
            }

            RefreshVoices();

            if (!_speech.IsReady)
                Status("本地语音不可用：" + (_speech.LastError ?? "未知原因"), true);

            await OpenActiveBookAsync(false, false);
        }

        private void ApplySettingsToWidgets()
        {
            _suppressEvents = true;
            try
            {
                _chkRandom.IsChecked = _settings.RandomOrder;
                _chkAuto.IsChecked = _settings.AutoAdvance;

                _cmbRepeat.Items.Clear();
                foreach (var value in RepeatOptions) _cmbRepeat.Items.Add(value + " 遍");
                _cmbRepeat.SelectedIndex = NearestIndex(RepeatOptions, _settings.RepeatCount);

                _cmbInterval.Items.Clear();
                foreach (var value in IntervalOptions) _cmbInterval.Items.Add(value + " 秒");
                _cmbInterval.SelectedIndex = NearestIndex(IntervalOptions, _settings.IntervalSeconds);

                _cmbPrompt.Items.Clear();
                foreach (var label in PromptModes.Labels) _cmbPrompt.Items.Add(label);
                _cmbPrompt.SelectedIndex = PromptModes.IndexOf(_settings.PromptMode);

                _cmbDisplay.Items.Clear();
                foreach (var label in DisplayModes.Labels) _cmbDisplay.Items.Add(label);
                _cmbDisplay.SelectedIndex = DisplayModes.IndexOf(_settings.DisplayMode);

                _sldRate.Value = _settings.Rate;
                _rateText.Text = _settings.Rate.ToString();

                _btnEnglish.SetActive(_settings.ActiveSubject == "english");
                _btnChinese.SetActive(_settings.ActiveSubject == "chinese");
            }
            finally
            {
                _suppressEvents = false;
            }
        }

        private static int NearestIndex(int[] values, int target)
        {
            int best = 0;
            int distance = int.MaxValue;
            for (int i = 0; i < values.Length; i++)
            {
                int d = Math.Abs(values[i] - target);
                if (d < distance)
                {
                    distance = d;
                    best = i;
                }
            }
            return best;
        }

        private void SetVoicePlaceholder(string text)
        {
            _suppressEvents = true;
            try
            {
                _cmbVoice.Items.Clear();
                _cmbVoice.Items.Add(text);
                _cmbVoice.SelectedIndex = 0;
            }
            finally
            {
                _suppressEvents = false;
            }
        }

        private void RefreshVoices()
        {
            var subject = _settings.GetActiveSubject();
            bool wantChinese = (subject.Language ?? "").StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            string want = wantChinese ? "zh" : "en";
            string saved = wantChinese ? _settings.VoiceChinese : _settings.VoiceEnglish;

            // 外部引擎：语音名是各家自己的（zh-CN-XiaoxiaoNeural / 模型文件名…），给个输入框
            if (_speech.IsExternal)
            {
                _suppressEvents = true;
                try
                {
                    _cmbVoice.Visibility = Visibility.Collapsed;
                    _txtVoice.Visibility = Visibility.Visible;
                    _txtVoice.Text = saved ?? "";
                    _txtVoice.ToolTip = "外部 TTS 的语音名，原样传给参数模板里的 {voice}。"
                        + "留空则用默认（中文 zh-CN-XiaoxiaoNeural / 英文 en-US-AriaNeural）。";
                }
                finally
                {
                    _suppressEvents = false;
                }

                return;
            }

            _cmbVoice.Visibility = Visibility.Visible;
            _txtVoice.Visibility = Visibility.Collapsed;

            var voices = _speech.GetVoices();

            _suppressEvents = true;
            try
            {
                _cmbVoice.Items.Clear();
                int select = -1;

                foreach (var voice in voices)
                {
                    if (voice.Language.Length > 0 && voice.Language != want) continue;
                    int index = _cmbVoice.Items.Add(voice);
                    if (select < 0 && !string.IsNullOrEmpty(saved)
                        && string.Equals(voice.Description, saved, StringComparison.OrdinalIgnoreCase))
                        select = index;
                }

                if (_cmbVoice.Items.Count == 0)
                {
                    _cmbVoice.Items.Add(wantChinese ? "（未安装中文语音）" : "（未安装英文语音）");
                    _cmbVoice.SelectedIndex = 0;
                    return;
                }

                _cmbVoice.SelectedIndex = select >= 0 ? select : 0;
                var selected = _cmbVoice.SelectedItem as VoiceInfo;
                _cmbVoice.ToolTip = selected == null ? null : selected.Description;
            }
            finally
            {
                _suppressEvents = false;
            }
        }

        #endregion

        #region 源与词库

        /// <summary>填充源下拉框（不发网络请求）。</summary>
        private void BuildSourceCombo()
        {
            var subject = _settings.GetActiveSubject();

            _suppressEvents = true;
            try
            {
                _cmbSource.Items.Clear();
                _cmbSource.Items.Add(_localSource);

                foreach (var source in OfficialSources.All) _cmbSource.Items.Add(source);
                foreach (var source in _settings.Sources)
                {
                    if (source != null && source.Enabled) _cmbSource.Items.Add(source);
                }

                _cmbSource.SelectedItem = FindSourceItem(subject.SourceId) ?? _localSource;
            }
            finally
            {
                _suppressEvents = false;
            }
        }

        private WordBookSource FindSourceItem(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;

            foreach (var item in _cmbSource.Items)
            {
                var source = item as WordBookSource;
                if (source != null && string.Equals(source.Id, id, StringComparison.OrdinalIgnoreCase))
                    return source;
            }
            return null;
        }

        /// <summary>载入当前学科的词库（源模式或本地模式）。</summary>
        private async Task OpenActiveBookAsync(bool refresh, bool announce)
        {
            var subject = _settings.GetActiveSubject();

            if (!subject.UsesSource)
            {
                LoadLocalBook(announce);
                return;
            }

            var source = WordBookStore.FindSource(_settings, subject.SourceId);
            if (source == null)
            {
                Status("找不到词库源，已改用本地文件。", true);
                subject.SourceId = "";
                LoadLocalBook(announce);
                return;
            }

            await LoadSourceAsync(source, refresh, announce);
        }

        private async Task LoadSourceAsync(WordBookSource source, bool refresh, bool announce)
        {
            if (source == null || string.IsNullOrWhiteSpace(source.Url)) return;

            if (source.IsOfficial && OfficialSources.IsPlaceholder(source.Url))
            {
                ClearBooks("官方源还没配置地址");
                Status("官方源地址尚未配置：请在插件源码 OfficialSources.cs 里填入你自己的官方源地址。", true);
                return;
            }

            var subject = _settings.GetActiveSubject();
            _currentSource = source;

            CancelLoad();
            var cts = new CancellationTokenSource();
            _loadCts = cts;
            _loading = true;

            _suppressEvents = true;
            try
            {
                _cmbSource.SelectedItem = FindSourceItem(source.Id) ?? _cmbSource.SelectedItem;
            }
            finally
            {
                _suppressEvents = false;
            }

            SetBookPlaceholder(refresh ? "正在刷新…" : "正在载入…");
            Status(refresh ? "正在刷新词库源…" : "正在读取词库源…");

            try
            {
                var index = await _sourceService.LoadIndexAsync(source, refresh, cts.Token);
                if (cts.Token.IsCancellationRequested) return;

                _currentIndex = index;
                FillBookCombo(index, source);

                var target = FindBook(index, subject.BookId) ?? FirstBook(index);
                if (target == null)
                {
                    ClearItems();
                    UpdateSourceInfo(source.Name, "没有" + subject.DisplayName + "词库", true);
                    Status(string.Format("「{0}」里没有{1}词库。可以换一个源，或添加自己的源。",
                        source.Name, subject.DisplayName), true);
                    return;
                }

                SetCurrentBook(target);

                await LoadBookAsync(source, target, refresh, announce);
            }
            catch (OperationCanceledException)
            {
                // 切走了，忽略
            }
            catch (Exception ex)
            {
                ClearBooks("载入失败");
                Status("读取词库源失败：" + ex.Message, true);
            }
            finally
            {
                if (_loadCts == cts) _loading = false;
            }
        }

        private async Task LoadBookAsync(WordBookSource source, BookRef book, bool refresh, bool announce)
        {
            if (book == null) return;

            var subject = _settings.GetActiveSubject();
            var cts = _loadCts;

            try
            {
                var wordBook = await _sourceService.LoadBookAsync(source, book, refresh, cts == null ? CancellationToken.None : cts.Token);
                if (cts != null && cts.Token.IsCancellationRequested) return;

                subject.SourceId = source.Id;
                subject.BookId = book.Id;
                WordBookStore.SaveSettings(_settings);

                ApplyBook(wordBook, book.Name, source, announce, source.Name);
            }
            catch (OperationCanceledException)
            {
                // 忽略
            }
            catch (Exception ex)
            {
                bool cached = _sourceService.HasCachedBook(source, book);
                Status("载入词库失败：" + ex.Message + (cached ? "" : "（本地也没有缓存，请联网后点「刷新」）"), true);
            }
        }

        private void LoadLocalBook(bool announce)
        {
            var subject = _settings.GetActiveSubject();
            var path = WordBookStore.ResolvePath(subject.SourcePath);

            if (string.IsNullOrWhiteSpace(path))
            {
                path = WordBookStore.ResolvePath(_settings.ActiveSubject == "chinese"
                    ? "words/chinese.json"
                    : "words/english.json");
            }

            string error;
            var book = WordBookStore.LoadBook(path, out error);

            if (error != null && !File.Exists(path))
            {
                ClearItems();
                ClearBooks("（没有本地词库）");
                UpdateSourceInfo(Path.GetFileName(path), error, true);
                Status("本地词库不存在：" + path + "。可以点「本地 json…」选一个，或从 docx / txt 导入。", true);
                return;
            }

            var title = string.IsNullOrEmpty(book.Name) ? Path.GetFileNameWithoutExtension(path) : book.Name;
            SetBookComboText(title);
            _currentIndex = null;   // 本地词库不吃源的预设
            ApplyBook(book, title, null, announce, WordBookStore.ToStorablePath(path));

            if (error != null) Status(error, true);
        }

        /// <summary>把词库内容套进面板：词条、内嵌设置、队列。</summary>
        private void ApplyBook(WordBook book, string title, WordBookSource source, bool announce, string detail = null)
        {
            StopPlayback();

            _currentBook = book;
            _currentSource = source;

            _items.Clear();
            if (book != null && book.Items != null) _items.AddRange(book.Items);

            // 三层设置：源预设（快速/慢速）→ 词库自带 → 面板上的手动调整
            var preset = _currentIndex == null ? null : _currentIndex.Settings;
            string applied;
            ApplyBookSettings(BookSettings.Combine(preset, book == null ? null : book.Settings),
                out applied, preset == null || preset.IsEmpty ? null : "源预设");

            _engine.Load(_items, _settings.RandomOrder);
            _completed = false;

            UpdateSourceInfo(string.IsNullOrWhiteSpace(detail) ? title : detail, null, false);
            RenderCard(null);
            UpdatePlayButtons();

            if (announce)
            {
                var message = string.Format("已载入《{0}》· {1} 条", title, _items.Count);
                if (!string.IsNullOrEmpty(applied)) message += " · " + applied;
                Status(message);
            }
            else if (!string.IsNullOrEmpty(applied))
            {
                Status("已套用设置：" + applied);
            }
            else if (_items.Count == 0)
            {
                Status("这个词库没有词条。", true);
            }
        }

        /// <summary>套用词库里写的听写设置；返回人类可读的说明。</summary>
        private void ApplyBookSettings(BookSettings bookSettings, out string applied, string presetLabel = null)
        {
            applied = null;
            if (bookSettings == null) return;

            var notes = new List<string>();
            var subject = _settings.GetActiveSubject();

            if (!string.IsNullOrWhiteSpace(bookSettings.PromptMode))
            {
                _settings.PromptMode = PromptModes.Normalize(bookSettings.PromptMode, _settings.PromptMode);
                notes.Add("报读 " + PromptModes.LabelOf(_settings.PromptMode));
            }

            if (!string.IsNullOrWhiteSpace(bookSettings.DisplayMode))
            {
                _settings.DisplayMode = DisplayModes.Normalize(bookSettings.DisplayMode, _settings.DisplayMode);
                notes.Add("显示 " + DisplayModes.LabelOf(_settings.DisplayMode));
            }

            if (!string.IsNullOrWhiteSpace(bookSettings.Language))
            {
                subject.Language = bookSettings.Language.Trim();
                notes.Add(bookSettings.Language.Trim());
            }

            if (bookSettings.RepeatCount.HasValue)
            {
                _settings.RepeatCount = Math.Max(1, Math.Min(3, bookSettings.RepeatCount.Value));
                notes.Add("每词 " + _settings.RepeatCount + " 遍");
            }

            if (bookSettings.IntervalSeconds.HasValue)
            {
                _settings.IntervalSeconds = Math.Max(1, Math.Min(60, bookSettings.IntervalSeconds.Value));
                notes.Add("间隔 " + _settings.IntervalSeconds + " 秒");
            }

            if (bookSettings.Rate.HasValue)
            {
                _settings.Rate = Math.Max(-10, Math.Min(10, bookSettings.Rate.Value));
                notes.Add("语速 " + _settings.Rate);
            }

            if (bookSettings.RandomOrder.HasValue) _settings.RandomOrder = bookSettings.RandomOrder.Value;
            if (bookSettings.AutoAdvance.HasValue) _settings.AutoAdvance = bookSettings.AutoAdvance.Value;

            if (!string.IsNullOrWhiteSpace(bookSettings.Voice))
            {
                bool chinese = (subject.Language ?? "").StartsWith("zh", StringComparison.OrdinalIgnoreCase);
                if (chinese) _settings.VoiceChinese = bookSettings.Voice.Trim();
                else _settings.VoiceEnglish = bookSettings.Voice.Trim();
            }

            if (notes.Count == 0) return;

            applied = (string.IsNullOrEmpty(presetLabel) ? "" : presetLabel + " · ") + string.Join(" · ", notes);
            ApplySettingsToWidgets();
            RefreshVoices();
            WordBookStore.SaveSettings(_settings);
        }

        private void FillBookCombo(SourceIndex index, WordBookSource source)
        {
            _bookRefs.Clear();
            _suppressEvents = true;
            try
            {
                if (index == null || index.Books == null || index.Books.Count == 0)
                {
                    SetBookPlaceholder("（这个源是空的）");
                    return;
                }

                foreach (var book in index.Books)
                {
                    if (!SubjectMatches(book.Subject)) continue;
                    book.SourceId = source == null ? "" : source.Id;
                    _bookRefs.Add(book);
                }

                if (_bookRefs.Count == 0)
                {
                    SetBookPlaceholder("（没有" + _settings.GetActiveSubject().DisplayName + "词库）");
                    return;
                }

                SetCurrentBook(_bookRefs[0]);
            }
            finally
            {
                _suppressEvents = false;
            }
        }

        private bool SubjectMatches(string subject)
        {
            if (string.IsNullOrWhiteSpace(subject)) return true;

            var value = subject.Trim().ToLowerInvariant();
            bool wantChinese = _settings.ActiveSubject == "chinese";

            switch (value)
            {
                case "chinese":
                case "zh":
                case "cn":
                case "语文":
                case "中文":
                    return wantChinese;
                case "english":
                case "en":
                case "英语":
                case "英文":
                    return !wantChinese;
                default:
                    return true;
            }
        }

        /// <summary>
        /// 在当前学科筛出来的词库里找 BookId。
        /// 一个源里同时有语文和英语，切学科时若沿用旧 BookId 会跨学科命中，所以只查筛过的列表。
        /// </summary>
        private BookRef FindBook(SourceIndex index, string bookId)
        {
            if (index == null || string.IsNullOrWhiteSpace(bookId)) return null;

            foreach (var book in _bookRefs)
            {
                if (string.Equals(book.Id, bookId, StringComparison.OrdinalIgnoreCase)) return book;
            }
            return null;
        }

        private BookRef FirstBook(SourceIndex index)
        {
            return _bookRefs.Count == 0 ? null : _bookRefs[0];
        }

        /// <summary>把「当前词库」显示成 人教版 / 八年级 / Unit 1，点一下开目录树。</summary>
        private void SetCurrentBook(BookRef book)
        {
            _currentBookRef = book;
            _bookPath.Text = book == null ? "（未选择）" : book.DisplayPath;
            _bookPath.SetEnabled(book != null);
        }

        /// <summary>还没选出词库时的占位文字（正在载入 / 源是空的 / 本地文件…）。</summary>
        private void SetBookPlaceholder(string text)
        {
            _currentBookRef = null;
            _bookPath.Text = string.IsNullOrWhiteSpace(text) ? "（未选择）" : text;
            _bookPath.SetEnabled(false);
        }

        private void ClearBooks(string text)
        {
            _bookRefs.Clear();
            SetBookPlaceholder(text);
        }

        /// <summary>本地模式下把当前文件名显示在词库位置上（它只是一个占位项）。</summary>
        private void SetBookComboText(string text)
        {
            _bookRefs.Clear();
            SetBookPlaceholder(string.IsNullOrWhiteSpace(text) ? "（本地文件）" : text);
        }

        private void ClearItems()
        {
            StopPlayback();
            _items.Clear();
            _engine.Load(_items, _settings.RandomOrder);
            _completed = false;
            RenderCard(null);
            UpdatePlayButtons();
        }

        private void UpdateSourceInfo(string detail, string error, bool isError)
        {
            if (error != null)
            {
                _sourceInfo.Text = "词库：" + detail + " · " + error;
                _sourceInfo.Foreground = UiKit.Danger;
                _sourceInfo.ToolTip = _currentSource == null ? null : _currentSource.Url;
                return;
            }

            _sourceInfo.Text = string.Format("{0}  ·  {1} 条", detail, _items.Count);
            _sourceInfo.Foreground = isError ? UiKit.Danger : UiKit.Muted;
            _sourceInfo.ToolTip = _currentSource == null ? detail : _currentSource.Url;
        }

        private void OnSourceChanged()
        {
            if (_suppressEvents || _loading) return;

            var source = _cmbSource.SelectedItem as WordBookSource;
            if (source == null) return;

            var subject = _settings.GetActiveSubject();
            subject.SourceId = source.Id;
            subject.BookId = "";
            WordBookStore.SaveSettings(_settings);

            if (source.Id.Length == 0)
            {
                ClearBooks("本地文件");
                LoadLocalBook(true);
                return;
            }

            _ = LoadSourceAsync(source, false, true);
        }

        /// <summary>点「当前词库」框：面板里展开目录树，选完直接载入。</summary>
        private void ChooseBook()
        {
            if (_bookRefs.Count == 0) return;

            var picker = new BookPickerWindow(_bookRefs, _currentBookRef);
            picker.Embed();

            picker.Finished += (s, ok) =>
            {
                _sheet.Close();
                if (!ok || picker.Selected == null) return;

                var source = _cmbSource.SelectedItem as WordBookSource;
                if (source == null || source.Id.Length == 0) return;
                if (ReferenceEquals(picker.Selected, _currentBookRef)) return;

                SetCurrentBook(picker.Selected);
                _ = LoadBookAsync(source, picker.Selected, false, true);
            };

            var content = picker.DetachContent();
            _sheet.Show("选择词库", content, () => picker.Finish(false));

            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { picker.FocusFilter(); }
                catch (Exception) { /* 内容还没布局好时忽略 */ }
            }), DispatcherPriority.Input);
        }

        private void RefreshCurrentSource()
        {
            var source = _cmbSource.SelectedItem as WordBookSource;
            if (source == null) return;

            if (source.Id.Length == 0)
            {
                LoadLocalBook(true);
                Status("已重新读取本地词库");
                return;
            }

            _ = LoadSourceAsync(source, true, true);
        }

        private void ManageSources()
        {
            var manager = new SourceManagerWindow(_settings);
            manager.Embed();

            manager.Finished += (s, ok) =>
            {
                _sheet.Close();
                ApplySourceChanges(manager.Changed);
            };

            _sheet.Show("词库源管理", manager.DetachContent(), () => manager.Finish());
        }

        /// <summary>源管理关掉之后：刷新源下拉，必要时换一个能用的源重新载词库。</summary>
        private void ApplySourceChanges(bool changed)
        {
            if (!changed) return;

            BuildSourceCombo();

            var subject = _settings.GetActiveSubject();
            if (subject.UsesSource && WordBookStore.FindSource(_settings, subject.SourceId) == null)
            {
                subject.SourceId = "";
                subject.BookId = "";
                WordBookStore.SaveSettings(_settings);
            }

            _ = OpenActiveBookAsync(false, true);
        }

        private void ChooseLocalJson()
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择词库 json 文件",
                Filter = "词库文件 (*.json)|*.json|所有文件 (*.*)|*.*",
                CheckFileExists = true
            };

            if (!DialogHost.PickFile(dialog, this)) return;

            try
            {
                var stored = WordBookStore.ImportLocalBook(dialog.FileName);

                var subject = _settings.GetActiveSubject();
                subject.SourceId = "";
                subject.BookId = "";
                subject.SourcePath = WordBookStore.ToStorablePath(stored);
                WordBookStore.SaveSettings(_settings);

                _suppressEvents = true;
                try { _cmbSource.SelectedItem = _localSource; }
                finally { _suppressEvents = false; }

                ClearBooks("本地文件");
                LoadLocalBook(true);
                Status("已导入：" + Path.GetFileName(stored) + "（副本已放进插件配置目录）");
            }
            catch (Exception ex)
            {
                Status("导入失败：" + ex.Message, true);
            }
        }

        private void CancelLoad()
        {
            try
            {
                if (_loadCts != null)
                {
                    _loadCts.Cancel();
                    _loadCts.Dispose();
                    _loadCts = null;
                }
            }
            catch (Exception)
            {
                // 忽略
            }
        }

        private void SwitchSubject(string key)
        {
            if (string.Equals(_settings.ActiveSubject, key, StringComparison.OrdinalIgnoreCase)) return;

            StopPlayback();
            _settings.ActiveSubject = key;
            WordBookStore.SaveSettings(_settings);

            _btnEnglish.SetActive(key == "english");
            _btnChinese.SetActive(key == "chinese");

            BuildSourceCombo();
            RefreshVoices();
            _ = OpenActiveBookAsync(false, false);
            Status("已切换到" + _settings.GetActiveSubject().DisplayName + "听写");
        }

        private void OpenWordsFolder()
        {
            try
            {
                Directory.CreateDirectory(WordBookStore.WordsFolder);
                Process.Start(new ProcessStartInfo
                {
                    FileName = WordBookStore.WordsFolder,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Status("打开文件夹失败：" + ex.Message, true);
            }
        }

        /// <summary>大屏 / 跟读窗口：和面板共用同一个队列，关掉后回到同一个位置。</summary>
        private void OpenBigScreen()
        {
            if (_items.Count == 0)
            {
                Status("词库为空，先选词库或导入词表", true);
                return;
            }

            // 已经开着就别再开第二个：直接把它提到前面
            if (_bigScreen != null)
            {
                if (_bigScreen.IsVisible)
                {
                    _bigScreen.Activate();
                    DialogHost.Reassert(_bigScreen);
                    Status("大屏已经打开了");
                    return;
                }

                _bigScreen = null;
            }

            // 大屏要独占语音，先把面板这边的朗读停掉（位置保留）
            StopPlayback();

            // 先把宿主主窗口认下来：下面要关听写弹层，关掉之后面板就离开视觉树了，
            // 那时候再去找 Owner 就找不到了（大屏会变成没主的窗口，被主界面随便盖）
            DialogHost.RememberHost(this);

            // 大屏一出来就把听写弹层收掉：老师此刻要看的是整屏词格，不是这块面板
            // （宿主 1.8+ 用 BindPopupController 关；1.7.x 没有这个 API，退化成把弹层窗口藏起来）
            var popupClosed = HostShell.ClosePanel();

            var window = new BigScreenWindow(_engine, _settings, _speech);
            _bigScreen = window;

            window.Closed += (s, e) =>
            {
                if (ReferenceEquals(_bigScreen, window)) _bigScreen = null;

                // 大屏用非模态打开，主界面一直活着，回来时补一次界面状态
                if (_controlRow != null) _controlRow.IsEnabled = true;

                // 大屏全屏时把浮动栏收到了屏幕边缘，关窗时展开回去
                HostShell.ExpandChrome();

                // 宿主没有关弹层的 API 时，弹层是被我们「藏」起来的，关大屏要放回来
                if (HostShell.PanelHiddenByUs) HostShell.OpenPanel();

                // 主窗口的置顶状态还回去（PPT 模式还要靠它盖住放映窗口）
                HostShell.RestoreHostTopMost();

                _completed = false;
                RenderCard(_engine.Current);
                UpdatePlayButtons();
                Status("已关闭大屏");
            };

            // 非模态：主界面（白板）照常可用、随时能关；窗口挂在宿主主窗口下，主界面压不住它
            DialogHost.ShowFloating(window, this, _settings.BigScreenTopmost);

            // 再补一层：让宿主主窗口临时退出置顶层。它是 TOPMOST 的时候，
            // 光靠"大屏也置顶"永远是谁后激活谁在上（这就是改了 Owner 也还被挡住的原因）
            if (_settings.BigScreenTopmost) HostShell.LowerHostTopMost();

            // 面板还在，但朗读由大屏接管，避免两处同时出声
            if (_controlRow != null) _controlRow.IsEnabled = false;
            Status(popupClosed ? "大屏已打开（关掉大屏后回到这里）" : "大屏已打开，点一下面板外面就能收起面板");
        }

        /// <summary>手动导出本轮（已报读的那几条，顺序同听写）。</summary>
        private void ExportTxt()
        {
            if (_engine.Position <= 0)
            {
                Status("还没有开始听写，没有可导出的内容", true);
                return;
            }

            var path = TryExport();
            if (path != null) Status("已导出 " + path);
        }

        private void OpenExportsFolder()
        {
            try
            {
                Directory.CreateDirectory(DictationExporter.ExportsFolder);
                Process.Start(new ProcessStartInfo
                {
                    FileName = DictationExporter.ExportsFolder,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Status("打开文件夹失败：" + ex.Message, true);
            }
        }

        private string TryExport()
        {
            try
            {
                var path = DictationExporter.Export(_engine.PlayedEntries(), CurrentBookName(),
                    CurrentBookSourcePath(), CurrentIndexSourcePath());
                _lastExportPath = path;
                return path;
            }
            catch (Exception ex)
            {
                Status("导出失败：" + ex.Message, true);
                return null;
            }
        }

        /// <summary>导出抬头用：这个词库的 json 到底从哪儿来的（远程链接或本地绝对路径）。</summary>
        private string CurrentBookSourcePath()
        {
            if (_currentBookRef != null)
            {
                if (!string.IsNullOrWhiteSpace(_currentBookRef.ResolvedUrl)) return _currentBookRef.ResolvedUrl.Trim();
                if (!string.IsNullOrWhiteSpace(_currentBookRef.Url)) return _currentBookRef.Url.Trim();
            }

            // 本地词库：配置里存的是相对路径，导出时给出绝对路径更好找
            var subject = _settings.GetActiveSubject();
            var path = WordBookStore.ResolvePath(subject.SourcePath);
            if (!string.IsNullOrWhiteSpace(path)) return path;

            return string.IsNullOrWhiteSpace(subject.SourcePath) ? null : subject.SourcePath;
        }

        /// <summary>导出抬头用：词库源索引（index.json）的地址，本地词库没有。</summary>
        private string CurrentIndexSourcePath()
        {
            var source = _currentSource;
            if (source == null) return null;
            if (source.IsOfficial && OfficialSources.IsPlaceholder(source.Url)) return null;

            return string.IsNullOrWhiteSpace(source.Url) ? null : source.Url.Trim();
        }

        /// <summary>导出文件名用：优先词库名，其次词库路径，最后是学科名。</summary>
        private string CurrentBookName()
        {
            if (_currentBook != null && !string.IsNullOrWhiteSpace(_currentBook.Name)) return _currentBook.Name;
            if (_currentBookRef != null && !string.IsNullOrWhiteSpace(_currentBookRef.Name)) return _currentBookRef.Name;

            var subject = _settings.GetActiveSubject();
            return string.IsNullOrWhiteSpace(subject.DisplayName) ? "听写" : subject.DisplayName + "听写";
        }

        private void ImportDocuments()        {
            var dialog = new OpenFileDialog
            {
                Title = "选择要导入的词表（每行一条，如：apple 苹果）",
                Filter = "词表文件 (*.docx;*.txt)|*.docx;*.txt|Word 文档 (*.docx)|*.docx|文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
                Multiselect = true,
                CheckFileExists = true
            };

            if (!DialogHost.PickFile(dialog, this)) return;

            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in _items)
            {
                if (!string.IsNullOrWhiteSpace(item.Text)) existing.Add(item.Text.Trim());
            }

            var added = new List<WordEntry>();
            int duplicate = 0;
            int skipped = 0;
            string firstWarning = null;

            foreach (var file in dialog.FileNames)
            {
                ImportResult result;
                try
                {
                    result = DocumentImporter.Import(file);
                }
                catch (Exception ex)
                {
                    Status("导入失败：" + ex.Message, true);
                    return;
                }

                skipped += result.SkippedLines;
                if (firstWarning == null && result.Warnings.Count > 0)
                    firstWarning = result.Warnings[0];

                foreach (var entry in result.Items)
                {
                    var key = (entry.Text ?? "").Trim();
                    if (key.Length == 0) continue;
                    if (existing.Add(key)) added.Add(entry);
                    else duplicate++;
                }
            }

            if (added.Count == 0)
            {
                Status(firstWarning ?? string.Format("没有新增词条（重复 {0} 条，跳过 {1} 行）", duplicate, skipped), true);
                return;
            }

            StopPlayback();
            _items.AddRange(added);

            var subject = _settings.GetActiveSubject();
            string path;
            bool switchedToLocal = false;

            if (subject.UsesSource)
            {
                // 源里的词库是只读缓存，导入的内容另存为本地词库
                var name = SafeLocalName(_currentBook == null || string.IsNullOrWhiteSpace(_currentBook.Name)
                    ? subject.DisplayName + "词库"
                    : _currentBook.Name + "（导入）");
                path = Path.Combine(WordBookStore.WordsFolder, name + ".json");

                subject.SourceId = "";
                subject.BookId = "";
                subject.SourcePath = WordBookStore.ToStorablePath(path);
                switchedToLocal = true;

                _suppressEvents = true;
                try { _cmbSource.SelectedItem = _localSource; }
                finally { _suppressEvents = false; }
            }
            else
            {
                path = WordBookStore.ResolvePath(subject.SourcePath);
                if (string.IsNullOrWhiteSpace(path))
                    path = Path.Combine(WordBookStore.WordsFolder, subject.DisplayName + "词库.json");
            }

            try
            {
                WordBookStore.SaveItems(path, Path.GetFileNameWithoutExtension(path), _settings.ActiveSubject,
                    subject.Language, _items);
            }
            catch (Exception ex)
            {
                Status("写入词库失败：" + ex.Message, true);
                return;
            }

            WordBookStore.SaveSettings(_settings);
            ClearBooks("本地文件");
            _engine.Load(_items, _settings.RandomOrder);
            _completed = false;
            UpdateSourceInfo(Path.GetFileNameWithoutExtension(path), null, false);
            RenderCard(null);
            UpdatePlayButtons();

            var message = string.Format("导入完成：新增 {0} 条，重复 {1} 条，跳过 {2} 行", added.Count, duplicate, skipped);
            if (switchedToLocal) message += "；已另存为本地词库（源里的词库不会被改动）";
            Status(message);
        }

        private static string SafeLocalName(string name)
        {
            var value = (name ?? "").Trim();
            if (value.Length == 0) return "词库";

            foreach (var c in Path.GetInvalidFileNameChars()) value = value.Replace(c, '_');
            return value.Length > 60 ? value.Substring(0, 60) : value;
        }

        #endregion

        #region 播放

        private void TogglePlay()
        {
            if (_playing)
            {
                PausePlayback();
                return;
            }

            if (_items.Count == 0)
            {
                Status("词库为空，请先选择或导入词库", true);
                return;
            }

            if (_completed || _engine.Current == null)
            {
                _engine.Reset(_settings.RandomOrder);
                if (_engine.MoveNext() == null)
                {
                    Status("没有可听写的词条", true);
                    return;
                }
            }

            _completed = false;
            _playing = true;
            UpdatePlayButtons();
            PlayCurrent();
        }

        private void PlayCurrent()
        {
            var entry = _engine.Current;
            RenderCard(entry);

            if (entry == null)
            {
                Finish();
                return;
            }

            int id;
            CancelSpeech();
            id = ++_playId;

            var cts = new CancellationTokenSource();
            _speakCts = cts;

            Status("正在朗读…");
            _ = SpeakCurrentAsync(entry, id, cts.Token);
        }

        private async Task SpeakCurrentAsync(WordEntry entry, int id, CancellationToken ct)
        {
            try
            {
                await SpeakEntryAsync(entry, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Status("朗读失败：" + ex.Message, true);
                _playing = false;
                UpdatePlayButtons();
                return;
            }

            if (id != _playId) return;
            if (!_playing) return;

            Status("朗读完成");
            if (_settings.AutoAdvance)
                ScheduleAdvance();
        }

        private async Task SpeakEntryAsync(WordEntry entry, CancellationToken ct)
        {
            var segments = entry.GetSpeakSegments(_settings.PromptMode);
            if (segments.Count == 0)
                throw new InvalidOperationException("该词条没有可朗读的内容");

            int repeat = Math.Max(1, _settings.RepeatCount);

            for (int round = 0; round < repeat; round++)
            {
                if (round > 0) await Task.Delay(900, ct);

                for (int i = 0; i < segments.Count; i++)
                {
                    if (i > 0) await Task.Delay(650, ct);

                    var text = segments[i];
                    var voice = TextLineParser.ContainsChinese(text)
                        ? _settings.VoiceChinese
                        : _settings.VoiceEnglish;

                    await _speech.SpeakAsync(text, voice, _settings.Rate, _settings.Volume, ct);

                    if (!string.IsNullOrEmpty(_speech.LastWarning))
                        Status(_speech.LastWarning, true);
                }
            }
        }

        private void ScheduleAdvance()
        {
            _advanceTimer.Stop();
            _advanceTimer.Interval = TimeSpan.FromSeconds(Math.Max(1, _settings.IntervalSeconds));
            _advanceTimer.Start();
        }

        private void OnAdvanceTick(object sender, EventArgs e)
        {
            _advanceTimer.Stop();
            if (!_playing) return;

            if (_engine.MoveNext() == null)
            {
                Finish();
                return;
            }

            PlayCurrent();
        }

        private void PausePlayback()
        {
            _advanceTimer.Stop();
            CancelSpeech();
            _playing = false;
            UpdatePlayButtons();
            Status("已暂停，点「继续」从当前词接着听");
        }

        private void StopAndReset()
        {
            StopPlayback();
            _engine.Reset(_settings.RandomOrder);
            _completed = false;
            RenderCard(null);
            UpdatePlayButtons();
            Status("已停止");
        }

        private void StopPlayback()
        {
            _advanceTimer.Stop();
            CancelSpeech();
            _playing = false;
            UpdatePlayButtons();
        }

        private void CancelSpeech()
        {
            _playId++;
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

            _speech.Stop();
        }

        private void Finish()
        {
            _advanceTimer.Stop();
            _playing = false;
            _completed = true;
            UpdatePlayButtons();

            var message = string.Format("本轮听写完成，共 {0} 条", _engine.Count);

            if (_settings.AutoExport)
            {
                var path = TryExport();
                if (path != null) message += "；已按顺序导出 " + Path.GetFileName(path);
            }

            Status(message);
        }

        private void MoveNext()
        {
            _advanceTimer.Stop();
            CancelSpeech();

            if (_engine.MoveNext() == null)
            {
                Finish();
                return;
            }

            if (_playing) PlayCurrent();
            else
            {
                RenderCard(_engine.Current);
                Status("已跳到下一个");
            }
        }

        private void MovePrevious()
        {
            _advanceTimer.Stop();
            CancelSpeech();

            if (_engine.MovePrevious() == null)
            {
                Status("已经是第一个了");
                return;
            }

            if (_playing) PlayCurrent();
            else
            {
                RenderCard(_engine.Current);
                Status("已回到上一个");
            }
        }

        private void TryListen()
        {
            // 试听会抢占语音，先把正在进行的听写停下来（位置保留，可继续）
            StopPlayback();

            var text = _settings.ActiveSubject == "chinese" ? "听写测试，静谧" : "This is a dictation test";
            var voice = TextLineParser.ContainsChinese(text) ? _settings.VoiceChinese : _settings.VoiceEnglish;

            CancelSpeech();
            _ = ListenAsync(text, voice);
        }

        private async Task ListenAsync(string text, string voice)
        {
            try
            {
                var cts = new CancellationTokenSource();
                _speakCts = cts;
                await _speech.SpeakAsync(text, voice, _settings.Rate, _settings.Volume, cts.Token);
                Status("试听完成");
            }
            catch (OperationCanceledException)
            {
                // 被打断
            }
            catch (Exception ex)
            {
                Status("试听失败：" + ex.Message, true);
            }
        }

        #endregion

        #region 渲染

        private void RenderCard(WordEntry entry)
        {
            _cardProgress.Text = string.Format("{0} / {1}", _engine.Position, _engine.Count);

            if (entry == null)
            {
                _cardMain.FontSize = 20;
                _cardMain.Foreground = UiKit.Muted;
                _cardMain.Text = _items.Count == 0 ? "词库为空" : "准备就绪";
                _cardSub.Text = _items.Count == 0 ? "选择词库或从 docx / txt 导入" : "点「开始听写」";
                return;
            }

            var mode = DisplayModes.Normalize(_settings.DisplayMode);

            switch (mode)
            {
                case DisplayModes.Hidden:
                    _cardMain.FontSize = 26;
                    _cardMain.Foreground = UiKit.Faint;
                    _cardMain.Text = "• • •";
                    _cardSub.Text = "";
                    break;

                case DisplayModes.Translation:
                {
                    var text = string.IsNullOrWhiteSpace(entry.Translation) ? entry.Text : entry.Translation;
                    _cardMain.FontSize = FitFontSize(text, 30);
                    _cardMain.Foreground = UiKit.TextBrush;
                    _cardMain.Text = text;
                    _cardSub.Text = string.IsNullOrWhiteSpace(entry.Translation) ? "" : entry.Hint;
                    break;
                }

                case DisplayModes.TextTranslation:
                    _cardMain.FontSize = FitFontSize(entry.Text, 34);
                    _cardMain.Foreground = UiKit.TextBrush;
                    _cardMain.Text = entry.Text;
                    _cardSub.Text = entry.GetSubtitle();
                    break;

                default:
                    _cardMain.FontSize = FitFontSize(entry.Text, 34);
                    _cardMain.Foreground = UiKit.TextBrush;
                    _cardMain.Text = entry.Text;
                    _cardSub.Text = "";
                    break;
            }
        }

        private static double FitFontSize(string text, double max)
        {
            int length = (text ?? "").Length;
            if (length <= 8) return max;
            if (length <= 14) return max - 6;
            if (length <= 24) return max - 12;
            return max - 16;
        }

        private void UpdatePlayButtons()
        {
            if (_btnPlay != null) _btnPlay.Text = _playing ? "暂停" : (_completed ? "再听一轮" : "开始听写");
            if (_btnStop != null) _btnStop.SetEnabled(_playing || _engine.Position > 0);
        }

        private void Status(string text, bool isError = false)
        {
            if (_status == null) return;
            _status.Text = text ?? "";
            _status.Foreground = isError ? UiKit.Danger : UiKit.Muted;
        }

        #endregion

        #region 选项回调

        private void OnRandomChanged(bool value)
        {
            if (_suppressEvents) return;
            _settings.RandomOrder = value;
            WordBookStore.SaveSettings(_settings);
            _engine.SetShuffle(value);
            RenderCard(_engine.Current);
            Status(value ? "已开启随机顺序" : "已切换为顺序听写");
        }

        private void OnAutoChanged(bool value)
        {
            if (_suppressEvents) return;
            _settings.AutoAdvance = value;
            WordBookStore.SaveSettings(_settings);
            if (!value) _advanceTimer.Stop();
            Status(value ? "读完自动跳到下一个" : "读完停住，手动点「下一个」");
        }

        private void OnAutoExportChanged(bool value)
        {
            if (_suppressEvents) return;
            _settings.AutoExport = value;
            WordBookStore.SaveSettings(_settings);
            Status(value ? "一轮结束后会按顺序导出 txt" : "结束后不自动导出，可用「导出本次 txt」手动导");
        }

        private void OnRepeatChanged()
        {
            if (_suppressEvents) return;
            int index = _cmbRepeat.SelectedIndex;
            if (index < 0 || index >= RepeatOptions.Length) return;
            _settings.RepeatCount = RepeatOptions[index];
            WordBookStore.SaveSettings(_settings);
        }

        private void OnIntervalChanged()
        {
            if (_suppressEvents) return;
            int index = _cmbInterval.SelectedIndex;
            if (index < 0 || index >= IntervalOptions.Length) return;
            _settings.IntervalSeconds = IntervalOptions[index];
            WordBookStore.SaveSettings(_settings);
        }

        private void OnPromptChanged()
        {
            if (_suppressEvents) return;
            int index = _cmbPrompt.SelectedIndex;
            if (index < 0 || index >= PromptModes.All.Length) return;

            _settings.PromptMode = PromptModes.All[index];
            WordBookStore.SaveSettings(_settings);

            switch (_settings.PromptMode)
            {
                case PromptModes.Translation:
                    Status("报读释义（听中文写英文）");
                    break;
                case PromptModes.Both:
                    Status("先读原文，再读释义");
                    break;
                case PromptModes.Spell:
                    Status("报读单词并逐字母拼读");
                    break;
                default:
                    Status("报读原文");
                    break;
            }
        }

        private void OnDisplayChanged()
        {
            if (_suppressEvents) return;
            int index = _cmbDisplay.SelectedIndex;
            if (index < 0 || index >= DisplayModes.All.Length) return;

            _settings.DisplayMode = DisplayModes.All[index];
            WordBookStore.SaveSettings(_settings);
            RenderCard(_engine.Current);

            Status(_settings.DisplayMode == DisplayModes.Hidden
                ? "已隐藏文字，只朗读（适合盲听）"
                : "显示格式：" + DisplayModes.LabelOf(_settings.DisplayMode));
        }

        private void OnRateChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_suppressEvents) return;
            _settings.Rate = (int)Math.Round(e.NewValue);
            if (_rateText != null) _rateText.Text = _settings.Rate.ToString();
            WordBookStore.SaveSettings(_settings);
        }

        private void OnVoiceTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressEvents) return;

            var subject = _settings.GetActiveSubject();
            var text = (_txtVoice.Text ?? "").Trim();

            if ((subject.Language ?? "").StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                _settings.VoiceChinese = text;
            else
                _settings.VoiceEnglish = text;
        }

        #region TTS 引擎设置

        /// <summary>
        /// 「TTS 引擎…」抽屉：系统语音 ↔ 外部程序一键切换，外部程序怎么写都在这里配。
        /// 配置可以导出成 json，老师之间互相传（含参数模板和语音名）。
        /// </summary>
        private void OpenTtsSheet()
        {
            // 抽屉被「返回」/ Esc 收起时补一次保存：光标可能还在某个输入框里，没触发 LostFocus
            _sheet.Show("TTS 引擎", BuildTtsSheet(), () =>
            {
                WordBookStore.SaveSettings(_settings);
                _speech.Attach(_settings);
                RefreshVoices();
            });
        }

        private UIElement BuildTtsSheet()
        {
            var stack = new StackPanel { Orientation = Orientation.Vertical };

            var intro = UiKit.Label(
                "系统语音零配置。想换更好的音色，就把下载好的 TTS 程序接进来：edge-tts、piper、ChatTTS、VITS 都行——"
                + "只要能按命令行把文本合成成 wav / mp3 文件。", 12.5, UiKit.Muted);
            intro.TextWrapping = TextWrapping.Wrap;
            stack.Children.Add(intro);

            // ── 引擎选择 ────────────────────────────────
            var engineRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 12, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            var engineLabel = UiKit.Label("引擎", 12, UiKit.Muted);
            engineLabel.Margin = new Thickness(0, 0, 8, 0);
            engineRow.Children.Add(engineLabel);

            var engine = UiKit.Combo(190, null);
            foreach (var label in TtsEngines.Labels) engine.Items.Add(label);
            engine.SelectedIndex = TtsEngines.IndexOf(_settings.TtsEngine);
            engineRow.Children.Add(engine);

            stack.Children.Add(engineRow);

            // ── 外部程序配置 ─────────────────────────────
            var external = new StackPanel { Orientation = Orientation.Vertical };

            var cmdRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 12, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            var cmdLabel = UiKit.Label("程序", 12, UiKit.Muted);
            cmdLabel.Margin = new Thickness(0, 0, 8, 0);
            cmdLabel.Width = 42;
            cmdRow.Children.Add(cmdLabel);

            // 这里不用占位容器（按钮要跟输入框同一行），直接用输入框 + ToolTip
            var command = UiKit.Input(12);
            command.Width = 278;
            command.Text = _settings.TtsCommand ?? "";
            command.ToolTip = "完整路径，或 PATH 里的命令名（如 edge-tts）";
            cmdRow.Children.Add(command);

            var browse = new PillButton("浏览…", () => { }, PillStyle.Default, 12);
            browse.Margin = new Thickness(8, 0, 0, 0);
            cmdRow.Children.Add(browse);

            external.Children.Add(cmdRow);

            // 参数模板
            var argsLabel = UiKit.Label("参数模板", 12, UiKit.Muted);
            argsLabel.Margin = new Thickness(0, 12, 0, 5);

            var arguments = UiKit.Input(12);
            arguments.Height = 62;
            arguments.MinHeight = 62;
            arguments.AcceptsReturn = true;
            arguments.TextWrapping = TextWrapping.Wrap;
            arguments.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            arguments.VerticalContentAlignment = VerticalAlignment.Top;
            arguments.Padding = new Thickness(9, 6, 9, 6);
            arguments.Text = _settings.TtsArguments ?? "";
            arguments.ToolTip = "占位符：{text} {voice} {out} {rate} {ratePct} {volume} {lang}";

            external.Children.Add(argsLabel);
            external.Children.Add(arguments);

            var placeholders = UiKit.Label(
                "可用占位符：{text} 文本（自带引号）、{voice} 语音名、{out} 输出音频（自带引号）、"
                + "{rate} 语速 -10~10、{ratePct} 如 +30%、{volume} 音量 0~100、{lang} zh-CN / en-US。",
                11.5, UiKit.Faint);
            placeholders.Margin = new Thickness(0, 8, 0, 0);
            placeholders.TextWrapping = TextWrapping.Wrap;
            external.Children.Add(placeholders);

            // 输出格式 / 超时
            var formatRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 10, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            var extLabel = UiKit.Label("音频格式", 12, UiKit.Muted);
            extLabel.Margin = new Thickness(0, 0, 6, 0);
            formatRow.Children.Add(extLabel);

            var outputExt = UiKit.Input(12);
            outputExt.Width = 78;
            outputExt.Text = _settings.TtsOutputExt ?? "mp3";
            outputExt.ToolTip = "程序实际输出的扩展名，比如 mp3 / wav / m4a";
            formatRow.Children.Add(outputExt);

            var timeoutLabel = UiKit.Label("超时", 12, UiKit.Muted);
            timeoutLabel.Margin = new Thickness(16, 0, 6, 0);
            formatRow.Children.Add(timeoutLabel);

            var timeout = UiKit.Input(12);
            timeout.Width = 58;
            timeout.Text = _settings.TtsTimeoutSeconds.ToString();
            formatRow.Children.Add(timeout);

            var timeoutUnit = UiKit.Label("秒", 12, UiKit.Muted);
            timeoutUnit.Margin = new Thickness(6, 0, 0, 0);
            formatRow.Children.Add(timeoutUnit);

            external.Children.Add(formatRow);

            var examples = UiKit.Label(
                "例子——edge-tts：程序填 edge-tts，模板 --voice {voice} --text {text} --write-media {out}，格式 mp3。\n"
                + "piper 从标准输入读文本、参数模板写不了管道：先写一个 run-piper.cmd 包一层，再把 .cmd 填到「程序」里。",
                11.5, UiKit.Faint);
            examples.Margin = new Thickness(0, 10, 0, 0);
            examples.TextWrapping = TextWrapping.Wrap;
            external.Children.Add(examples);

            // 测试
            var testRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 12, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            var testHint = UiKit.Label("", 11.5, UiKit.Muted);
            testHint.Margin = new Thickness(10, 0, 0, 0);
            testHint.TextWrapping = TextWrapping.Wrap;

            testRow.Children.Add(new PillButton("测试朗读", () => _ = TestTtsAsync(testHint), PillStyle.Primary, 12));
            testRow.Children.Add(testHint);
            external.Children.Add(testRow);

            stack.Children.Add(external);

            // ── 导入 / 导出 ─────────────────────────────
            stack.Children.Add(UiKit.Separator());

            var ioRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 6, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };

            var ioHint = UiKit.Label("", 11.5, UiKit.Muted);
            ioHint.Margin = new Thickness(10, 0, 0, 0);

            ioRow.Children.Add(new PillButton("导出配置…", () => ExportTtsProfile(ioHint), PillStyle.Default, 12));
            ioRow.Children.Add(new PillButton("导入配置…", () => ImportTtsProfile(ioHint), PillStyle.Default, 12));
            ioRow.Children.Add(ioHint);

            stack.Children.Add(ioRow);

            // ── 事件 ────────────────────────────────────
            Action sync = () =>
            {
                WordBookStore.SaveSettings(_settings);
                _speech.Attach(_settings);
                RefreshVoices();
            };

            engine.SelectionChanged += (s, e) =>
            {
                var index = Math.Max(0, Math.Min(engine.SelectedIndex, TtsEngines.All.Length - 1));
                _settings.TtsEngine = TtsEngines.All[index];
                external.Visibility = _settings.TtsEngine == TtsEngines.External
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                sync();
            };

            external.Visibility = TtsEngines.Normalize(_settings.TtsEngine) == TtsEngines.External
                ? Visibility.Visible
                : Visibility.Collapsed;

            command.TextChanged += (s, e) => _settings.TtsCommand = (command.Text ?? "").Trim();
            command.LostFocus += (s, e) => sync();
            arguments.TextChanged += (s, e) => _settings.TtsArguments = arguments.Text ?? "";
            arguments.LostFocus += (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(_settings.TtsArguments))
                    _settings.TtsArguments = "--voice {voice} --text {text} --write-media {out}";
                sync();
            };
            outputExt.TextChanged += (s, e) => _settings.TtsOutputExt = (outputExt.Text ?? "").Trim();
            outputExt.LostFocus += (s, e) => sync();
            timeout.TextChanged += (s, e) =>
            {
                int value;
                _settings.TtsTimeoutSeconds = int.TryParse((timeout.Text ?? "").Trim(), out value) ? value : 60;
            };
            timeout.LostFocus += (s, e) =>
            {
                if (_settings.TtsTimeoutSeconds < 5) _settings.TtsTimeoutSeconds = 5;
                if (_settings.TtsTimeoutSeconds > 600) _settings.TtsTimeoutSeconds = 600;
                timeout.Text = _settings.TtsTimeoutSeconds.ToString();
                sync();
            };

            browse.MouseLeftButtonUp += (s, e) =>
            {
                var dialog = new OpenFileDialog
                {
                    Title = "选择 TTS 程序",
                    Filter = "程序 (*.exe;*.cmd;*.bat)|*.exe;*.cmd;*.bat|所有文件 (*.*)|*.*"
                };

                if (!DialogHost.PickFile(dialog, this)) return;

                command.Text = dialog.FileName;
                _settings.TtsCommand = dialog.FileName;
                sync();
            };

            return new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = stack
            };
        }

        private async Task TestTtsAsync(TextBlock hint)
        {
            if (hint == null) return;

            hint.Foreground = UiKit.Muted;
            hint.Text = "正在合成…";

            try
            {
                WordBookStore.SaveSettings(_settings);
                _speech.Attach(_settings);

                var subject = _settings.GetActiveSubject();
                var chinese = (subject.Language ?? "").StartsWith("zh", StringComparison.OrdinalIgnoreCase);
                var voice = chinese ? _settings.VoiceChinese : _settings.VoiceEnglish;

                await _speech.SpeakAsync(chinese ? "你好，这是听写助手的测试朗读。" : "Hello, this is a test.",
                    voice, _settings.Rate, _settings.Volume, CancellationToken.None);

                hint.Foreground = UiKit.Success;
                hint.Text = "朗读完成（" + _speech.EngineLabel + "）";
            }
            catch (Exception ex)
            {
                hint.Foreground = UiKit.Danger;
                hint.Text = "失败：" + ex.Message;
            }
        }

        private void ExportTtsProfile(TextBlock hint)
        {
            var dialog = new SaveFileDialog
            {
                Title = "导出 TTS 配置",
                Filter = "TTS 配置 (*.json)|*.json",
                FileName = "tts-profile.json",
                DefaultExt = ".json",
                AddExtension = true
            };

            if (!DialogHost.PickSave(dialog, this)) return;

            try
            {
                var json = JsonSerializer.Serialize(TtsProfile.From(_settings),
                    new JsonSerializerOptions { WriteIndented = true });

                File.WriteAllText(dialog.FileName, json);

                if (hint != null)
                {
                    hint.Foreground = UiKit.Success;
                    hint.Text = "已导出";
                }
            }
            catch (Exception ex)
            {
                if (hint != null)
                {
                    hint.Foreground = UiKit.Danger;
                    hint.Text = "导出失败：" + ex.Message;
                }
            }
        }

        private void ImportTtsProfile(TextBlock hint)
        {
            var dialog = new OpenFileDialog
            {
                Title = "导入 TTS 配置",
                Filter = "TTS 配置 (*.json)|*.json|所有文件 (*.*)|*.*"
            };

            if (!DialogHost.PickFile(dialog, this)) return;

            try
            {
                var json = File.ReadAllText(dialog.FileName);
                var profile = JsonSerializer.Deserialize<TtsProfile>(json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                if (profile == null) throw new InvalidOperationException("文件内容不是有效的 TTS 配置");

                profile.ApplyTo(_settings);
                WordBookStore.SaveSettings(_settings);
                _speech.Attach(_settings);

                // 重新打开一次，让所有输入框显示导入后的值
                _sheet.Close();
                OpenTtsSheet();
            }
            catch (Exception ex)
            {
                if (hint != null)
                {
                    hint.Foreground = UiKit.Danger;
                    hint.Text = "导入失败：" + ex.Message;
                }
            }
        }

        #endregion

        private void OnVoiceChanged()
        {
            if (_suppressEvents) return;

            var voice = _cmbVoice.SelectedItem as VoiceInfo;
            if (voice == null) return;

            _cmbVoice.ToolTip = voice.Description;

            var subject = _settings.GetActiveSubject();
            if ((subject.Language ?? "").StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                _settings.VoiceChinese = voice.Description;
            else
                _settings.VoiceEnglish = voice.Description;

            WordBookStore.SaveSettings(_settings);
        }

        #endregion
    }
}
