using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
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

        // 学科
        private PillButton _btnEnglish;
        private PillButton _btnChinese;

        // 词库
        private TextBlock _sourceInfo;

        // 卡片
        private TextBlock _cardMain;
        private TextBlock _cardSub;
        private TextBlock _cardProgress;

        // 控制
        private PillButton _btnPlay;
        private PillButton _btnStop;
        private PillButton _btnRepeat;
        private PillButton _btnPrevious;
        private PillButton _btnNext;

        // 选项
        private CheckBox _chkRandom;
        private CheckBox _chkShowText;
        private CheckBox _chkAuto;
        private ComboBox _cmbRepeat;
        private ComboBox _cmbInterval;
        private ComboBox _cmbPrompt;
        private ComboBox _cmbVoice;
        private Slider _sldRate;
        private TextBlock _rateText;

        private TextBlock _status;

        // 运行时状态
        private readonly DispatcherTimer _advanceTimer;
        private CancellationTokenSource _speakCts;
        private int _playId;
        private bool _playing;
        private bool _completed;
        private bool _suppressEvents;

        public DictationPanel(DictationSettings settings, SpeechService speech)
        {
            _settings = settings ?? new DictationSettings();
            _speech = speech ?? new SpeechService();

            _advanceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _advanceTimer.Tick += OnAdvanceTick;

            Width = 496;
            Background = Brushes.Transparent;
            FontFamily = UiKit.UiFont;
            SnapsToDevicePixels = true;

            Content = BuildLayout();

            ApplySettingsToWidgets();
            ReloadBook(false);
            UpdatePlayButtons();
            Status("提示：关闭「显示文字」即只朗读、不显示答案，适合盲听。");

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

            // ── 词库信息 ────────────────────────────────
            var sourceRow = new DockPanel { Margin = new Thickness(0, 9, 0, 0), LastChildFill = true };

            var sourceButtons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            sourceButtons.Children.Add(new PillButton("选择词库…", ChooseBookFile, PillStyle.Default, 12));
            sourceButtons.Children.Add(new PillButton("重新载入", () => ReloadBook(true), PillStyle.Default, 12));
            DockPanel.SetDock(sourceButtons, Dock.Right);
            sourceRow.Children.Add(sourceButtons);

            _sourceInfo = UiKit.Label("", 11.5, UiKit.Muted);
            _sourceInfo.TextTrimming = TextTrimming.CharacterEllipsis;
            _sourceInfo.VerticalAlignment = VerticalAlignment.Center;
            sourceRow.Children.Add(_sourceInfo);

            root.Children.Add(sourceRow);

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

            // ── 选项 ────────────────────────────────────
            var optionRow = new WrapPanel { Margin = new Thickness(0, 11, 0, 0), Orientation = Orientation.Horizontal };

            _chkRandom = UiKit.Check("随机顺序", _settings.RandomOrder, OnRandomChanged);
            _chkShowText = UiKit.Check("显示文字", _settings.ShowText, OnShowTextChanged);
            _chkAuto = UiKit.Check("自动下一个", _settings.AutoAdvance, OnAutoChanged);
            _chkRandom.Margin = new Thickness(0, 0, 12, 0);
            _chkShowText.Margin = new Thickness(0, 0, 12, 0);
            _chkAuto.Margin = new Thickness(0, 0, 12, 0);

            optionRow.Children.Add(_chkRandom);
            optionRow.Children.Add(_chkShowText);
            optionRow.Children.Add(_chkAuto);
            root.Children.Add(optionRow);

            // ── 重复 / 间隔 / 报读 / 语速 ────────────────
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
            timingRow.Children.Add(_cmbInterval);

            root.Children.Add(timingRow);

            var promptRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0), Orientation = Orientation.Horizontal };

            var promptLabel = UiKit.Label("报读", 12, UiKit.Muted);
            promptLabel.Margin = new Thickness(0, 0, 6, 0);
            promptRow.Children.Add(promptLabel);

            _cmbPrompt = UiKit.Combo(96, OnPromptChanged);
            promptRow.Children.Add(_cmbPrompt);

            var rateLabel = UiKit.Label("语速", 12, UiKit.Muted);
            rateLabel.Margin = new Thickness(4, 0, 6, 0);
            promptRow.Children.Add(rateLabel);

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
            promptRow.Children.Add(_sldRate);

            _rateText = UiKit.Label("0", 12, UiKit.Muted);
            _rateText.Width = 26;
            promptRow.Children.Add(_rateText);

            root.Children.Add(promptRow);

            // ── 语音 ────────────────────────────────────
            var voiceRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0), Orientation = Orientation.Horizontal };

            var voiceLabel = UiKit.Label("语音", 12, UiKit.Muted);
            voiceLabel.Margin = new Thickness(0, 0, 6, 0);
            voiceRow.Children.Add(voiceLabel);
            _cmbVoice = UiKit.Combo(322, OnVoiceChanged);
            voiceRow.Children.Add(_cmbVoice);
            voiceRow.Children.Add(new PillButton("试听", TryListen, PillStyle.Default, 12));

            root.Children.Add(voiceRow);

            // ── 导入 ────────────────────────────────────
            var importRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            importRow.Children.Add(new PillButton("从 docx / txt 导入…", ImportDocuments, PillStyle.Default, 12));
            importRow.Children.Add(new PillButton("打开词库文件夹", OpenWordsFolder, PillStyle.Default, 12));
            root.Children.Add(importRow);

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
            _ = InitializeSpeechAsync();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            StopPlayback();
        }

        private async Task InitializeSpeechAsync()
        {
            SetVoicePlaceholder("正在加载语音…");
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
        }

        private void ApplySettingsToWidgets()
        {
            _suppressEvents = true;
            try
            {
                _chkRandom.IsChecked = _settings.RandomOrder;
                _chkShowText.IsChecked = _settings.ShowText;
                _chkAuto.IsChecked = _settings.AutoAdvance;

                _cmbRepeat.Items.Clear();
                foreach (var value in RepeatOptions) _cmbRepeat.Items.Add(value + " 遍");
                int repeatIndex = Array.IndexOf(RepeatOptions, _settings.RepeatCount);
                if (repeatIndex < 0)
                {
                    repeatIndex = 0;
                    _settings.RepeatCount = RepeatOptions[0];
                }
                _cmbRepeat.SelectedIndex = repeatIndex;

                _cmbInterval.Items.Clear();
                foreach (var value in IntervalOptions) _cmbInterval.Items.Add(value + " 秒");
                int intervalIndex = Array.IndexOf(IntervalOptions, _settings.IntervalSeconds);
                if (intervalIndex < 0)
                {
                    intervalIndex = 2;
                    _settings.IntervalSeconds = IntervalOptions[2];
                }
                _cmbInterval.SelectedIndex = intervalIndex;

                _cmbPrompt.Items.Clear();
                _cmbPrompt.Items.Add("原文");
                _cmbPrompt.Items.Add("释义");
                _cmbPrompt.SelectedIndex = string.Equals(_settings.PromptMode, "translation", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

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
            var voices = _speech.GetVoices();
            var subject = _settings.GetActiveSubject();
            bool wantChinese = (subject.Language ?? "").StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            string want = wantChinese ? "zh" : "en";
            string saved = wantChinese ? _settings.VoiceChinese : _settings.VoiceEnglish;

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

        #region 词库

        private void ReloadBook(bool announce)
        {
            StopPlayback();

            var subject = _settings.GetActiveSubject();
            var path = WordBookStore.ResolvePath(subject.SourcePath);

            string error;
            var items = WordBookStore.LoadItems(path, out error);

            _items.Clear();
            _items.AddRange(items);
            _engine.Load(_items, _settings.RandomOrder);
            _completed = false;

            UpdateSourceInfo(subject, path, error);
            RenderCard(null);
            UpdatePlayButtons();

            if (announce)
                Status(error ?? string.Format("已载入 {0} 条词条", _items.Count), error != null);
        }

        private void UpdateSourceInfo(SubjectSetting subject, string path, string error)
        {
            var fileName = string.IsNullOrEmpty(path) ? "（未设置）" : Path.GetFileName(path);
            _sourceInfo.Text = error == null
                ? string.Format("词库：{0}  ·  {1} 条", fileName, _items.Count)
                : "词库：" + fileName + "  ·  " + error;
            _sourceInfo.Foreground = error == null ? UiKit.Muted : UiKit.Danger;
            _sourceInfo.ToolTip = path;
        }

        private void SwitchSubject(string key)
        {
            if (string.Equals(_settings.ActiveSubject, key, StringComparison.OrdinalIgnoreCase)) return;

            StopPlayback();
            _settings.ActiveSubject = key;
            WordBookStore.SaveSettings(_settings);

            _btnEnglish.SetActive(key == "english");
            _btnChinese.SetActive(key == "chinese");

            RefreshVoices();
            ReloadBook(false);
            Status("已切换到" + _settings.GetActiveSubject().DisplayName + "听写");
        }

        private void ChooseBookFile()
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择词库 json 文件",
                Filter = "词库文件 (*.json)|*.json|所有文件 (*.*)|*.*",
                CheckFileExists = true
            };

            if (dialog.ShowDialog() != true) return;

            var subject = _settings.GetActiveSubject();
            subject.SourcePath = WordBookStore.ToStorablePath(dialog.FileName);
            WordBookStore.SaveSettings(_settings);
            ReloadBook(true);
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

        private void ImportDocuments()
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择要导入的词表（每行一条，如：apple 苹果）",
                Filter = "词表文件 (*.docx;*.txt)|*.docx;*.txt|Word 文档 (*.docx)|*.docx|文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
                Multiselect = true,
                CheckFileExists = true
            };

            if (dialog.ShowDialog() != true) return;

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
            var path = WordBookStore.ResolvePath(subject.SourcePath);
            try
            {
                WordBookStore.SaveItems(path, subject.DisplayName + "词库", _settings.ActiveSubject, subject.Language, _items);
            }
            catch (Exception ex)
            {
                Status("写入词库失败：" + ex.Message, true);
                return;
            }

            _engine.Load(_items, _settings.RandomOrder);
            _completed = false;
            UpdateSourceInfo(subject, path, null);
            RenderCard(null);
            UpdatePlayButtons();

            Status(string.Format("导入完成：新增 {0} 条，重复 {1} 条，跳过 {2} 行", added.Count, duplicate, skipped));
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
            var text = entry.GetSpeakText(_settings.PromptMode);
            if (string.IsNullOrWhiteSpace(text))
                throw new InvalidOperationException("该词条没有可朗读的内容");

            var voice = TextLineParser.ContainsChinese(text) ? _settings.VoiceChinese : _settings.VoiceEnglish;
            int repeat = Math.Max(1, _settings.RepeatCount);

            for (int i = 0; i < repeat; i++)
            {
                if (i > 0) await Task.Delay(700, ct);
                await _speech.SpeakAsync(text, voice, _settings.Rate, _settings.Volume, ct);

                if (!string.IsNullOrEmpty(_speech.LastWarning))
                    Status(_speech.LastWarning, true);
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
            Status(string.Format("本轮听写完成，共 {0} 条", _engine.Count));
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

            if (_settings.ShowText)
            {
                _cardMain.FontSize = FitFontSize(entry.Text);
                _cardMain.Foreground = UiKit.TextBrush;
                _cardMain.Text = entry.Text;
                _cardSub.Text = entry.GetSubtitle();
            }
            else
            {
                _cardMain.FontSize = 26;
                _cardMain.Foreground = UiKit.Faint;
                _cardMain.Text = "• • •";
                _cardSub.Text = "";
            }
        }

        private static double FitFontSize(string text)
        {
            int length = (text ?? "").Length;
            if (length <= 8) return 34;
            if (length <= 14) return 28;
            if (length <= 24) return 22;
            return 18;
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

        private void OnShowTextChanged(bool value)
        {
            if (_suppressEvents) return;
            _settings.ShowText = value;
            WordBookStore.SaveSettings(_settings);
            RenderCard(_engine.Current);
        }

        private void OnAutoChanged(bool value)
        {
            if (_suppressEvents) return;
            _settings.AutoAdvance = value;
            WordBookStore.SaveSettings(_settings);
            if (!value) _advanceTimer.Stop();
            Status(value ? "读完自动跳到下一个" : "读完停住，手动点「下一个」");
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
            _settings.PromptMode = _cmbPrompt.SelectedIndex == 1 ? "translation" : "text";
            WordBookStore.SaveSettings(_settings);
            Status(_settings.PromptMode == "translation" ? "报读释义（听中文写英文）" : "报读原文");
        }

        private void OnRateChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_suppressEvents) return;
            _settings.Rate = (int)Math.Round(e.NewValue);
            if (_rateText != null) _rateText.Text = _settings.Rate.ToString();
            WordBookStore.SaveSettings(_settings);
        }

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
