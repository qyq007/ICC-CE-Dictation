using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using IccCeDictation.Models;
using IccCeDictation.Services;
using IccCeDictation.Views;

namespace UiSmoke
{
    /// <summary>
    /// 冒烟测试：
    ///   1) 验证 SAPI 语音能枚举、能真的朗读（COM 互操作路径）
    ///   2) 把听写面板渲染成 PNG，肉眼核对布局
    /// 运行：dotnet run --project tests/UiSmoke
    /// </summary>
    internal static class Program
    {
        private static int _pass;
        private static int _fail;

        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;

            if (args.Length > 0 && args[0] == "--diag")
            {
                DiagnoseRaw();
                return 0;
            }

            var outDir = args.Length > 0 ? args[0] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "shots");
            Directory.CreateDirectory(outDir);

            var root = Path.Combine(Path.GetTempPath(), "icc-dictation-ui-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            WordBookStore.Initialize(root);
            WordBookStore.EnsureSampleBooks();

            var speech = new SpeechService();
            TestSpeech(speech);

            var settings = WordBookStore.LoadSettings();

            // 打开面板不能自己出声（旧版在这里会自动试读一个词）
            CheckNoAutoPlay(settings);

            // 输入框的光标/占位文字位置
            CheckInputCaret();

            // 1) 初始态
            RenderPanel(settings, speech, Path.Combine(outDir, "panel-1-initial.png"), null, null);

            // 2) 英语 + 文字+释义 + 当前词
            settings.ActiveSubject = "english";
            settings.DisplayMode = DisplayModes.TextTranslation;
            RenderPanel(settings, speech, Path.Combine(outDir, "panel-2-english-text.png"), 4, null, DisplayModes.TextTranslation);

            // 3) 语文 + 不显示文字
            settings.ActiveSubject = "chinese";
            settings.DisplayMode = DisplayModes.Hidden;
            RenderPanel(settings, speech, Path.Combine(outDir, "panel-3-chinese-hidden.png"), 2, null, DisplayModes.Hidden);

            // 4) 源模式：本地目录源 + 词库内嵌设置
            var sourceRoot = BuildLocalSource(root);
            settings.ActiveSubject = "english";
            settings.DisplayMode = DisplayModes.Text;
            settings.Sources.Add(new WordBookSource
            {
                Id = "smoke-local",
                Name = "学校共享词库",
                Url = sourceRoot,
                Enabled = true
            });
            settings.English.SourceId = "smoke-local";
            settings.English.BookId = "en-8a-u1";
            RenderPanel(settings, speech, Path.Combine(outDir, "panel-4-source.png"), 1, sourceRoot);

            // 5) 真实异步流程：走面板自己的 LoadSourceAsync（含 Dispatcher 泵）
            TestSourceFlow(settings, speech, Path.Combine(outDir, "panel-5-source-flow.png"));

            // 6) 源管理窗口
            RenderSourceManager(settings, Path.Combine(outDir, "source-manager.png"));

            // 7) 选词库的目录树
            RenderBookPicker(Path.Combine(outDir, "book-picker.png"));

            // 7.5) 源管理 / 选词库改成面板内抽屉：不再新开窗口，宿主压不到
            TestSheetRouting(settings, speech, outDir);

            // 7.6) 外部 TTS：真的去跑命令行，错误要能原样报出来
            TestExternalTts(settings, speech);

            // 8) 大屏：跟读 / 准备两种模式
            RenderBigScreen(settings, speech, outDir);

            Console.WriteLine();
            Console.WriteLine("图片输出目录：" + outDir);
            Console.WriteLine("通过 " + _pass + " 项，失败 " + _fail + " 项");

            try { Directory.Delete(root, true); } catch (Exception) { }
            return 0;
        }

        /// <summary>绕过封装，直接看 SAPI 的 RunningState 曲线，确认异步朗读的实际时序。</summary>
        private static void DiagnoseRaw()
        {
            var type = Type.GetTypeFromProgID("SAPI.SpVoice");
            dynamic voice = Activator.CreateInstance(type);

            foreach (var text in new[] { "听写测试", "This is a dictation test" })
            {
                Console.WriteLine("--- \"" + text + "\" ---");
                voice.Speak(text, 3);

                var sw = Stopwatch.StartNew();
                var trace = new List<string>();
                int last = -1;
                while (sw.ElapsedMilliseconds < 2500)
                {
                    int state;
                    try { state = Convert.ToInt32(voice.Status.RunningState); }
                    catch (Exception ex) { Console.WriteLine("  RunningState 读取失败：" + ex.Message); return; }

                    if (state != last)
                    {
                        trace.Add(sw.ElapsedMilliseconds + "ms:" + state);
                        last = state;
                    }

                    if (sw.ElapsedMilliseconds > 300 && state == 1) break;
                    Thread.Sleep(25);
                }

                Console.WriteLine("  " + string.Join("  ", trace));
            }
        }

