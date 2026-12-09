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
