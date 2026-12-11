using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;
using IccCeDictation.Models;

namespace IccCeDictation.Services
{
    /// <summary>本机安装的一个 SAPI 语音。</summary>
    public sealed class VoiceInfo
    {
        public string Description { get; set; } = "";
        public string Id { get; set; } = "";

        /// <summary>主语言："zh" / "en" / ""（未知）。</summary>
        public string Language { get; set; } = "";

        /// <summary>SAPI 语音 token（COM 对象），仅内部使用。</summary>
        public object Token { get; set; }

        public override string ToString()
        {
            return Description;
        }
    }

    /// <summary>
    /// 本地语音合成：直接调用 Windows 自带的 SAPI 5（SAPI.SpVoice）。
    ///
    /// 为什么用 SAPI 而不是 System.Speech / WinRT：
    ///   .icpx 插件包只允许 manifest.json + 入口 dll + deps.json 三个文件，
    ///   不能附带任何第三方程序集。System.Speech 是 NuGet 包，WinRT 投影会引入
    ///   Microsoft.Windows.SDK.NET.dll（宿主明令禁止出现在插件包里）。
    ///   SAPI 走 COM 互操作，零依赖，Windows 全版本自带。
    ///
    /// 线程模型：SAPI 对象固定在一条独立的 STA 线程上创建并驱动 Dispatcher，
    /// 所有调用都 marshal 到那条线程，避免 COM 单元问题；调用方可以在任意线程等待。
    /// </summary>
    public sealed class SpeechService : IDisposable
    {
        // SpeechVoiceSpeakFlags
        private const int SvsFlagsAsync = 1;
        private const int SvsFPurgeBeforeSpeak = 2;

        // SpeechRunState
        private const int SrseIsSpeaking = 2;

        private readonly object _gate = new object();
        private readonly ManualResetEventSlim _ready = new ManualResetEventSlim(false);

        private Thread _thread;
        private Dispatcher _dispatcher;
        private object _voice;
        private List<VoiceInfo> _voices = new List<VoiceInfo>();
        private Exception _initError;
        private bool _started;
        private bool _disposed;

        // 外部 TTS：设置跟界面共享同一份，改完立刻生效，不用重启插件
        private DictationSettings _settings;
        private Process _externalProcess;
        private MediaPlayer _player;

        /// <summary>接上设置对象（面板、大屏共用同一份）。为空时一律走系统语音。</summary>
        public void Attach(DictationSettings settings)
        {
            _settings = settings;
        }

        public bool IsReady => IsExternal || (_voice != null && _initError == null);

        /// <summary>当前是不是走「外部 TTS 程序」这条路。</summary>
        public bool IsExternal
        {
            get
            {
                var settings = _settings;
                return settings != null
                    && TtsEngines.Normalize(settings.TtsEngine) == TtsEngines.External
                    && !string.IsNullOrWhiteSpace(settings.TtsCommand);
            }
        }

        /// <summary>界面上显示的当前引擎。</summary>
        public string EngineLabel
        {
            get
            {
                if (!IsExternal) return "系统语音（SAPI）";
                try
                {
                    return "外部 TTS：" + Path.GetFileName(_settings.TtsCommand);
                }
                catch (Exception)
                {
                    return "外部 TTS";
                }
            }
        }

        public string LastError => _initError == null ? null : _initError.Message;

        /// <summary>最近一次自动选语音时的提示（例如缺少中文语音）。</summary>
        public string LastWarning { get; private set; }

        public void EnsureInitialized()
        {
            lock (_gate)
            {
                if (_disposed) return;
                if (!_started)
                {
                    _started = true;
                    _thread = new Thread(VoiceThread)
                    {
                        IsBackground = true,
                        Name = "IccCeDictation.TTS"
                    };
                    _thread.SetApartmentState(ApartmentState.STA);
                    _thread.Start();
                }
            }

            _ready.Wait(6000);
        }

        public IReadOnlyList<VoiceInfo> GetVoices()
        {
            EnsureInitialized();
            return _voices ?? new List<VoiceInfo>();
        }

