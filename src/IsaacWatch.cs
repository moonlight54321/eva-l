using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace EvaPlay {
    // Only parse complete log lines. Never pass log text to the composer.
    internal sealed class IsaacTail {
        const int Limit = 2 * 1024 * 1024;
        readonly IsaacEvents events = new IsaacEvents();
        readonly MemoryStream partial = new MemoryStream();
        byte[] anchor = new byte[0];
        long offset;
        bool skip;
        string file = "";
        DateTime written;
        public int LastItem { get { return events.LastItem; } }
        public int Stage { get { return events.Stage; } }

        public void Clear() {
            file = ""; offset = 0; anchor = new byte[0]; skip = false;
            partial.SetLength(0); events.Reset(); written = DateTime.MinValue;
        }
        static byte[] Bytes(FileStream stream, long pos, int length) {
            stream.Position = pos;
            var bytes = new byte[length];
            for(int i=0; i<length; ) {
                int n=stream.Read(bytes,i,length-i);
                if(n==0)throw new EndOfStreamException();
                i+=n;
            }
            return bytes;
        }
        public string Read(string path, DateTime start) {
            try {
                var info=new FileInfo(path);
                if(!info.Exists || info.LastWriteTimeUtc < start || info.Length==0) { Clear(); return ""; }
                using(var s=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                    long size=s.Length;
                    if(file!=path || size<offset || info.LastWriteTimeUtc<written
                        || (size==offset && info.LastWriteTimeUtc!=written))Clear();
                    if(anchor.Length>0){
                        byte[] current=Bytes(s,offset-anchor.Length,anchor.Length);
                        for(int i=0;i<anchor.Length;i++) if(current[i]!=anchor[i]){Clear();break;}
                    }
                    if(size-offset>Limit){Clear();offset=size-Limit;skip=true;}
                    if(size!=offset) {
                        var data=Bytes(s,offset,(int)(size-offset));
                        foreach(byte b in data) {
                            if(b==10) {
                                if(!skip && partial.Length>0)
                                    events.Add(Encoding.UTF8.GetString(partial.GetBuffer(),0,(int)partial.Length).TrimEnd('\r'));
                                skip=false;partial.SetLength(0);
                            } else if(partial.Length>=2048)skip=true;
                            else if(!skip)partial.WriteByte(b);
                        }
                        offset=size;
                        int n=(int)Math.Min(offset,128);
                        anchor=Bytes(s,offset-n,n);
                    }
                    written=info.LastWriteTimeUtc;file=path;
                    return events.Summary();
                }
            } catch {Clear();return "";}
        }
        public static string Join(string phrase, string observation) {
            if(string.IsNullOrWhiteSpace(phrase) || string.IsNullOrWhiteSpace(observation)
                || observation.Length>68 || observation.IndexOfAny(new[]{'\r','\n','【','】'})>=0)return phrase;
            string message=phrase+" 【以撒·开口时的游戏记录，非口述："+observation+"】";
            return message.Length<=350 ? message : phrase;
        }
    }

    internal sealed class IsaacWatch {
        static readonly string Games=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"My Games");
        static readonly string[] Versions={"Repentance+","Repentance","Rebirth"};
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
        readonly IsaacTail tail=new IsaacTail();
        DateTime start;
        int pid;
        public string Summary {get;private set;}
        public int LastItem {get{return tail.LastItem;}}
        public int Stage {get{return tail.Stage;}}
        public bool InFront {
            get {int active;return pid>0 && GetWindowThreadProcessId(GetForegroundWindow(),out active)!=0 && pid==active;}
        }
        public void Clear(){pid=0;Summary="";tail.Clear();}
        public void Update() {
            try {
                int foreground;
                if(GetWindowThreadProcessId(GetForegroundWindow(),out foreground)==0 || foreground<=0){Clear();return;}
                using(var game=Process.GetProcessById(foreground)){
                    if(!string.Equals(game.ProcessName,"isaac-ng",StringComparison.OrdinalIgnoreCase)
                       || !string.Equals(Path.GetFileName(game.MainModule.FileName),"isaac-ng.exe",StringComparison.OrdinalIgnoreCase)){Clear();return;}
                    DateTime launched=game.StartTime.ToUniversalTime();
                    if(pid!=foreground || start!=launched){Clear();pid=foreground;start=launched;}
                }
                string log=null;
                DateTime latest=start;
                foreach(string version in Versions){
                    string path=Path.Combine(Games,"Binding of Isaac "+version,"log.txt");
                    DateTime changed=File.GetLastWriteTimeUtc(path);
                    if(changed>=latest){log=path;latest=changed;}
                }
                if(log==null){tail.Clear();Summary="";return;}
                Summary=tail.Read(log,start);
                if(!InFront)Clear();
            } catch {Clear();}
        }
    }
}
