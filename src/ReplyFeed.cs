using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace EvaPlay
{
    internal sealed class SpokenReplies {
        readonly Queue<string> replies=new Queue<string>();
        string progress;
        long progressAt;
        public bool Pending { get {return replies.Count>0 || progress!=null;} }
        public void Clear(){replies.Clear();progress=null;}
        public void Add(string text,bool final,long now){
            if(string.IsNullOrWhiteSpace(text))return;
            if(final){replies.Enqueue(text);progress=null;}
            else {progress=text;progressAt=now;}
        }
        public string Take(long now){
            if(replies.Count>0)return replies.Dequeue();
            string text=progress;progress=null;
            return now-progressAt<20000 ? text : null;
        }
    }

    // A single, user-selected JSONL file. No directory discovery, replay or output logs.
    internal sealed class ReplyFeed
    {
        private const int MaxLine = 256 * 1024;
        private const int MaxBatch = 2 * 1024 * 1024;
        private readonly string path;
        private readonly byte[] buffer = new byte[16384];
        private readonly byte[] line = new byte[MaxLine];
        private readonly JavaScriptSerializer parser =
            new JavaScriptSerializer { MaxJsonLength = MaxLine, RecursionLimit = 24 };
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private long position = -1;
        private int length;
        private bool discard;

        public ReplyFeed(string file)
        {
            if (string.IsNullOrWhiteSpace(file) ||
                !Regex.IsMatch(file, @"^[A-Za-z]:[\\/].+\.jsonl$", RegexOptions.IgnoreCase))
                throw new ArgumentException("需要指定本机会话的绝对路径", "file");
            path = Path.GetFullPath(file);
            Poll(); // Only establish the starting offset. An incomplete old record is old too.
        }

        private void StartAt(FileStream stream, long offset)
        {
            length = 0;
            position = offset;
            discard = false;
            if (offset == 0) return;
            stream.Position = offset - 1;
            discard = stream.ReadByte() != '\n';
        }

        public string Poll() { return Poll(null); }

        // The player consumes every message. Preview callers can still ask for just the latest.
        public string Poll(Action<string,bool> consume)
        {
            try
            {
                using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    long end = stream.Length;
                    if (position < 0 || position > end)
                    {
                        StartAt(stream, end);
                        return null;
                    }
                    if (position == end) return null;
                    if (end - position > MaxBatch) StartAt(stream, end - MaxBatch);
                    stream.Position = position;
                    string latest = null;
                    while (position < end)
                    {
                        int count = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, end - position));
                        if (count == 0) break;
                        position += count;
                        for (int i = 0; i < count; ++i)
                        {
                            byte next = buffer[i];
                            if (next == '\n')
                            {
                                if (!discard && length != 0)
                                {
                                    bool final;
                                    string answer = ReadMessage(out final);
                                    if (answer != null) {
                                        latest = answer;
                                        if(consume != null) consume(answer,final);
                                    }
                                }
                                discard = false;
                                length = 0;
                            }
                            else if (!discard)
                            {
                                if (length == MaxLine) discard = true;
                                else line[length++] = next;
                            }
                        }
                    }
                    return latest;
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static object Get(Dictionary<string, object> item, string key)
        {
            object result;
            return item != null && item.TryGetValue(key, out result) ? result : null;
        }

        private string ReadMessage(out bool final)
        {
            final = false;
            try
            {
                string json = Utf8.GetString(line, 0, length).TrimStart('\uFEFF');
                if (json.IndexOf("final_answer", StringComparison.Ordinal) < 0 && json.IndexOf("commentary", StringComparison.Ordinal) < 0) return null;
                var item = parser.DeserializeObject(json) as Dictionary<string, object>;
                if (Get(item, "type") as string != "response_item") return null;
                var msg = Get(item, "payload") as Dictionary<string, object>;
                if (Get(msg, "type") as string != "message" ||
                    Get(msg, "role") as string != "assistant" ||
                    (Get(msg, "phase") as string != "final_answer" && Get(msg, "phase") as string != "commentary")) return null;
                var blocks = Get(msg, "content") as object[];
                if (blocks == null) return null;
                StringBuilder text = new StringBuilder();
                foreach (object value in blocks)
                {
                    var block = value as Dictionary<string, object>;
                    if (Get(block, "type") as string != "output_text") continue;
                    string part = Get(block, "text") as string;
                    if (part != null) text.AppendLine(part);
                    if (text.Length > 12000) break;
                }
                final = Get(msg,"phase") as string == "final_answer";
                return Speakable(text.ToString());
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (FormatException) { return null; }
            catch (OverflowException) { return null; }
            catch (RegexMatchTimeoutException) { return null; }
        }

        private static string Replace(string s, string pattern, string replacement)
        {
            return Regex.Replace(s, pattern, replacement, RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(50));
        }

        // A line of stage directions, or an aside beside quoted dialogue, is silent.
        // For inline parentheses require an action cue, keeping units and explanations.
        private static readonly Regex ActionCue = new Regex(
            @"^(?:(?:小[龙龍]|我|她|Eva)?(?:轻轻|輕輕|悄悄|默默|偷偷|缓缓|乖乖|忽然|慢慢|故意|微微|小声|低声|忍不住|假装|一边|" +
            @"[歪侧回扭低抬][头頭]|[转轉]身|转过身|探头|歪着|凑近|[抬垂眨闭]眼|眨|点点?头|搖搖?頭|摇摇?头|[挥揮][挥揮]?手|[招摆抬伸]手|" +
            @"踮|捧|抱|牵|摸|拍|拉住|贴近|靠近|揉|捂|抿|嘟嘴|噘嘴|鼓起|喝了|咬了|[微轻偷坏大苦]?笑|轻咳|咳|叹气|叹了|深吸|停顿|" +
            @"沉默|脸红|眯|害羞|义正言辞|一本正经|若无其事|面不改色|挑眉|耸肩|低语|耳语|清嗓|打哈欠)|" +
            @"(?:小[龙龍]|尾巴|耳尖|脑袋|翅膀|龙尾|龙角).+|" +
            @"(?:smiles?|laughs?|nods?|sighs?|whispers?|grins?|winks?|blushes?|pauses?|waves?)\b)",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(50));

        private static bool IsDirection(string s, int start, int end)
        {
            string body = s.Substring(start + 1, end - start - 1).Trim();
            if (Regex.IsMatch(body, @"^(?:(?:注|备注|提示|说明)[：:]|[台臺][湾灣][时時][间間]|[\d+\-])")) return false;
            if (ActionCue.IsMatch(body)) return true;
            int before = start - 1, after = end + 1;
            while (before >= 0 && (s[before] == ' ' || s[before] == '\t')) --before;
            while (after < s.Length && (s[after] == ' ' || s[after] == '\t')) ++after;
            bool onLeft = before < 0 || "\r\n」』”".IndexOf(s[before]) >= 0;
            bool onRight = after == s.Length || "\r\n「『“".IndexOf(s[after]) >= 0;
            return onLeft && onRight && Regex.IsMatch(body, @"[\u3040-\u30ff\u3400-\u9fff]");
        }

        private static string WithoutDirections(string text)
        {
            int depth = 0, start = 0, keep = 0;
            var result = new StringBuilder();
            for (int i = 0; i < text.Length; ++i)
            {
                char c = text[i];
                if (c == '(' || c == '（')
                {
                    if (depth++ == 0) start = i;
                }
                else if ((c == ')' || c == '）') && depth > 0)
                {
                    if (--depth != 0 || !IsDirection(text, start, i)) continue;
                    result.Append(text, keep, start - keep);
                    keep = i + 1;
                }
            }
            if (depth > 0 && IsDirection(text, start, text.Length))
                return result.Append(text, keep, start - keep).ToString();
            return keep == 0 ? text : result.Append(text, keep, text.Length - keep).ToString();
        }

        private static string Speakable(string text)
        {
            if (text.Length > 12000) text = text.Substring(0, 12000);
            text = Replace(text, @"(?is)<oai-mem-citation>.*", "");
            text = Replace(text, @"(?s)(~~~|\x60{3}).*?(?:\1|$)", " ");
            text = Replace(text, @"\x60+[^\x60\r\n]*(?:\x60+|$)", " ");
            text = Replace(text, @"(?m)^(?:\t| {4}|\s{0,3}\|)[^\r\n]*", "");
            text = Replace(text, @"!\[[^\]\r\n]*\]\([^\r\n]*?\)(?=\s|$|[，。！？、])", " ");
            text = Replace(text, @"\[([^\]\r\n]+)\]\((?:<[^>\r\n]+>|[^()\r\n]|\([^()\r\n]*\))*\)", "$1");
            text = Replace(text, @"(?i)(?:[a-z]+://|www\.)[^\s<>，。！？、]+", "");
            text = Replace(text, @"(?:[A-Za-z]:[\\/]|\\\\|(?:^|\s)/(?=[\w.]))[^\r\n，。！？、<>]*", " ");
            text = Replace(text, @"<[^>\r\n]*>", " ");
            text = Replace(text, @"(?m)^[ \t]*(?:#{1,6}|[-+*>]+|\d+[.)、])[ \t]+", "");
            text = Replace(text, @"[*_~\[\]#|<>\\\x60]+", "");
            text = WithoutDirections(text);
            text = Replace(text, @"\s+", " ").Trim(' ', '，', ',', '-', '·');
            if (!Regex.IsMatch(text, @"[\p{L}\p{N}]")) return null;
            if (text.Length <= 90) return text;

            int stop = -1, pause = -1, sentences = 0;
            for (int i = 0; i < 90; i++)
            {
                char c = text[i];
                if ("。？！?!…".IndexOf(c) >= 0 || (c == '.' && char.IsWhiteSpace(text[i + 1])))
                {
                    stop = i + 1;
                    if (++sentences == 2) break;
                }
                else if (" ，、,；".IndexOf(c) >= 0) pause = i;
            }
            int n = stop > 0 ? stop : pause >= 12 ? pause : 90;
            if (char.IsHighSurrogate(text[n - 1])) n--;
            return text.Substring(0, n).Trim();
        }
    }
}
