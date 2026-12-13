using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Net.Http;
using System.Speech.Synthesis;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace EvaPlay
{
    internal sealed class VoicePort : IDisposable
    {
        const int MaxWaveBytes = 16 * 1024 * 1024;
        readonly object gate = new object();
        string phase = "idle", error = "", voiceName = "", localEndpoint = "";
        double level;
        bool disposed, running;
        Line pending;
        CancellationTokenSource active;

        sealed class Line
        {
            internal string Text, Voice, Endpoint;
            internal bool Quiet;
        }

        public VoicePort() { }
        public string Phase { get { lock (gate) return phase; } }
        public string Error { get { lock (gate) return error; } }
        public double Level { get { lock (gate) return level; } }
        public string VoiceName
        {
            get { lock (gate) return voiceName; }
            set { lock (gate) voiceName = (value ?? "").Trim(); }
        }
        public string LocalEndpoint
        {
            get { lock (gate) return localEndpoint; }
            set { lock (gate) localEndpoint = (value ?? "").Trim(); }
        }

        static string[] Installed(SpeechSynthesizer synth)
        {
            var chinese = new List<string>();
            var others = new List<string>();
            foreach (InstalledVoice voice in synth.GetInstalledVoices())
            {
                if (!voice.Enabled) continue;
                var info = voice.VoiceInfo;
                (info.Culture.TwoLetterISOLanguageName == "zh" ? chinese : others).Add(info.Name);
            }
            chinese.AddRange(others);
            return chinese.ToArray();
        }

        public string[] Voices()
        {
            try { using (var synth = new SpeechSynthesizer()) return Installed(synth); }
            catch (Exception) { return new string[0]; }
        }

        public void Say(string text, bool quietTest = false)
        {
            text = (text ?? "").Trim();
            lock (gate)
            {
                if (disposed) return;
                Reset();
                if (text.Length == 0 || text.Length > 1000)
                {
                    phase = "error";
                    error = "请输入 1 至 1000 字的朗读内容";
                    return;
                }
                pending = new Line { Text = text, Quiet = quietTest, Voice = voiceName, Endpoint = localEndpoint };
                phase = "loading";
                if (running) return;
                running = true;
                ThreadPool.QueueUserWorkItem(Worker);
            }
        }

        public void Cancel() { lock (gate) Reset(); }
        public void Dispose() { lock (gate) { disposed = true; Reset(); } }

        void Reset()
        {
            if (active != null) active.Cancel();
            pending = null;
            phase = "idle";
            level = 0;
            error = "";
        }

        void Set(CancellationToken token, string state, double amplitude = 0, string message = "")
        {
            lock (gate)
            {
                if (token.IsCancellationRequested) return;
                phase = state;
                level = amplitude;
                error = message;
            }
        }

        // Drain only the newest pending line. One worker owns playback and releases it
        // before the next line starts, even if the caller interrupts several times.
        void Worker(object unused)
        {
            while (true)
            {
                Line line;
                CancellationToken token;
                lock (gate)
                {
                    if (pending == null) { running = false; return; }
                    line = pending;
                    pending = null;
                    active = new CancellationTokenSource();
                    token = active.Token;
                }
                try
                {
                    byte[] wav = line.Endpoint.Length == 0 ? SystemWave(line, token) : LocalWave(line, token);
                    token.ThrowIfCancellationRequested();
                    Play(wav, line.Quiet, token);
                    Set(token, "idle");
                }
                catch (Exception ex)
                {
                    string message = ex is InvalidDataException || ex is TimeoutException
                        ? ex.Message : "无法播放语音，请检查系统声音设置";
                    Set(token, "error", 0, message);
                }
                finally
                {
                    lock (gate) { active.Dispose(); active = null; }
                }
            }
        }

        byte[] SystemWave(Line line, CancellationToken token)
        {
            try
            {
                using (var stream = new MemoryStream())
                using (var synth = new SpeechSynthesizer())
                {
                    synth.SetOutputToWaveStream(stream);
                    string[] voices = Installed(synth);
                    if (voices.Length == 0)
                        throw new InvalidDataException("未找到可用的 Windows 语音，请安装语音包");
                    if (line.Voice.Length > 0 && Array.IndexOf(voices, line.Voice) < 0)
                        throw new InvalidDataException("所选语音不可用，请改为自动选择");
                    synth.SelectVoice(line.Voice.Length == 0 ? voices[0] : line.Voice);
                    token.ThrowIfCancellationRequested();
                    Set(token, "generating");
                    var done = new TaskCompletionSource<SpeakCompletedEventArgs>();
                    synth.SpeakCompleted += (sender, args) => done.TrySetResult(args);
                    var clock = Stopwatch.StartNew();
                    synth.SpeakAsync(line.Text);
                    while (!done.Task.Wait(25))
                    {
                        if (!token.IsCancellationRequested && clock.Elapsed.TotalSeconds < 45) continue;
                        synth.SpeakAsyncCancelAll();
                        token.ThrowIfCancellationRequested();
                        throw new TimeoutException("Windows 语音合成超时，请缩短朗读内容");
                    }
                    if (done.Task.Result.Cancelled || done.Task.Result.Error != null)
                        throw new InvalidDataException("Windows 语音合成失败，请尝试其他声音");
                    synth.SetOutputToNull();
                    return stream.ToArray();
                }
            }
            catch (InvalidDataException) { throw; }
            catch (TimeoutException) { throw; }
            catch (Exception) { throw new InvalidDataException("Windows 语音不可用，请检查已安装的语音包"); }
        }

        static readonly HttpClient Local = new HttpClient(new HttpClientHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
        }) { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = MaxWaveBytes };

        byte[] LocalWave(Line line, CancellationToken token)
        {
            Uri uri;
            if (line.Endpoint.Length > 2048 ||
                !Regex.IsMatch(line.Endpoint, @"\Ahttp://(?:localhost|127\.0\.0\.1)(?::[0-9]{1,5})?(?:/[^\\?#\s]*)?\z",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
                !Uri.TryCreate(line.Endpoint, UriKind.Absolute, out uri) || uri.Port < 1)
                throw new InvalidDataException("本地语音仅支持 http://127.0.0.1 或 localhost，可带端口和路径");

            // Pin localhost to IPv4 loopback, independent of DNS and hosts-file entries.
            uri = new UriBuilder(uri) { Host = "127.0.0.1" }.Uri;
            string json = new JavaScriptSerializer().Serialize(new { text = line.Text });
            token.ThrowIfCancellationRequested();
            Set(token, "generating");
            try
            {
                using (var body = new StringContent(json, Encoding.UTF8, "application/json"))
                using (var response = Local.PostAsync(uri, body, token).GetAwaiter().GetResult())
                {
                    int code = (int)response.StatusCode;
                    if (code >= 300 && code < 400) throw new InvalidDataException("本地语音接口不允许重定向");
                    if (!response.IsSuccessStatusCode) throw new InvalidDataException("本地语音接口返回 HTTP " + code);
                    return response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                }
            }
            catch (OperationCanceledException) { throw new TimeoutException("本地语音接口超时，请检查服务"); }
            catch (HttpRequestException) { throw new InvalidDataException("本地语音请求失败，请检查服务和 WAV 大小限制（16 MB）"); }
        }

        void Play(byte[] wav, bool quiet, CancellationToken token)
        {
            double[] levels = Envelope(wav);
            token.ThrowIfCancellationRequested();
            using (var memory = new MemoryStream(wav, false))
            using (var player = quiet ? null : new SoundPlayer(memory))
            {
                if (player != null) player.Load();
                lock (gate)
                {
                    token.ThrowIfCancellationRequested();
                    if (player != null) player.Play();
                }
                var clock = Stopwatch.StartNew();
                try
                {
                    while (true)
                    {
                        int index = (int)(clock.ElapsedMilliseconds / 25);
                        if (index >= levels.Length) break;
                        Set(token, "playing", levels[index]);
                        if (token.WaitHandle.WaitOne(20)) break;
                    }
                }
                finally { if (player != null) player.Stop(); }
            }
        }

        // Compute a 25 ms RMS envelope from interleaved, little-endian integer PCM.
        static double[] Envelope(byte[] wav)
        {
            const string bad = "语音数据无效，需要单声道或双声道的 PCM WAV";
            if (wav.Length < 44 || wav.Length > MaxWaveBytes ||
                BitConverter.ToInt32(wav, 0) != 0x46464952 || BitConverter.ToInt32(wav, 8) != 0x45564157 ||
                BitConverter.ToUInt32(wav, 4) != wav.Length - 8) throw new InvalidDataException(bad);
            int start = 0, size = 0, rate = 0, channels = 0, width = 0;
            for (int i = 12; i <= wav.Length - 8; )
            {
                int tag = BitConverter.ToInt32(wav, i);
                int count = BitConverter.ToInt32(wav, i + 4);
                i += 8;
                if (count < 0 || count > wav.Length - i) throw new InvalidDataException(bad);
                if (tag == 0x20746d66) // fmt
                {
                    if (rate != 0 || count < 16 || BitConverter.ToUInt16(wav, i) != 1)
                        throw new InvalidDataException(bad);
                    channels = BitConverter.ToUInt16(wav, i + 2);
                    rate = BitConverter.ToInt32(wav, i + 4);
                    int bits = BitConverter.ToUInt16(wav, i + 14);
                    width = bits / 8;
                    if (channels < 1 || channels > 2 || rate < 8000 || rate > 96000 ||
                        bits % 8 != 0 || width < 1 || width > 4 ||
                        BitConverter.ToUInt16(wav, i + 12) != channels * width ||
                        BitConverter.ToInt32(wav, i + 8) != rate * channels * width) throw new InvalidDataException(bad);
                }
                if (tag == 0x61746164) // data
                {
                    if (start != 0 || rate == 0 || count == 0 || count % (width * channels) != 0)
                        throw new InvalidDataException(bad);
                    start = i;
                    size = count;
                }
                i += count + (count & 1);
            }
            if (start == 0) throw new InvalidDataException(bad);
            int frames = size / (channels * width);
            if (frames > 300 * rate) throw new InvalidDataException("单段语音请控制在 5 分钟以内");
            var levels = new double[(frames * 40 + rate - 1) / rate];
            double peak = 0;
            for (int n = 0; n < levels.Length; n++)
            {
                int first = n * rate / 40 * channels;
                int end = Math.Min(frames, (n + 1) * rate / 40) * channels;
                double energy = 0;
                for (int j = first; j < end; j++)
                {
                    int offset = start + j * width;
                    double sample = width == 1 ? (wav[offset] - 128) / 128.0
                        : BitConverter.ToInt16(wav, offset + width - 2) / 32768.0;
                    energy += sample * sample;
                }
                levels[n] = Math.Sqrt(energy / (end - first));
                peak = Math.Max(peak, levels[n]);
            }
            for (int n = 0; n < levels.Length; n++)
                levels[n] = peak < .001 ? .4 + .32 * Math.Sin(n * .78)
                    : Math.Min(1, Math.Max(0, (levels[n] / peak - .025) * 1.65));
            return levels;
        }
    }
}
