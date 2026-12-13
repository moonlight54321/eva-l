using System;
using System.Globalization;
using System.Speech.Recognition;

namespace EvaPlay
{
    internal sealed class MicPort : IDisposable
    {
        readonly object gate = new object();
        readonly WeakReference lastResult = new WeakReference(null);
        SpeechRecognitionEngine engine;
        Action<string> text, error;
        bool active, muted, disposed;
        string language = "";

        public MicPort() { }

        // Active tracks the user's opt-in, including temporary pauses.
        public bool Active { get { lock (gate) return active; } }
        public string Language { get { lock (gate) return language; } }

        public void Start(Action<string> onText, Action<string> onError)
        {
            if (onText == null) throw new ArgumentNullException("onText");
            if (onError == null) throw new ArgumentNullException("onError");
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("MicPort");
                if (active) return;
                text = onText;
                error = onError;
                active = true;
                if (!muted) Listen();
            }
        }

        public void SetMuted(bool muted)
        {
            lock (gate)
            {
                if (disposed || this.muted == muted) return;
                this.muted = muted;
                if (!active) return;
                if (muted) Release();
                else Listen();
            }
        }

        static SpeechRecognitionEngine CreateEngine()
        {
            var installed = SpeechRecognitionEngine.InstalledRecognizers();
            if (installed.Count == 0) throw new InvalidOperationException();
            try
            {
                var ui = CultureInfo.CurrentUICulture;
                string preferred = ui.TwoLetterISOLanguageName == "zh" ? ui.Name : "zh-CN";
                RecognizerInfo chinese = null;
                foreach (var info in installed)
                {
                    if (info.Culture.TwoLetterISOLanguageName != "zh") continue;
                    if (info.Culture.Name == preferred) return new SpeechRecognitionEngine(info);
                    if (chinese == null) chinese = info;
                }
                return chinese == null ? new SpeechRecognitionEngine() : new SpeechRecognitionEngine(chinese);
            }
            finally
            {
                foreach (var info in installed) info.Dispose();
            }
        }

        void Listen()
        {
            string message = "未找到可用的 Windows 本地语音识别器，请在语言选项中安装语音识别包";
            try
            {
                engine = CreateEngine();
                language = engine.RecognizerInfo.Culture.Name;
                message = "无法加载 " + language + " 本地听写，请检查 Windows 语音识别包是否完整";
                engine.LoadGrammar(new DictationGrammar());
                engine.SpeechRecognized += Recognized;
                engine.RecognizeCompleted += Completed;
                message = "无法启动听写，请检查默认麦克风和桌面应用的麦克风权限";
                engine.SetInputToDefaultAudioDevice();
                engine.RecognizeAsync(RecognizeMode.Multiple);
            }
            catch (Exception)
            {
                Fail(message);
            }
        }

        void Recognized(object sender, SpeechRecognizedEventArgs e)
        {
            lock (gate)
            {
                if (sender != engine || !active || muted || e.Result == null) return;
                if (ReferenceEquals(lastResult.Target, e.Result)) return;
                string phrase = e.Result.Text;
                if (string.IsNullOrWhiteSpace(phrase)) return;
                // Avoid retaining the audio or suppressing a new utterance with the same words.
                lastResult.Target = e.Result;
                text(phrase.Trim());
            }
        }

        void Completed(object sender, RecognizeCompletedEventArgs e)
        {
            lock (gate)
            {
                if (sender == engine && active && !muted)
                    Fail("本地听写已中断，请检查麦克风后重新开启");
            }
        }

        void Fail(string message)
        {
            var notify = error;
            Stop();
            if (notify != null) notify(message);
        }

        void Release()
        {
            var old = engine;
            // Invalidate queued events before cancellation. Resume uses a fresh engine.
            engine = null;
            lastResult.Target = null;
            if (old == null) return;
            old.SpeechRecognized -= Recognized;
            old.RecognizeCompleted -= Completed;
            try { old.RecognizeAsyncCancel(); }
            catch (Exception) { /* May already have stopped or lost its input device. */ }
            try { old.Dispose(); }
            catch (Exception) { /* The device can disappear during teardown. */ }
        }

        public void Stop()
        {
            lock (gate)
            {
                active = muted = false;
                language = "";
                text = error = null;
                Release();
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                Stop();
            }
        }
    }
}
