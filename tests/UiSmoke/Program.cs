using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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

            // 1) 初始态
            RenderPanel(settings, speech, Path.Combine(outDir, "panel-1-initial.png"), null);

            // 2) 英语 + 显示文字 + 当前词
            settings.ActiveSubject = "english";
            settings.ShowText = true;
            RenderPanel(settings, speech, Path.Combine(outDir, "panel-2-english-text.png"), 4);

            // 3) 语文 + 隐藏文字
            settings.ActiveSubject = "chinese";
            settings.ShowText = false;
            RenderPanel(settings, speech, Path.Combine(outDir, "panel-3-chinese-hidden.png"), 2);

            Console.WriteLine();
            Console.WriteLine("图片输出目录：" + outDir);

            try { Directory.Delete(root, true); } catch (Exception) { }
            return 0;
        }

        /// <summary>绕过封装，直接看 SAPI 的 RunningState 曲线，确认异步朗读的实际时序。</summary>
        private static void DiagnoseRaw()
        {
            var type = Type.GetTypeFromProgID("SAPI.SpVoice");
            dynamic voice = Activator.CreateInstance(type);

            foreach (var text in new[] { "苹果", "apple", "This is a dictation test" })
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

            foreach (var text in new[] { "苹果", "apple" })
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

        private static void RenderPanel(DictationSettings settings, SpeechService speech, string path, int? moveTo)
        {
            var panel = new DictationPanel(settings, speech);

            // 面板没进窗口时不会触发 Loaded，这里手动把语音列表填上
            Invoke(panel, "RefreshVoices");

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