        private static void TestSpeech(SpeechService speech)
        {
            Console.WriteLine("== 语音引擎 ==");
            var watch = Stopwatch.StartNew();
            speech.EnsureInitialized();
            watch.Stop();

            Console.WriteLine("  IsReady = " + speech.IsReady + "（初始化 " + watch.ElapsedMilliseconds + " ms）");
            if (!speech.IsReady)
            {
                Console.WriteLine("  LastError = " + speech.LastError);
                return;
            }

            var voices = speech.GetVoices();
            Console.WriteLine("  语音数量 = " + voices.Count);
            foreach (var voice in voices)
            {
                Console.WriteLine("    [" + (voice.Language.Length == 0 ? "?" : voice.Language) + "] " + voice.Description);
            }

            foreach (var text in new[] { "听写测试", "dictation test" })
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    speech.SpeakAsync(text, "", 0, 100, cts.Token).GetAwaiter().GetResult();
                    sw.Stop();
                    Console.WriteLine("  朗读 \"" + text + "\" 用时 " + sw.ElapsedMilliseconds + " ms"
                        + (string.IsNullOrEmpty(speech.LastWarning) ? "" : "（提示：" + speech.LastWarning + "）"));
                }
                catch (Exception ex)
                {
                    Console.WriteLine("  朗读 \"" + text + "\" 失败：" + ex.Message);
                }
            }
        }

        /// <summary>造一个本地目录源（带 版本/年级 子目录），用来验证源模式的面板显示。</summary>
        private static string BuildLocalSource(string root)
        {
            var sourceRoot = Path.Combine(root, "shared-source");
            var books = Path.Combine(sourceRoot, "books", "人教版", "八年级");
            Directory.CreateDirectory(books);

            File.WriteAllText(Path.Combine(books, "unit1.json"), @"{
  ""name"": ""八年级上册 Unit 1"",
  ""subject"": ""english"",
  ""language"": ""en-US"",
  ""settings"": { ""promptMode"": ""spell"", ""displayMode"": ""text-translation"", ""repeatCount"": 2 },
  ""items"": [
    { ""text"": ""anyone"", ""translation"": ""任何人"" },
    { ""text"": ""wonderful"", ""translation"": ""精彩的"" },
    { ""text"": ""umbrella"", ""translation"": ""雨伞"" }
  ]
}", new System.Text.UTF8Encoding(false));

            File.WriteAllText(Path.Combine(sourceRoot, "index.json"), @"{
  ""name"": ""学校共享词库"",
  ""settings"": { ""rate"": 3, ""intervalSeconds"": 2 },
  ""books"": [
    { ""id"": ""en-8a-u1"", ""name"": ""八年级上册 Unit 1"", ""subject"": ""english"", ""count"": 3,
      ""group"": ""人教版/八年级"", ""url"": ""books/人教版/八年级/unit1.json"" },
    { ""id"": ""zh-7a-1"", ""name"": ""七年级上册 第一单元"", ""subject"": ""chinese"", ""count"": 20,
      ""group"": ""人教版/七年级"", ""url"": ""books/人教版/八年级/unit1.json"" }
  ]
}", new System.Text.UTF8Encoding(false));

            return sourceRoot;
        }

        /// <summary>
        /// 真实跑一遍面板的异步载入：LoadSourceAsync → 拉索引 → 填词库下拉 → 载入词库。
        /// 用 DispatcherFrame 泵消息，验证 async/await 与 UI 更新在无宿主环境下也能正常完成。
        /// </summary>
        private static void TestSourceFlow(DictationSettings settings, SpeechService speech, string shotPath)
        {
            settings.English.SourceId = "smoke-local";
            settings.English.BookId = "en-8a-u1";
            settings.ActiveSubject = "english";

            // 只在这一次异步流程里装 Dispatcher 同步上下文：
            // 装了之后 await 的续体会回到这条 STA 线程，PushFrame 才能把 UI 更新跑完。
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

            var panel = new DictationPanel(settings, speech);
            Invoke(panel, "RefreshVoices");

            var source = WordBookStore.FindSource(settings, "smoke-local");
            if (source == null)
            {
                Console.WriteLine("  [warn] 异步流程：找不到测试源");
                return;
            }

            Task task = InvokeTask(panel, "LoadSourceAsync", source, false, true);
            Pump(task);

            SynchronizationContext.SetSynchronizationContext(previous);

            var items = (List<WordEntry>)GetField(panel, "_items");
            var books = (List<BookRef>)GetField(panel, "_bookRefs");
            var path = (FrameworkElement)GetField(panel, "_bookPath");
            var status = (TextBlock)GetField(panel, "_status");
            var info = (TextBlock)GetField(panel, "_sourceInfo");

            Console.WriteLine("  [流程] 词条 " + (items == null ? -1 : items.Count)
                + "，词库 " + (books == null ? -1 : books.Count)
                + "，当前「" + (path == null ? "" : Convert.ToString(path.ToolTip)) + "」"
                + "，信息栏「" + (info == null ? "" : info.Text) + "」");
            Console.WriteLine("  [流程] 状态：" + (status == null ? "" : status.Text));

            // 源预设（rate 3 / 间隔 2）+ 词库设置（拼读、文字+释义、2 遍）应该都套上
            Check("源预设语速生效", 3, settings.Rate);
            Check("源预设间隔生效", 2, settings.IntervalSeconds);
            Check("词库设置覆盖报读", "spell", settings.PromptMode);
            Check("词库设置覆盖显示", "text-translation", settings.DisplayMode);
            Check("词库设置遍数", 2, settings.RepeatCount);

            var engine = (DictationEngine)GetField(panel, "_engine");
            if (engine != null)
            {
                engine.MoveNext();
                Invoke(panel, "RenderCard", engine.Current);
            }

            var host = new Border { Background = Brushes.White, Child = panel, Width = 496 };
            host.Measure(new Size(496, double.PositiveInfinity));
            host.Arrange(new Rect(0, 0, 496, host.DesiredSize.Height));
            host.UpdateLayout();

            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(host.ActualWidth),
                (int)Math.Ceiling(host.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(host);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(shotPath))
                encoder.Save(stream);

            Console.WriteLine("  已输出 " + Path.GetFileName(shotPath));
        }

        /// <summary>
        /// 验证「打开面板不会自己开始朗读」。
        /// 语音只有两个入口：PlayCurrent（点开始/重读/上下一个）和 TryListen（点试听），
        /// 都是按钮回调。把面板放进真窗口触发 Loaded，泵 2.5 秒后检查播放状态与卡片：
        /// 状态没变就说明构造 + 载入词库这条链路上没有任何自动发声。
        /// </summary>
        private static void CheckNoAutoPlay(DictationSettings settings)
        {
            Console.WriteLine("-- 打开面板是否会自动朗读 --");

            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

            var speech = new SpeechService();
            var panel = new DictationPanel(settings, speech);
            var window = new Window
            {
                Width = 560,
                Height = 760,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                Left = -2400,
                Top = -2400,
                Content = panel
            };

            try
            {
                window.Show();
                Pump(TimeSpan.FromMilliseconds(2500));

                var playing = (bool)GetField(panel, "_playing");
                var status = ((TextBlock)GetField(panel, "_status")).Text ?? "";
                var card = ((TextBlock)GetField(panel, "_cardMain")).Text ?? "";

                Check("打开面板不自动播放", false, playing);
                Check("状态栏没有「正在朗读」", false, status.Contains("正在朗读"));
                Check("卡片停在准备状态", true, card == "准备就绪" || card == "词库为空");
                Check("面板载入后语音可用", true, speech.IsReady);

                var combo = (ComboBox)GetField(panel, "_cmbSource");
                var names = new List<string>();
                foreach (var item in combo.Items)
                {
                    var source = item as WordBookSource;
                    if (source != null) names.Add(source.Name);
                }
                Check("源下拉含官方快速访问", true, names.Contains("官方源 · 快速访问"));
                Check("源下拉含官方慢速访问", true, names.Contains("官方源 · 慢速访问"));
            }
            finally
            {
                window.Close();
                speech.Dispose();
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }

        private static void Check(string name, object expected, object actual)
        {
            bool ok = Equals(expected, actual);
            Console.WriteLine((ok ? "  [ok] " : "  [FAIL] ") + name + " = " + actual
                + (ok ? "" : "（期望 " + expected + "）"));
            if (ok) _pass++; else _fail++;
        }

        /// <summary>泵 Dispatcher 指定时长，让 Loaded / await 续体跑完。</summary>
        private static void Pump(TimeSpan duration)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = duration };
            timer.Tick += delegate
            {
                timer.Stop();
                frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        /// <summary>在当前线程泵 Dispatcher，直到 Task 完成。</summary>
        private static void Pump(Task task)
        {
            if (task == null) return;

            var frame = new DispatcherFrame();
            task.ContinueWith(delegate
            {
                frame.Continue = false;
            }, TaskScheduler.FromCurrentSynchronizationContext());

            Dispatcher.PushFrame(frame);

            if (task.IsFaulted && task.Exception != null)
                Console.WriteLine("  [warn] 异步任务异常：" + task.Exception.GetBaseException().Message);
        }

        private static Task InvokeTask(object target, string method, params object[] arguments)
        {
            var info = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (info == null)
            {
                Console.WriteLine("  [warn] 找不到方法 " + method);
                return null;
            }

            try
            {
                return info.Invoke(target, arguments) as Task;
            }
            catch (Exception ex)
            {
                Console.WriteLine("  [warn] 调用 " + method + " 失败：" + (ex.InnerException ?? ex).Message);
                return null;
            }
        }

        /// <summary>
        /// 外部 TTS 真的会去跑命令行：这里用一个必然失败的命令，确认
        /// ① 走的是外部程序而不是 SAPI；② 退出码 / 错误信息能原样带回给老师。
        /// </summary>
        private static void TestExternalTts(DictationSettings settings, SpeechService speech)
        {
            var engine = settings.TtsEngine;
            var command = settings.TtsCommand;
            var arguments = settings.TtsArguments;
            var ext = settings.TtsOutputExt;
            var timeout = settings.TtsTimeoutSeconds;

            try
            {
                settings.TtsEngine = TtsEngines.External;
                settings.TtsCommand = "cmd.exe";
                settings.TtsArguments = "/c exit 3";
                settings.TtsOutputExt = "wav";
                settings.TtsTimeoutSeconds = 15;
                speech.Attach(settings);

                Check("引擎标签显示外部程序", true, speech.EngineLabel.Contains("cmd.exe"));

                string message = null;
                try
                {
                    speech.SpeakAsync("hello", "", 0, 100, CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    message = ex.Message;
                }

                Check("外部程序非零退出码会报错", true,
                    message != null && message.Contains("退出码 3"));
            }
            finally
            {
                settings.TtsEngine = engine;
                settings.TtsCommand = command;
                settings.TtsArguments = arguments;
                settings.TtsOutputExt = ext;
                settings.TtsTimeoutSeconds = timeout;
                speech.Attach(settings);
            }
        }

        /// <summary>
        /// 源管理 / 选词库现在是面板内的抽屉（PanelSheet），不是顶层窗口。
        /// 这条用例确认：点按钮后抽屉在面板里展开、内容是那一块界面、关掉能收起，
        /// 以及内嵌模式的「完成」事件能把选择结果带回来。
        /// </summary>
        private static void TestSheetRouting(DictationSettings settings, SpeechService speech, string outDir)
        {
            try
            {
                var panel = new DictationPanel(settings, speech);
                var host = new Border { Width = 496, Child = panel, Background = Brushes.White };

                host.Measure(new Size(496, 620));
                host.Arrange(new Rect(0, 0, 496, 620));
                host.UpdateLayout();

                var sheet = GetField(panel, "_sheet") as PanelSheet;
                Check("面板里有内嵌抽屉", true, sheet != null);
                if (sheet == null) return;

                Invoke(panel, "ManageSources");
                host.UpdateLayout();

                Check("源管理在面板内打开", true, sheet.IsOpen);
                Check("抽屉里是源管理界面", true, FindDescendant<ListBox>(sheet) != null);
                Check("面板没有被禁用（同窗口不需要模态）", true, panel.IsEnabled);

                RenderElement(host, 496, 620, Path.Combine(outDir, "panel-6-sources.png"));

                sheet.Close();
                Check("源管理关闭后抽屉收起", false, sheet.IsOpen);

                // 往面板里塞几本词库，再点「当前词库」
                var books = new List<BookRef>
                {
                    new BookRef { Id = "人教版/八年级/unit1", Name = "八年级英语 Unit 1", Group = "人教版/八年级", Count = 22, Subject = "english" },
                    new BookRef { Id = "人教版/八年级/unit2", Name = "八年级英语 Unit 2", Group = "人教版/八年级", Count = 8, Subject = "english" },
                    new BookRef { Id = "人教版/七年级/unit1", Name = "七年级英语 Unit 1", Group = "人教版/七年级", Count = 12, Subject = "english" }
                };

                var bookRefs = GetField(panel, "_bookRefs") as List<BookRef>;
                if (bookRefs != null)
                {
                    bookRefs.Clear();
                    bookRefs.AddRange(books);
                }

                Invoke(panel, "ChooseBook");
                host.UpdateLayout();

                Check("选词库在面板内打开", true, sheet.IsOpen);
                Check("抽屉里是目录树", true, FindDescendant<TreeView>(sheet) != null);

                RenderElement(host, 496, 620, Path.Combine(outDir, "panel-7-book-picker.png"));

                sheet.Close();
                Check("选词库关闭后抽屉收起", false, sheet.IsOpen);

                // TTS 引擎抽屉：外部程序那一套配置（路径 / 参数模板 / 格式 / 超时 / 导入导出）
                settings.TtsEngine = TtsEngines.External;
                settings.TtsCommand = "edge-tts";
                settings.TtsArguments = "--voice {voice} --text {text} --write-media {out}";

                Invoke(panel, "OpenTtsSheet");
                host.UpdateLayout();

                Check("TTS 引擎在面板内打开", true, sheet.IsOpen);
                Check("抽屉里有程序输入框", true, FindDescendant<TextBox>(sheet) != null);
                Check("抽屉里有引擎下拉", true, FindDescendant<ComboBox>(sheet) != null);

                RenderElement(host, 496, 620, Path.Combine(outDir, "panel-9-tts.png"));

                sheet.Close();
                Check("TTS 抽屉关闭后收起", false, sheet.IsOpen);

                settings.TtsEngine = TtsEngines.System;
                settings.TtsCommand = "";

                // 内嵌模式的结果回传：选中 → true，取消 → false
                var picker = new BookPickerWindow(books, books[1]);
                picker.Embed();

                bool? result = null;
                picker.Finished += (s, ok) => result = ok;

                var content = picker.DetachContent();
                var box = new Border { Width = 464, Child = content };
                box.Measure(new Size(464, 520));
                box.Arrange(new Rect(0, 0, 464, 520));
                box.UpdateLayout();

                Invoke(picker, "Accept");
                Check("内嵌模式选中后回传 true", true, result);
                Check("内嵌模式带回选中的词库", books[1], picker.Selected);

                var cancelled = new BookPickerWindow(books, books[0]);
                cancelled.Embed();
                bool? cancelledResult = null;
                cancelled.Finished += (s, ok) => cancelledResult = ok;
                cancelled.Finish(false);
                Check("内嵌模式取消回传 false", false, cancelledResult);

                var manager = new SourceManagerWindow(settings);
                manager.Embed();
                bool? managerResult = null;
                manager.Finished += (s, ok) => managerResult = ok;
                manager.Finish();
                Check("内嵌模式源管理关闭回传 false", false, managerResult);

                // 「添加源」：编辑表单是列表页之后的第二页，不能把高度撑爆、把按钮顶出面板
                var addManager = new SourceManagerWindow(settings);
                addManager.Embed();

                var addHost = new Border
                {
                    Width = 464,
                    Height = 520,
                    Background = Brushes.White,
                    Child = addManager.DetachContent()
                };

                addHost.Measure(new Size(464, 520));
                addHost.Arrange(new Rect(0, 0, 464, 520));
                addHost.UpdateLayout();

                Invoke(addManager, "BeginAdd");
                addHost.UpdateLayout();

                var editPage = GetField(addManager, "_editPage") as FrameworkElement;
                var listPage = GetField(addManager, "_listPage") as FrameworkElement;

                Check("点「添加源」切到编辑表单", true, editPage != null && editPage.Visibility == Visibility.Visible);
                Check("列表页同时收起（高度不叠加）", true, listPage != null && listPage.Visibility == Visibility.Collapsed);

                var saveButton = FindButton(addHost, "保存");
                Check("「保存」按钮找得到", true, saveButton != null);

                if (saveButton != null)
                {
                    var topLeft = saveButton.TranslatePoint(new Point(0, 0), addHost);
                    bool inView = topLeft.Y >= 0 && topLeft.Y + saveButton.ActualHeight <= addHost.ActualHeight + 0.5;
                    Check("「保存」按钮在可视区内", true, inView);
                    Console.WriteLine("    保存按钮 y = " + topLeft.Y.ToString("0") + "，抽屉高 " + addHost.ActualHeight.ToString("0"));
                }

                RenderElement(addHost, 464, 520, Path.Combine(outDir, "panel-8-add-source.png"));
            }
            catch (Exception ex)
            {
                Console.WriteLine("  [warn] 抽屉用例失败：" + ex.Message);
            }
        }

        /// <summary>把已有控件渲染成 PNG（控件已经量好尺寸时用）。</summary>
        private static void RenderElement(FrameworkElement element, int width, int height, string path)
        {
            element.UpdateLayout();

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(element);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(path))
                encoder.Save(stream);

            Console.WriteLine("  已输出 " + Path.GetFileName(path) + "  " + width + "x" + height);
        }

        /// <summary>按文字找插件自绘的胶囊按钮（PillButton 是 Border + TextBlock）。</summary>
        private static FrameworkElement FindButton(DependencyObject root, string text)
        {
            if (root == null) return null;

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);

                if (child.GetType().Name == "PillButton")
                {
                    var prop = child.GetType().GetProperty("Text");
                    if (prop != null && Equals(prop.GetValue(child, null), text))
                        return child as FrameworkElement;
                }

                var nested = FindButton(child, text);
                if (nested != null) return nested;
            }

            return null;
        }

        /// <summary>
        /// 输入框：文字必须在自己框里垂直居中，光标才会和字对得上。
        /// 宿主可能给 TextBox 挂了隐式样式（改 Padding / 字号），插件里要靠显式样式隔开。
        /// </summary>
        private static void CheckInputCaret()
        {
            Console.WriteLine("-- 输入框：光标与文字对齐 --");

            try
            {
                var kit = typeof(DictationPanel).Assembly.GetType("IccCeDictation.Views.UiKit", true);
                var factory = kit.GetMethod("Input", BindingFlags.Public | BindingFlags.Static);
                if (factory == null)
                {
                    Console.WriteLine("  [warn] 找不到 UiKit.Input");
                    return;
                }

                var box = (TextBox)factory.Invoke(null, new object[] { 12.5 });
                box.Text = "人教版八年级 Unit 1";
                box.Width = 240;

                box.Measure(new Size(240, 200));
                box.Arrange(new Rect(0, 0, 240, box.DesiredSize.Height));
                box.UpdateLayout();

                Check("输入框高度不小于 32", true, box.ActualHeight >= 31.5);
                Check("文字垂直居中", VerticalAlignment.Center, box.VerticalContentAlignment);
                Check("不继承宿主的隐式样式（显式空样式）", true,
                    box.Style != null && box.Style.BasedOn == null);

                var caret = box.GetRectFromCharacterIndex(3);
                bool inside = caret.Top >= 3 && caret.Bottom <= box.ActualHeight - 3;

                Check("光标（字符矩形）落在框内中间", true, inside);
                Console.WriteLine("    字符矩形 y = " + caret.Top.ToString("0.0") + " ~ " + caret.Bottom.ToString("0.0")
                    + "，框高 " + box.ActualHeight.ToString("0.0"));

                // 再来一个空的：占位提示不能把文本顶偏
                var empty = (TextBox)factory.Invoke(null, new object[] { 12.5 });
                var placeholder = kit.GetMethod("Placeholder", BindingFlags.Public | BindingFlags.Static);
                var host = placeholder == null ? null : placeholder.Invoke(null, new object[] { empty, "搜索词库或目录…" }) as FrameworkElement;

                if (host != null)
                {
                    host.Width = 240;
                    host.Measure(new Size(240, 200));
                    host.Arrange(new Rect(0, 0, 240, empty.ActualHeight));
                    host.UpdateLayout();

                    var hint = FindDescendant<TextBlock>(host);
                    Check("占位文字与输入文字同一高度", true,
                        hint != null && Math.Abs(hint.TranslatePoint(new Point(0, 0), host).Y
                            + hint.ActualHeight / 2 - host.ActualHeight / 2) < 3.5);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("  [warn] 输入框用例失败：" + (ex.InnerException ?? ex).Message);
            }
        }

        /// <summary>在可视树里找第一个 T 类型子元素。</summary>
        private static T FindDescendant<T>(DependencyObject root) where T : DependencyObject        {
            if (root == null) return null;

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) return match;

                var nested = FindDescendant<T>(child);
                if (nested != null) return nested;
            }

            return null;
        }

        /// <summary>把源管理窗口的内容渲染成图片（不真正弹窗），同时验证窗口能构造。</summary>
        private static void RenderSourceManager(DictationSettings settings, string path)
        {
            try
            {
                var window = new SourceManagerWindow(settings);
                var content = window.Content as FrameworkElement;
                if (content == null)
                {
                    Console.WriteLine("  [warn] 源管理窗口没有内容");
                    return;
                }

                // 内容自带 18 的边距，直接渲染会被裁掉右侧；套一层 560 宽的画布再渲染
                window.Content = null;
                var host = new Border
                {
                    Background = Brushes.White,
                    Width = 560,
                    Child = content
                };

                host.Measure(new Size(560, double.PositiveInfinity));
                host.Arrange(new Rect(0, 0, 560, host.DesiredSize.Height));
                host.UpdateLayout();

                int width = (int)Math.Ceiling(host.ActualWidth);
                int height = (int)Math.Ceiling(host.ActualHeight);

                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(host);

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var stream = File.Create(path))
                    encoder.Save(stream);

                Console.WriteLine("  已输出 " + Path.GetFileName(path) + "  " + width + "x" + height);
                window.Close();
            }
            catch (Exception ex)
            {
                Console.WriteLine("  [warn] 源管理窗口渲染失败：" + ex.Message);
            }
        }

        /// <summary>源模式：手动走一遍「取索引 → 填词库下拉 → 套用词库」，避开面板里的异步 UI 流程。</summary>
        private static void SetupSourceMode(DictationPanel panel, DictationSettings settings, string root)
        {
            var source = WordBookStore.FindSource(settings, settings.English.SourceId);
            if (source == null)
            {
                Console.WriteLine("  [warn] 找不到测试源");
                return;
            }

            var service = new WordBookSourceService(WordBookStore.SourcesFolder);
            var index = service.LoadIndexAsync(source, false, CancellationToken.None).GetAwaiter().GetResult();
            Invoke(panel, "FillBookCombo", index, source);

            var book = service.LoadBookAsync(source, index.Books[0], false, CancellationToken.None)
                .GetAwaiter().GetResult();

            Console.WriteLine("  源内词库：" + index.Books.Count + " 个，首个《" + index.Books[0].Name + "》"
                + book.Items.Count + " 条，内嵌设置 " + (book.Settings == null ? "无" : "有"));

            Invoke(panel, "ApplyBook", book, index.Books[0].Name, source, false, source.Name);
        }

        private static void RenderPanel(DictationSettings settings, SpeechService speech, string path, int? moveTo,
            string localSourceRoot, string forceDisplay = null)
        {
            var panel = new DictationPanel(settings, speech);

            // 面板没进窗口时不会触发 Loaded，这里手动把语音列表填上
            Invoke(panel, "RefreshVoices");

            if (!string.IsNullOrEmpty(localSourceRoot))
                SetupSourceMode(panel, settings, localSourceRoot);

            // 词库自带设置会覆盖面板设置，截图前显式指定要看的显示格式
            if (!string.IsNullOrEmpty(forceDisplay))
            {
                settings.DisplayMode = forceDisplay;
                Invoke(panel, "ApplySettingsToWidgets");
            }

            if (moveTo.HasValue)
            {
                var engine = (DictationEngine)GetField(panel, "_engine");
                for (int i = 0; i < moveTo.Value; i++) engine.MoveNext();
                var entry = engine.Current;
                Invoke(panel, "RenderCard", entry);
                Invoke(panel, "UpdatePlayButtons");
            }

            var host = new Border
            {
                Background = Brushes.White,
                Child = panel,
                Width = 496
            };

            host.Measure(new Size(496, double.PositiveInfinity));
            host.Arrange(new Rect(0, 0, 496, host.DesiredSize.Height));
            host.UpdateLayout();

            int width = (int)Math.Ceiling(host.ActualWidth);
            int height = (int)Math.Ceiling(host.ActualHeight);

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(host);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(path))
                encoder.Save(stream);

            Console.WriteLine("  已输出 " + Path.GetFileName(path) + "  " + width + "x" + height);
        }

        /// <summary>把「选词库」的目录树渲染成图片，同时验证层级、选中、搜索都正常。</summary>
        private static void RenderBookPicker(string path)
        {
            try
            {
                var books = new List<BookRef>
                {
                    new BookRef { Id = "人教版/八年级/unit1", Name = "八年级英语 Unit 1", Group = "人教版/八年级", Count = 22, Subject = "english" },
                    new BookRef { Id = "人教版/八年级/unit2", Name = "八年级英语 Unit 2", Group = "人教版/八年级", Count = 8, Subject = "english" },
                    new BookRef { Id = "人教版/七年级/unit1", Name = "七年级英语 Unit 1", Group = "人教版/七年级", Count = 12, Subject = "english" },
                    new BookRef { Id = "外研版/八年级/unit1", Name = "八年级英语 Unit 1（外研版）", Group = "外研版/八年级", Count = 6, Subject = "english" }
                };

                var window = new BookPickerWindow(books, books[1]);
                var tree = (TreeView)GetField(window, "_tree");
                var filter = (TextBox)GetField(window, "_filter");

                Check("选择窗顶层两个版本", 2, tree.Items.Count);
                Check("人教版下两个年级", 2, ((TreeViewItem)tree.Items[0]).Items.Count);
                Check("当前词库被选中", true,
                    tree.SelectedItem is TreeViewItem && ReferenceEquals(((TreeViewItem)tree.SelectedItem).Tag, books[1]));

                var content = window.Content as FrameworkElement;
                window.Content = null;
                var host = new Border { Background = Brushes.White, Width = 520, Child = content };
                host.Measure(new Size(520, 600));
                host.Arrange(new Rect(0, 0, 520, 600));
                host.UpdateLayout();

                var bitmap = new RenderTargetBitmap(520, 600, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(host);

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var stream = File.Create(path))
                    encoder.Save(stream);

                Console.WriteLine("  已输出 " + Path.GetFileName(path) + "  520x600");

                // 搜索：只剩外研版
                filter.Text = "外研";
                Check("搜索后只剩一个版本", 1, tree.Items.Count);

                window.Close();
            }
            catch (Exception ex)
            {
                Console.WriteLine("  [warn] 选择窗渲染失败：" + ex.Message);
            }
        }

        /// <summary>大屏窗口：跟读模式（左 5 词滚动列 + 右边大字）与准备模式各渲染一张。</summary>
        private static void RenderBigScreen(DictationSettings settings, SpeechService speech, string outDir)
        {
            var items = new List<WordEntry>
            {
                new WordEntry { Text = "anyone", Translation = "任何人" },
                new WordEntry { Text = "anywhere", Translation = "任何地方" },
                new WordEntry { Text = "wonderful", Translation = "精彩的；绝妙的" },
                new WordEntry { Text = "few", Translation = "不多；很少" },
                new WordEntry { Text = "most", Translation = "大多数；最多" },
                new WordEntry { Text = "something", Translation = "某事；某物" },
                new WordEntry { Text = "nothing", Translation = "没有什么" },
                new WordEntry { Text = "everyone", Translation = "每人；人人" }
            };

            try
            {
                var engine = new DictationEngine();
                engine.Load(items, false);
                for (int i = 0; i < 3; i++) engine.MoveNext();

                // 跟读模式
                settings.BigScreenMode = BigScreenModes.Follow;
                var follow = new BigScreenWindow(engine, settings, speech);
                var railWords = (TextBlock[])GetField(follow, "_railWords");
                var bigWord = (TextBlock)GetField(follow, "_bigWord");
                var bigSub = (TextBlock)GetField(follow, "_bigSub");
                var progress = (TextBlock)GetField(follow, "_bigProgress");

                Check("跟读-右侧大字是当前词", "wonderful", bigWord.Text);
                Check("跟读-副标题是释义", "精彩的；绝妙的", bigSub.Text);
                Check("跟读-进度", "3 / 8", progress.Text);
                Check("跟读-左边 5 个词都有内容", true,
                    railWords.Length == 5 && railWords[0].Text == "anyone" && railWords[4].Text == "most");
                Check("跟读-当前词在正中", "wonderful", railWords[2].Text);

                RenderWindow(follow, 1180, 720, Path.Combine(outDir, "bigscreen-follow.png"));
                follow.Close();

                // 全屏：顶栏让位，屏幕最下方（原任务栏位置）浮出控制条，带「退出全屏」「关闭」
                var full = new BigScreenWindow(engine, settings, speech);
                Invoke(full, "ToggleFullscreen");

                var fullBar = (UIElement)GetField(full, "_bar");
                var fullDock = (Border)GetField(full, "_dock");
                var fullStatus = (UIElement)GetField(full, "_status");
                var dockPlay = (PillButton)GetField(full, "_dockPlay");

                Check("全屏-顶栏让位", Visibility.Collapsed, fullBar.Visibility);
                Check("全屏-底部控制条出现", Visibility.Visible, fullDock.Visibility);
                Check("全屏-状态栏让位", Visibility.Collapsed, fullStatus.Visibility);
                Check("全屏-控制条有播放按钮", "开始跟读", dockPlay.Text);
                Check("全屏-控制条在屏幕底边", VerticalAlignment.Bottom, fullDock.VerticalAlignment);

                RenderWindow(full, 1600, 900, Path.Combine(outDir, "bigscreen-fullscreen.png"));

                Invoke(full, "ToggleFullscreen");
                Check("退出全屏-顶栏回来", Visibility.Visible, fullBar.Visibility);
                Check("退出全屏-控制条收起", Visibility.Collapsed, fullDock.Visibility);
                full.Close();

                // 准备模式：整屏网格分页
                settings.BigScreenMode = BigScreenModes.Prepare;
                var prepare = new BigScreenWindow(engine, settings, speech);
                var cells = (List<Border>)GetField(prepare, "_cells");
                var pageText = (TextBlock)GetField(prepare, "_pageText");
                var pageColumns = (int)GetField(prepare, "_pageColumns");
                var pageRows = (int)GetField(prepare, "_pageRows");

                Check("准备-整本书都在这一页（8 个词）", 8, cells.Count);
                Check("准备-一页分多列", true, pageColumns >= 2);
                Check("准备-一页分多行", true, pageRows >= 2);
                Check("准备-页码", "1 / 1", pageText.Text);
                Check("准备-当前词高亮", true, cells[2].Background != null && !cells[2].Background.Equals(Brushes.Transparent));
                Check("准备-其他词不高亮", true, cells[0].Background == Brushes.Transparent);

                RenderWindow(prepare, 1180, 720, Path.Combine(outDir, "bigscreen-prepare-8.png"));
                prepare.Close();

                // 词多的时候分页：120 个词、一屏放不下 → 多页，翻页能换内容
                var many = new DictationEngine();
                var manyItems = new List<WordEntry>();
                for (int i = 1; i <= 120; i++)
                    manyItems.Add(new WordEntry { Text = "word" + i, Translation = "第 " + i + " 个词" });

                many.Load(manyItems, false);
                for (int i = 0; i < 9; i++) many.MoveNext();

                var paged = new BigScreenWindow(many, settings, speech);
                RenderWindow(paged, 1180, 720, Path.Combine(outDir, "bigscreen-prepare.png"));

                var pagesProperty = paged.GetType().GetProperty("PageCount",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                var pages = pagesProperty == null ? 1 : (int)pagesProperty.GetValue(paged, null);

                var pagedCells = (List<Border>)GetField(paged, "_cells");
                var pagedWords = (List<TextBlock>)GetField(paged, "_cellWords");
                var pagedText = (TextBlock)GetField(paged, "_pageText");
                var pageSize = (int)GetField(paged, "_pageSize");

                var expectedPage = (many.Position - 1) / Math.Max(1, pageSize) + 1;

                Check("准备-120 个词会分页", true, pages > 2);
                Check("准备-自动翻到当前词所在页", expectedPage + " / " + pages, pagedText.Text);
                Check("准备-每页格子数不超过一页容量", true, pagedCells.Count > 0 && pagedCells.Count <= pageSize);

                var firstWordOnPage = pagedWords[0].Text;

                Invoke(paged, "ChangePage", 1);
                Check("准备-下一页", Math.Min(expectedPage + 1, pages) + " / " + pages, pagedText.Text);
                Check("准备-翻页后内容变了", true,
                    ((List<TextBlock>)GetField(paged, "_cellWords"))[0].Text != firstWordOnPage);

                Invoke(paged, "ChangePage", -1);
                Check("准备-上一页回到原页", expectedPage + " / " + pages, pagedText.Text);
                Check("准备-翻回原页内容一致", firstWordOnPage,
                    ((List<TextBlock>)GetField(paged, "_cellWords"))[0].Text);

                // 边界：第一页再往前不越界
                Invoke(paged, "ChangePage", -5);
                Check("准备-第一页不会翻过头", expectedPage + " / " + pages, pagedText.Text);

                paged.Close();

                // 字号变大 → 每页格子变少
                settings.BigScreenZoom = 2.0;
                var bigZoom = new BigScreenWindow(many, settings, speech);
                RenderWindow(bigZoom, 1180, 720, Path.Combine(outDir, "bigscreen-prepare-large.png"));
                var bigCells = (List<Border>)GetField(bigZoom, "_cells");
                Check("准备-字号放大后每页格子变少", true, bigCells.Count < pagedCells.Count);
                bigZoom.Close();
                settings.BigScreenZoom = 1.0;

                // 缩放：字号跟着变，设置被夹在 0.6 ~ 2.0
                settings.BigScreenZoom = 1.5;
                settings.BigScreenMode = BigScreenModes.Follow;
                var zoomed = new BigScreenWindow(engine, settings, speech);
                var zoomRail = (TextBlock[])GetField(zoomed, "_railWords");
                Check("缩放-当前词字号放大", 45.0, zoomRail[2].FontSize);
                Check("缩放-相邻词字号放大", 34.5, zoomRail[1].FontSize);
                zoomed.Close();
                settings.BigScreenZoom = 1.0;

                // 跟读真的会念、会往下走：2 个短词、间隔 1 秒
                settings.FollowRepeatCount = 1;
                settings.FollowIntervalSeconds = 1;

                var small = new DictationEngine();
                small.Load(new List<WordEntry>
                {
                    new WordEntry { Text = "apple", Translation = "苹果" },
                    new WordEntry { Text = "pear", Translation = "梨" }
                }, false);

                var player = new BigScreenWindow(small, settings, speech);
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

                Invoke(player, "StartFollow");
                Pump(TimeSpan.FromSeconds(8));

                Check("跟读-自动走完两个词", 2, small.Position);
                Check("跟读-结束后停止播放", false, (bool)GetField(player, "_following"));
                Check("跟读-状态提示完成", true,
                    ((TextBlock)GetField(player, "_status")).Text.Contains("跟读完成"));
                player.Close();
            }
            catch (Exception ex)
            {
                Console.WriteLine("  [warn] 大屏渲染失败：" + ex.Message);
            }
        }

        /// <summary>把窗口内容套到固定画布上渲染成 PNG（不显示窗口，避免抢焦点）。</summary>
        private static void RenderWindow(Window window, int width, int height, string path)
        {
            var content = window.Content as FrameworkElement;
            if (content == null)
            {
                Console.WriteLine("  [warn] 窗口没有内容：" + window.Title);
                return;
            }

            window.Content = null;
            var host = new Border
            {
                Width = width,
                Height = height,
                Background = Brushes.White,
                Child = content
            };

            host.Measure(new Size(width, height));
            host.Arrange(new Rect(0, 0, width, height));
            host.UpdateLayout();
            // 大屏的主词字号是布局后按可用宽高算出来的，字号变了要再走一遍布局才能画对
            host.UpdateLayout();

            // 准备模式的「列 × 行」取决于布局后的实际尺寸；测试里没有消息循环，
            // 防抖定时器不会自己跑，这里直接触发一次重排。
            var prepareHost = GetField(window, "_prepareHost") as FrameworkElement;
            if (prepareHost != null && prepareHost.Visibility == Visibility.Visible)
            {
                Invoke(window, "RenderPrepare", true);
                host.UpdateLayout();
            }

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(host);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(path))
                encoder.Save(stream);

            Console.WriteLine("  已输出 " + Path.GetFileName(path) + "  " + width + "x" + height);
        }

        private static object GetField(object target, string name)
        {
            var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            return field == null ? null : field.GetValue(target);
        }

        private static void Invoke(object target, string method, params object[] arguments)
        {
            var info = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (info == null)
            {
                Console.WriteLine("  [warn] 找不到方法 " + method);
                return;
            }

            try
            {
                info.Invoke(target, arguments);
            }
            catch (Exception ex)
            {
                Console.WriteLine("  [warn] 调用 " + method + " 失败：" + (ex.InnerException ?? ex).Message);
            }
        }
    }
}