        /// <summary>朗读一段文本，等到读完（或被取消）才返回。</summary>
        public async Task SpeakAsync(string text, string preferredVoice, int rate, int volume, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(text)) return;

            EnsureInitialized();

            if (IsExternal)
            {
                await SpeakExternalAsync(text, preferredVoice, rate, volume, ct).ConfigureAwait(false);
                return;
            }

            if (!IsReady)
                throw new InvalidOperationException(LastError ?? "本地语音引擎不可用");

            ct.ThrowIfCancellationRequested();

            var voice = PickVoice(text, preferredVoice);
            var token = voice == null ? null : voice.Token;
            rate = Math.Max(-10, Math.Min(10, rate));
            volume = Math.Max(0, Math.Min(100, volume));

            await _dispatcher.InvokeAsync(new Action(() =>
            {
                dynamic v = _voice;
                try
                {
                    if (token != null) v.Voice = token;
                }
                catch (Exception)
                {
                    // 指定语音不可用时退回默认语音
                }

                try { v.Rate = rate; } catch (Exception) { }
                try { v.Volume = volume; } catch (Exception) { }

                v.Speak(text, SvsFlagsAsync | SvsFPurgeBeforeSpeak);
            }));

            try
            {
                // 异步朗读有启动延迟：Speak 返回后 RunningState 仍可能短暂为「空闲」，
                // 所以先等它真的进入「正在朗读」，再等它回到空闲。
                // 没见过「正在朗读」时（极短的词或没有音频设备）用超时兜底，避免卡死。
                bool sawSpeaking = false;
                int idleStreak = 0;
                var stopwatch = System.Diagnostics.Stopwatch.StartNew();

                while (true)
                {
                    ct.ThrowIfCancellationRequested();

                    if (IsSpeaking())
                    {
                        sawSpeaking = true;
                        idleStreak = 0;
                    }
                    else if (sawSpeaking)
                    {
                        // 连续两次空闲才算读完，多词短语中间的停顿不会误判
                        if (++idleStreak >= 2) break;
                    }
                    else if (stopwatch.ElapsedMilliseconds > 1500)
                    {
                        break;
                    }

                    await Task.Delay(30, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                Stop();
                throw;
            }
        }

        #region 外部 TTS 程序

        /// <summary>
        /// 通用外部 TTS：执行用户的命令，命令把文本合成到 <c>{out}</c> 指定的音频文件，
        /// 插件再用 WPF 的 MediaPlayer 播出来。对引擎没有任何要求，
        /// edge-tts / piper / VITS / ChatTTS / 自建脚本……只要能吐 wav / mp3 就行。
        /// </summary>
        private async Task SpeakExternalAsync(string text, string voice, int rate, int volume, CancellationToken ct)
        {
            var settings = _settings;
            var lang = TextLineParser.ContainsChinese(text) ? "zh-CN" : "en-US";
            var voiceName = string.IsNullOrWhiteSpace(voice) ? DefaultVoice(lang) : voice.Trim();

            var ext = string.IsNullOrWhiteSpace(settings.TtsOutputExt) ? "mp3" : settings.TtsOutputExt.Trim().TrimStart('.');
            var folder = Path.Combine(Path.GetTempPath(), "icc-dictation-tts");
            try { Directory.CreateDirectory(folder); } catch (Exception) { }

            var outPath = Path.Combine(folder, Guid.NewGuid().ToString("N") + "." + ext);
            var arguments = BuildArguments(settings.TtsArguments, text, voiceName, rate, volume, lang, outPath);
            var stderr = new StringBuilder();
            var stdout = new StringBuilder();

            using (var process = new Process())
            {
                process.StartInfo = new ProcessStartInfo
                {
                    FileName = settings.TtsCommand,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    StandardErrorEncoding = Encoding.UTF8,
                    StandardOutputEncoding = Encoding.UTF8
                };

                process.ErrorDataReceived += (s, e) => { if (e.Data != null) Append(stderr, e.Data); };
                process.OutputDataReceived += (s, e) => { if (e.Data != null) Append(stdout, e.Data); };

                try
                {
                    if (!process.Start())
                        throw new InvalidOperationException("TTS 程序没有启动起来：" + settings.TtsCommand);
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    throw new InvalidOperationException(
                        "启动 TTS 程序失败（" + settings.TtsCommand + "）：" + ex.Message, ex);
                }

                process.BeginErrorReadLine();
                process.BeginOutputReadLine();
                _externalProcess = process;

                var timeout = TimeSpan.FromSeconds(Math.Max(5, settings.TtsTimeoutSeconds));
                var watch = Stopwatch.StartNew();

                try
                {
                    while (!process.WaitForExit(60))
                    {
                        ct.ThrowIfCancellationRequested();

                        if (watch.Elapsed > timeout)
                        {
                            KillExternal();
                            throw new InvalidOperationException(
                                "TTS 程序超过 " + (int)timeout.TotalSeconds + " 秒没有返回（在线语音太慢可以把超时调大）");
                        }
                    }

                    // 让异步读管道把最后的输出收干净
                    process.WaitForExit();
                }
                catch (OperationCanceledException)
                {
                    KillExternal();
                    throw;
                }
                finally
                {
                    _externalProcess = null;
                }

                if (process.ExitCode != 0)
                {
                    var detail = FirstLine(stderr) ?? FirstLine(stdout) ?? "";
                    TryDelete(outPath);
                    throw new InvalidOperationException("TTS 程序返回错误（退出码 " + process.ExitCode + "）"
                        + (detail.Length > 0 ? "：" + detail : ""));
                }
            }

            if (!File.Exists(outPath) || new FileInfo(outPath).Length == 0)
            {
                var detail = FirstLine(stderr) ?? "";
                TryDelete(outPath);
                throw new InvalidOperationException("TTS 没有生成音频"
                    + (detail.Length > 0 ? "：" + detail : "（检查参数模板里的 {out} 有没有写对、扩展名对不对）"));
            }

            try
            {
                var playback = PlayAudioAsync(outPath, volume, ct);

                // MediaEnded 万一来不了（驱动异常 / 文件被占用），别把整节课挂在这儿
                var guard = Task.Delay(TimeSpan.FromSeconds(120), ct);
                if (await Task.WhenAny(playback, guard).ConfigureAwait(false) != playback)
                {
                    ct.ThrowIfCancellationRequested();
                    try { _dispatcher.InvokeAsync(new Action(StopPlayer)); } catch (Exception) { }
                    throw new InvalidOperationException("音频播放超时（120 秒），已停止");
                }

                await playback.ConfigureAwait(false);
            }
            finally
            {
                TryDelete(outPath);
            }
        }

        /// <summary>把模板里的占位符填成真正的命令行参数。</summary>
        private static string BuildArguments(string template, string text, string voice, int rate, int volume,
            string lang, string outPath)
        {
            var t = string.IsNullOrWhiteSpace(template)
                ? "--voice {voice} --text {text} --write-media {out}"
                : template;

            var ratePct = (rate >= 0 ? "+" : "") + (rate * 10) + "%";

            return t
                .Replace("{text}", Quote(text))
                .Replace("{voice}", voice.IndexOf(' ') >= 0 ? Quote(voice) : voice)
                .Replace("{out}", Quote(outPath))
                .Replace("{ratePct}", ratePct)
                .Replace("{rate}", rate.ToString(CultureInfo.InvariantCulture))
                .Replace("{volume}", Math.Max(0, Math.Min(100, volume)).ToString(CultureInfo.InvariantCulture))
                .Replace("{lang}", lang);
        }

        private static string Quote(string value)
        {
            var clean = (value ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return "\"" + clean.Replace("\"", "\\\"") + "\"";
        }

        private static string DefaultVoice(string lang)
        {
            return lang == "zh-CN" ? "zh-CN-XiaoxiaoNeural" : "en-US-AriaNeural";
        }

        private static void Append(StringBuilder buffer, string line)
        {
            lock (buffer) buffer.AppendLine(line);
        }

        private static string FirstLine(StringBuilder buffer)
        {
            if (buffer == null) return null;

            string text;
            lock (buffer) text = buffer.ToString();

            foreach (var line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = line.Trim();
                if (trimmed.Length > 0) return trimmed.Length > 200 ? trimmed.Substring(0, 200) : trimmed;
            }
            return null;
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception) { /* 临时文件删不掉不影响朗读 */ }
        }

        /// <summary>播音频：MediaPlayer 必须在有消息泵的 STA 线程上建，所以走语音线程的 Dispatcher。</summary>
        private Task PlayAudioAsync(string path, int volume, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            if (_dispatcher == null)
            {
                tcs.TrySetException(new InvalidOperationException("语音线程还没起来"));
                return tcs.Task;
            }

            _dispatcher.InvokeAsync(new Action(() =>
            {
                try
                {
                    var player = new MediaPlayer
                    {
                        Volume = Math.Max(0, Math.Min(100, volume)) / 100.0
                    };

                    _player = player;

                    player.MediaEnded += (s, e) =>
                    {
                        StopPlayer();
                        tcs.TrySetResult(true);
                    };

                    player.MediaFailed += (s, e) =>
                    {
                        var message = e.ErrorException == null ? "音频格式不受支持" : e.ErrorException.Message;
                        StopPlayer();
                        tcs.TrySetException(new InvalidOperationException("播放 TTS 音频失败：" + message));
                    };

                    player.Open(new Uri(path, UriKind.Absolute));
                    player.Play();
                }
                catch (Exception ex)
                {
                    StopPlayer();
                    tcs.TrySetException(ex);
                }
            }));

            using (ct.Register(() =>
            {
                try { _dispatcher.InvokeAsync(new Action(StopPlayer)); } catch (Exception) { }
                tcs.TrySetCanceled();
            }))
            {
                return tcs.Task;
            }
        }

        private void StopPlayer()
        {
            try
            {
                var player = _player;
                _player = null;
                if (player != null)
                {
                    player.Stop();
                    player.Close();
                }
            }
            catch (Exception)
            {
                // 停止失败不影响下一次朗读
            }
        }

        private void KillExternal()
        {
            var process = _externalProcess;
            if (process == null) return;

            try
            {
                if (!process.HasExited) process.Kill(true);
            }
            catch (Exception)
            {
                // 进程已经退出 / 没有权限，忽略
            }
        }

        #endregion

        /// <summary>立即打断当前朗读。</summary>
        public void Stop()
        {
            KillExternal();
            try
            {
                if (_dispatcher != null) _dispatcher.InvokeAsync(new Action(StopPlayer));
            }
            catch (Exception)
            {
                // 忽略
            }

            if (_voice == null || _dispatcher == null) return;
            try
            {
                _dispatcher.InvokeAsync(new Action(() =>
                {
                    dynamic v = _voice;
                    try { v.Speak("", SvsFPurgeBeforeSpeak); } catch (Exception) { }
                }));
            }
            catch (Exception)
            {
                // 忽略：停止失败不影响后续朗读
            }
        }

        private bool IsSpeaking()
        {
            if (_voice == null || _dispatcher == null) return false;
            try
            {
                return _dispatcher.Invoke(new Func<bool>(() =>
                {
                    dynamic v = _voice;
                    return Convert.ToInt32(v.Status.RunningState) == SrseIsSpeaking;
                }));
            }
            catch (Exception)
            {
                return false;
            }
        }

        private VoiceInfo PickVoice(string text, string preferred)
        {
            LastWarning = null;
            var voices = _voices;
            if (voices == null || voices.Count == 0)
            {
                LastWarning = "系统没有安装任何 SAPI 语音。";
                return null;
            }

            string want = TextLineParser.ContainsChinese(text) ? "zh" : "en";

            if (!string.IsNullOrWhiteSpace(preferred))
            {
                foreach (var v in voices)
                {
                    if (string.Equals(v.Description, preferred, StringComparison.OrdinalIgnoreCase)
                        && (v.Language == want || v.Language.Length == 0))
                        return v;
                }
                foreach (var v in voices)
                {
                    if (string.Equals(v.Description, preferred, StringComparison.OrdinalIgnoreCase))
                        return v;
                }
            }

            foreach (var v in voices)
            {
                if (v.Language == want) return v;
            }

            LastWarning = want == "zh"
                ? "没有找到中文语音，将使用系统默认语音朗读（可能读不准）。可在「设置 → 时间和语言 → 语音」里添加中文语音。"
                : "没有找到英文语音，将使用系统默认语音朗读。";
            return null;
        }

        #region 语音线程

        private void VoiceThread()
        {
            try
            {
                _dispatcher = Dispatcher.CurrentDispatcher;

                var type = Type.GetTypeFromProgID("SAPI.SpVoice");
                if (type == null)
                {
                    _initError = new InvalidOperationException("系统没有 SAPI 语音引擎（SAPI.SpVoice 未注册）。");
                    return;
                }

                _voice = Activator.CreateInstance(type);
                if (_voice == null)
                {
                    _initError = new InvalidOperationException("创建 SAPI 语音对象失败。");
                    return;
                }

                _voices = LoadVoices();
            }
            catch (Exception ex)
            {
                _initError = ex;
            }
            finally
            {
                _ready.Set();
            }

            // 系统语音不可用也要让消息泵跑起来：外部 TTS 的音频播放同样依赖这条 Dispatcher
            Dispatcher.Run();
        }

        private List<VoiceInfo> LoadVoices()
        {
            var list = new List<VoiceInfo>();
            dynamic v = _voice;
            dynamic tokens = v.GetVoices("", "");
            int count = Convert.ToInt32(tokens.Count);

            for (int i = 0; i < count; i++)
            {
                dynamic token = tokens.Item(i);
                var info = new VoiceInfo { Token = (object)token };

                try { info.Id = Convert.ToString(token.Id) ?? ""; } catch (Exception) { }

                try
                {
                    info.Description = Convert.ToString(token.GetDescription(0)) ?? "";
                }
                catch (Exception)
                {
                    info.Description = "";
                }

                if (string.IsNullOrWhiteSpace(info.Description))
                    info.Description = PrettifyFromId(info.Id);

                try
                {
                    info.Language = LanguageFromAttribute(Convert.ToString(token.GetAttribute("Language")));
                }
                catch (Exception)
                {
                    info.Language = "";
                }

                list.Add(info);
            }

            return list;
        }

        /// <summary>"...\Tokens\TTS_MS_ZH-CN_HUIHUI_11.0" → "ZH-CN HUIHUI 11.0"</summary>
        private static string PrettifyFromId(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return "未知语音";
            int index = id.LastIndexOf('\\');
            var name = index >= 0 ? id.Substring(index + 1) : id;
            if (name.StartsWith("TTS_MS_", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(7);
            return name.Replace('_', ' ');
        }

        /// <summary>SAPI 的 Language 属性是十六进制 LCID 列表，如 "804" / "804;409"。</summary>
        private static string LanguageFromAttribute(string attribute)
        {
            if (string.IsNullOrWhiteSpace(attribute)) return "";

            var first = attribute.Split(';')[0].Trim();
            int lcid;
            if (!int.TryParse(first, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out lcid))
                return "";

            switch (lcid & 0x3FF)
            {
                case 0x04: return "zh";
                case 0x09: return "en";
                default: return "";
            }
        }

        #endregion

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }

            try
            {
                KillExternal();
                if (_dispatcher != null) _dispatcher.Invoke(new Action(StopPlayer));
                _dispatcher?.InvokeShutdown();
            }
            catch (Exception)
            {
                // 退出阶段的异常忽略
            }

            _voice = null;
        }
    }
}
