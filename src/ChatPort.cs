using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace EvaPlay
{
    // Routes only an explicit selection. No recent-thread fallback, keyboard input or retries.
    internal sealed class ChatPort : IDisposable
    {
        const string Family = "OpenAI.Codex_2p2nqsd0c76g0";
        const string Unsupported = "请先打开受支持的 Windows 版 Codex";
        const string Unknown = "未确认入队，请先查看 Codex，不会重发";
        const string Queued = "已排队，未确认唤醒，请查看 Codex";
        const string Cancelled = "已取消";
        const int MaxHeader = 1024 * 1024;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
        static readonly Regex Rollout = new Regex(
            @"^rollout-[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}-[0-9]{2}-[0-9]{2}-([0-9a-fA-F-]{36})\.jsonl\z",
            RegexOptions.CultureInvariant);

        sealed class Request { public volatile bool Cancel; }
        sealed class Target { public string Home, Id; }
        sealed class Desktop { public string Cli, Alias; }

        readonly object gate = new object();
        Request active;
        bool disposed;

        public ChatPort() {}
        public bool Busy { get { lock (gate) return active != null; } }

        [StructLayout(LayoutKind.Sequential)]
        struct FileInfoNative
        {
            public uint Attributes, CreatedLow, CreatedHigh, AccessLow, AccessHigh,
                        WriteLow, WriteHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll")]
        static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoNative info);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint size, uint flags);

        // Check syntax before any I/O, including for CODEX_HOME. Reject UNC paths,
        // drive-relative / device paths, ADS, dot components and Win32 truncation.
        static string LocalPath(string input)
        {
            if (String.IsNullOrWhiteSpace(input)) return null;
            string path = input.Replace('/', '\\');
            if (!Regex.IsMatch(path, @"^[A-Za-z]:\\") || path.IndexOf(':', 2) >= 0) return null;
            foreach (string part in path.Substring(3).Split('\\'))
                if (part.Length == 0 || part.EndsWith(".", StringComparison.Ordinal) ||
                    part.EndsWith(" ", StringComparison.Ordinal)) return null;
            if (!Same.Equals(path, Path.GetFullPath(path)) ||
                new DriveInfo(path.Substring(0, 3)).DriveType != DriveType.Fixed) return null;
            return path;
        }

        static bool NoLinks(string path, string trustedRoot = null)
        {
            var parts = new Stack<string>();
            for (string p = path; p != null && !Same.Equals(p, trustedRoot); p = Path.GetDirectoryName(p))
                parts.Push(p);
            foreach (string p in parts)
                if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0) return false;
            return true;
        }

        static string Home(string raw)
        {
            try
            {
                if (String.IsNullOrWhiteSpace(raw)) return null;
                string home = LocalPath(raw.TrimEnd('/', '\\'));
                if (home == null) return null;
                string sessions = Path.Combine(home, "sessions");
                return NoLinks(sessions) && Directory.Exists(sessions) ? home : null;
            }
            catch { return null; }
        }

        static IEnumerable<string> Homes()
        {
            string configured = Home(Environment.GetEnvironmentVariable("CODEX_HOME"));
            if (configured != null) yield return configured;
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (String.IsNullOrEmpty(profile)) yield break;
            string standard = Home(Path.Combine(profile, ".codex"));
            if (standard != null && !Same.Equals(standard, configured)) yield return standard;
        }

        internal static string SessionsDirectory
        {
            get
            {
                foreach (string home in Homes()) return Path.Combine(home, "sessions");
                return null;
            }
        }

        // Read only the first complete JSONL record, with a fixed upper bound.
        static bool HeaderMatches(FileStream stream, Guid id)
        {
            var block = new byte[4096];
            using (var line = new MemoryStream())
            {
                int n;
                while (line.Length < MaxHeader && (n = stream.Read(block, 0, block.Length)) > 0)
                {
                    int end = Array.IndexOf(block, (byte)'\n', 0, n);
                    line.Write(block, 0, end < 0 ? n : end);
                    if (end >= 0) break;
                }
                if (line.Length == 0 || line.Length >= MaxHeader) return false;
                string json = Utf8.GetString(line.GetBuffer(), 0, (int)line.Length).TrimStart('\uFEFF');
                var parser = new JavaScriptSerializer { MaxJsonLength = MaxHeader, RecursionLimit = 32 };
                var item = parser.DeserializeObject(json) as Dictionary<string, object>;
                if (item == null || item["type"] as string != "session_meta") return false;
                var payload = item["payload"] as Dictionary<string, object>;
                Guid meta;
                return payload != null && Guid.TryParseExact(payload["id"] as string, "D", out meta) && meta == id;
            }
        }

        static Target Resolve(string input)
        {
            try
            {
                string file = LocalPath(input);
                if (file == null) return null;
                Match m = Rollout.Match(Path.GetFileName(file));
                Guid id;
                if (!m.Success || !Guid.TryParseExact(m.Groups[1].Value, "D", out id) || id == Guid.Empty)
                    return null;
                foreach (string home in Homes())
                {
                    string root = Path.Combine(home, "sessions") + "\\";
                    if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!NoLinks(file)) return null;
                    using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        FileInfoNative info;
                        var finalPath = new StringBuilder(1024);
                        uint count = GetFinalPathNameByHandleW(stream.SafeFileHandle, finalPath,
                                                               (uint)finalPath.Capacity, 0);
                        if (count == 0 || count >= finalPath.Capacity ||
                            !Same.Equals(finalPath.ToString(), @"\\?\" + file) ||
                            !GetFileInformationByHandle(stream.SafeFileHandle, out info) || info.Links != 1 ||
                            !HeaderMatches(stream, id)) return null;
                    }
                    return new Target { Home = home, Id = id.ToString("D") };
                }
            }
            catch { /* Missing, inaccessible, malformed or concurrently replaced. */ }
            return null;
        }

        internal static bool IsSession(string path) { return Resolve(path) != null; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int GetPackageFullName(IntPtr process, ref uint count, StringBuilder name);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int GetPackagePathByFullName(string name, ref uint count, StringBuilder path);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
                                                uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll")]
        static extern bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr input, int inputSize,
                                           byte[] output, int capacity, out int length, IntPtr overlapped);

        // Verify the package-specific Windows execution alias, including its registered target.
        // Unknown alias layouts fail closed. Never search PATH, current directory or a repository.
        static bool AliasMatches(string alias, string executable)
        {
            using (var file = CreateFileW(alias, 0, 7, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero))
            {
                int length;
                var bytes = new byte[16384];
                if (file.IsInvalid ||
                    !DeviceIoControl(file, 0x900A8, IntPtr.Zero, 0, bytes, bytes.Length, out length, IntPtr.Zero) ||
                    length <= 12 || BitConverter.ToUInt32(bytes, 0) != 0x8000001b) return false;
                string[] fields = Encoding.Unicode.GetString(bytes, 12, length - 12).Split('\0');
                return fields.Length >= 3 && fields[0] == Family && fields[1] == Family + "!App" &&
                       Same.Equals(fields[2], executable);
            }
        }

        static Desktop FindDesktop()
        {
            int session;
            using (var self = Process.GetCurrentProcess()) session = self.SessionId;
            foreach (string name in new[] { "ChatGPT", "Codex" })
            {
                Process[] apps = Process.GetProcessesByName(name);
                try
                {
                    foreach (Process app in apps)
                    {
                        try
                        {
                            if (app.SessionId != session || app.MainWindowHandle == IntPtr.Zero) continue;
                            uint size = 256;
                            var package = new StringBuilder((int)size);
                            if (GetPackageFullName(app.Handle, ref size, package) != 0 ||
                                !Regex.IsMatch(package.ToString(),
                                    @"^OpenAI\.Codex_[0-9.]+_(?:x64|arm64|x86)__2p2nqsd0c76g0\z")) continue;
                            size = 1024;
                            var location = new StringBuilder((int)size);
                            if (GetPackagePathByFullName(package.ToString(), ref size, location) != 0) continue;
                            string dir = Path.Combine(location.ToString(), "app");
                            string exe = Path.Combine(dir, name + ".exe");
                            string cli = Path.Combine(dir, @"resources\codex.exe");
                            // MSIX mounts the package itself as a reparse point on some systems.
                            if (!Same.Equals(app.MainModule.FileName, exe) || !File.Exists(cli) ||
                                !NoLinks(cli, location.ToString())) continue;
                            string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                                        @"Microsoft\WindowsApps", Family, "chatgpt-desktop.exe");
                            if (AliasMatches(alias, exe)) return new Desktop { Cli = cli, Alias = alias };
                        }
                        catch { /* Only a matching, accessible packaged desktop can be used. */ }
                    }
                }
                finally { foreach (Process app in apps) app.Dispose(); }
            }
            return null;
        }

        static string Quote(string value)
        {
            var result = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in value)
            {
                if (c == '\\') { ++slashes; continue; }
                result.Append('\\', c == '"' ? 2 * slashes + 1 : slashes);
                result.Append(c);
                slashes = 0;
            }
            return result.Append('\\', 2 * slashes).Append('"').ToString();
        }

        static ProcessStartInfo Command(Desktop app, Target target, string message)
        {
            bool wake = message == null;
            string args = wake ? "codex://threads/wake/" + target.Id :
                "queue --thread " + target.Id + " " + Quote("--message=" + message);
            var start = new ProcessStartInfo(wake ? app.Alias : app.Cli, args) {
                WorkingDirectory = Path.GetDirectoryName(app.Cli), UseShellExecute = false,
                CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
            };
            var env = start.EnvironmentVariables;
            env.Remove("OPENAI_API_KEY");
            env.Remove("CODEX_API_KEY");
            if (!Same.Equals(Home(env["CODEX_HOME"]), target.Home)) env.Remove("CODEX_ELECTRON_USER_DATA_PATH");
            env["CODEX_HOME"] = env["CODEX_SQLITE_HOME"] = target.Home;
            string ui = env["CODEX_ELECTRON_USER_DATA_PATH"];
            if (wake && !String.IsNullOrWhiteSpace(ui))
                start.Arguments = Quote("--user-data-dir=" + ui) + " " + args;
            return start;
        }

        // Stop waiting for the desktop on cancellation. Only the one-shot CLI helper may be stopped.
        static bool Run(Request request, ProcessStartInfo start, bool helper)
        {
            if (request.Cancel) return false;
            using (var process = Process.Start(start))
            {
                if (process == null) return false;
                var time = Stopwatch.StartNew();
                while (!process.WaitForExit(75))
                {
                    if (!request.Cancel && time.ElapsedMilliseconds < 8500) continue;
                    if (helper) try { process.Kill(); } catch {}
                    return false;
                }
                return process.ExitCode == 0;
            }
        }

        static string Submit(Request request, string path, string text)
        {
            if (request.Cancel) return Cancelled;
            if (String.IsNullOrWhiteSpace(text)) return "请输入消息";
            if (text.Length > 12000) return "消息太长，请分段发送";
            if (text.IndexOf('\0') >= 0) return "消息里有无效字符";
            try { Utf8.GetByteCount(text); }
            catch (EncoderFallbackException) { return "消息里有无效字符"; }
            Target target = Resolve(path);
            if (target == null) return "请选择自己的有效 Codex 会话";
            if (request.Cancel) return Cancelled;
            Desktop app;
            try { app = FindDesktop(); }
            catch { return Unsupported; }
            if (app == null) return Unsupported;
            if (request.Cancel) return Cancelled;
            bool queued = false;
            try
            {
                queued = Run(request, Command(app, target, text), true);
                if (!queued) return Unknown;
                if (request.Cancel) return Queued;
                Desktop current = FindDesktop();
                if (current == null || !Same.Equals(current.Cli, app.Cli)) return Queued;
                return Run(request, Command(current, target, null), false) ? String.Empty : Queued;
            }
            catch { return queued ? Queued : Unknown; }
        }

        public void Send(string sessionPath, string text, Action<string> done)
        {
            var request = new Request();
            string error = null;
            lock (gate)
            {
                if (disposed) error = "会话连接已关闭";
                else if (active != null) error = "正在发送上一条消息";
                else active = request;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                if (error == null)
                {
                    try { error = Submit(request, sessionPath, text); }
                    catch { error = Unknown; }
                    finally { lock (gate) active = null; }
                }
                if (done != null) done(error);
            });
        }

        public void Cancel()
        {
            lock (gate) if (active != null) active.Cancel = true;
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                if (active != null) active.Cancel = true;
            }
        }
    }
}
