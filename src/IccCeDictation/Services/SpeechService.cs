using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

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

        public bool IsReady => _voice != null && _initError == null;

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

        /// <summary>立即打断当前朗读。</summary>
        public void Stop()
        {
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

            if (_initError == null)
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
                Stop();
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
