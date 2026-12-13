using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;
using Path=System.IO.Path;
using Timer=System.Windows.Threading.DispatcherTimer;
namespace EvaPlay {
internal sealed partial class Companion : Window {
    static readonly string Base=AppDomain.CurrentDomain.BaseDirectory;
    static string FileAt(string file){return Path.Combine(Base,file);}
    static string Asset(string file){return FileAt(@"assets\"+file);}
    static readonly string Data=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EvaL.Desktop");
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd,int n);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd,int n,int style);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Drawing.Point pos);
    readonly Stopwatch clock=Stopwatch.StartNew();
    long Now {get{return clock.ElapsedMilliseconds;}}
    static Brush BrushOf(string v){var b=(SolidColorBrush)new BrushConverter().ConvertFrom(v);b.Freeze();return b;}
    static readonly Brush Ink=BrushOf("#3B3653"), Accent=BrushOf("#796396"), Dim=BrushOf("#70677D");
    static DropShadowEffect Shadow(double r,double d,double a) {
        return new DropShadowEffect{BlurRadius=r,ShadowDepth=d,Direction=270,Color=Color.FromRgb(42,32,65),Opacity=a};
    }
    static TextBlock Text(string s,double size, Brush brush) {
        return new TextBlock{Text=s,FontSize=size,Foreground=brush,FontWeight=FontWeights.Medium,VerticalAlignment=VerticalAlignment.Center};
    }
    static void Put(Canvas c,UIElement u,double x,double y){c.Children.Add(u);Canvas.SetLeft(u,x);Canvas.SetTop(u,y);}
    readonly Canvas stage=new Canvas{Width=252,Height=304};
    readonly Canvas body=new Canvas{Width=192,Height=208};
    readonly Image sprite=new Image{Width=192,Height=208,IsHitTestVisible=false};
    readonly System.Windows.Shapes.Ellipse mouth=new System.Windows.Shapes.Ellipse{Width=5.2,Height=3,Fill=BrushOf("#BE804F61"),IsHitTestVisible=false,Visibility=Visibility.Collapsed};
    readonly BitmapSource[,] sheet=new BitmapSource[9,8];
    readonly TextBlock words=Text("",13,Ink), number=Text("Eva L",12,Ink), glyph=Text("",13,Accent);
    readonly Border bubble=new Border(), bar=new Border(), sound=new Border(), usage=new Border();
    readonly StackPanel row=new StackPanel{Orientation=Orientation.Horizontal};
    readonly Timer frame=new Timer(), logic=new Timer();
    readonly JavaScriptSerializer json=new JavaScriptSerializer();
    readonly MediaPlayer player=new MediaPlayer();
    readonly VoicePort voice=new VoicePort();
    readonly MicPort mic=new MicPort();
    readonly ChatPort chat=new ChatPort();
    readonly string[] clips={"line0","line1","line2","line3","line4","line5"};
    readonly string[] captions={"嗨，我是 Eva\n今天想玩什么呀？","不着急，我们再试一次。","好了，我在这儿，陪你慢慢玩。","打得真漂亮！","休息一下吧，记得喝口水呀。","晚安，今天也辛苦了。"};
    bool playing,press,dragging,barVisible=true,preview,hasVoice,paused,closing;
    string lastPhase="idle",spoken="",statePath=Path.Combine(Data,"preferences.json");
    string chatPath="";
    int turn,action=3,oldKey=-1;
    long actionStart,actionEnd=1350,bubbleUntil,clipStart,feedTime;
    double size=1.05,originX,originY,px=1;
    Drawing.Point start;
    byte[] pcm;
    int pcmStart,rate;
    Forms.NotifyIcon tray;
    ReplyFeed feed;
    [STAThread] public static void Main(string[] args) {
        bool test=args.Contains("--preview");
        bool fresh;
        using(var gate=new System.Threading.Mutex(true,test?@"Local\EvaL.Public.Preview":@"Local\EvaL.Public",out fresh)){
            if(!fresh){if(!test)MessageBox.Show("小龙已经在运行了，可以从通知区域点开她","Eva L");return;}
            try{
                if(!test)Directory.CreateDirectory(Data);
                var app=new Application();
                app.ShutdownMode=ShutdownMode.OnMainWindowClose;
                app.Run(new Companion(test,args.Contains("--quiet-test")));
            }catch(Exception ex){
                if(test)Console.Error.WriteLine(ex);
                else MessageBox.Show("启动失败，请将压缩包完整解压到可读目录，保留 assets 文件夹\n"+ex.Message,"Eva L");
                Environment.ExitCode=1;
            }
        }
    }
    Companion(bool test,bool silent) {
        preview=test;
        Title="Eva L · 桌面陪伴";AllowsTransparency=true;WindowStyle=WindowStyle.None;
        Background=null;ShowActivated=false;ShowInTaskbar=false;ResizeMode=ResizeMode.NoResize;
        Topmost=!test;FontFamily=new FontFamily("Microsoft YaHei UI");UseLayoutRounding=true;
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        WindowStartupLocation=WindowStartupLocation.Manual;
        var source=new BitmapImage();
        source.BeginInit();source.CacheOption=BitmapCacheOption.OnLoad;source.UriSource=new Uri(Asset("eva.png"));source.EndInit();source.Freeze();
        for(int r=0;r<9;r++)for(int i=0;i<8;i++){var tile=new CroppedBitmap(source,new Int32Rect(192*i,208*r,192,208));tile.Freeze();sheet[r,i]=tile;}
        var outer=new Viewbox{Stretch=Stretch.Uniform,Child=stage};
        Content=outer;
        BuildUI(); Restore();LayoutArt();
        SourceInitialized+=(s,e)=>{
            var hwnd=new WindowInteropHelper(this).Handle;
            SetWindowLong(hwnd,-20,GetWindowLong(hwnd,-20)|0x08000080);
            px=PresentationSource.FromVisual(this).CompositionTarget.TransformToDevice.M11;
        };
        player.MediaEnded+=(s,e)=>{playing=false;player.Close();};
        player.MediaFailed+=(s,e)=>{playing=false;Show("播放设备暂时不可用",4200);};
        Loaded+=(s,e)=>{
            if(test){
                Directory.CreateDirectory(FileAt("tests"));Snapshot();look=Look.Closer;LayoutArt();OpenPanel();
                if(silent){CheckMedia();return;} Close();return;
            }
            Tray();
            frame.Interval=TimeSpan.FromMilliseconds(55); frame.Tick+=(a,b)=>Animate();frame.Start();
            logic.Interval=TimeSpan.FromMilliseconds(120);logic.Tick+=(a,b)=>Poll();logic.Start();
            Show("轻点我，听我说话\n右键可以换造型",5500);
        };
        Closed+=(s,e)=>{
            closing=true;frame.Stop();logic.Stop();Save();ClosePanel();Disconnect();
            mic.Dispose();chat.Dispose();voice.Dispose();player.Close();
            if(tray!=null){tray.Visible=false;tray.Dispose();}
        };
    }
    void BuildUI(){
        Put(stage,body,30,53);Put(body,sprite,0,0);Put(body,mouth,95,82);
        RenderOptions.SetBitmapScalingMode(sprite,BitmapScalingMode.HighQuality);
        body.Effect=Shadow(5,2,.24);
        BuildArt();
        touch=new Border{Width=106,Height=165,CornerRadius=new CornerRadius(42),Background=Brushes.Transparent,Cursor=Cursors.Hand};
        Put(body,touch,43,35);
        touch.ToolTip="轻点说话 · 再点打断\n拖动换位置 · 右键打开菜单";
        touch.MouseLeftButtonDown+=(s,e)=>{
            if(e.ClickCount==2){Act(4,740);e.Handled=true;return;}
            GetCursorPos(out start);originX=Left;originY=Top;press=true;dragging=false;touch.CaptureMouse();e.Handled=true;
        };
        touch.MouseMove+=(s,e)=>{
            if(!press)return;Drawing.Point p;GetCursorPos(out p);var x=(p.X-start.X)/px;var y=(p.Y-start.Y)/px;
            if(!dragging && Math.Abs(x)+Math.Abs(y)<5)return;
            dragging=true;Left=originX+x;Top=originY+y;
        };
        touch.MouseLeftButtonUp+=(s,e)=>{
            if(!press)return;bool moved=dragging;press=false;touch.ReleaseMouseCapture();
            if(moved){dragging=false;Clamp();Save();Act(4,720);} else if(IsBusy()){StopAudio();Act(0,600);Show("嗯，我听着呢",1900);}else Greeting();
            e.Handled=true;
        };
        touch.LostMouseCapture+=(s,e)=>{press=false;dragging=false;};
        words.TextAlignment=TextAlignment.Center;words.TextWrapping=TextWrapping.Wrap;words.MaxWidth=205;words.LineHeight=19;
        bubble.Child=words;bubble.Padding=new Thickness(13,7,13,8);
        bubble.Background=BrushOf("#FCFFFCFA");bubble.BorderBrush=BrushOf("#D5EBDEEF");bubble.BorderThickness=new Thickness(1);
        bubble.CornerRadius=new CornerRadius(14,14,14,4);bubble.Effect=Shadow(10,3,.20);
        bubble.Visibility=Visibility.Collapsed;bubble.Cursor=Cursors.Hand;
        bubble.MouseLeftButtonUp+=(s,e)=>{StopAudio();HideText();};
        Put(stage,bubble,20,0);
        bar.CornerRadius=new CornerRadius(16);bar.Height=29;bar.MinWidth=158;row.HorizontalAlignment=HorizontalAlignment.Center;bar.Background=BrushOf("#FBFFFCFE");
        bar.BorderBrush=BrushOf("#ECE0D6EA");bar.BorderThickness=new Thickness(1);bar.Effect=Shadow(8,2,.25);
        var star=Text("✦",14,BrushOf("#BC9555"));star.FontFamily=new FontFamily("Segoe UI Symbol");
        var stats=new StackPanel{Orientation=Orientation.Horizontal};stats.Children.Add(star);stats.Children.Add(number);number.Margin=new Thickness(5,0,0,0);
        usage.Child=stats; usage.Padding=new Thickness(7,0,9,0);usage.Cursor=Cursors.Hand;usage.Background=Brushes.Transparent;
        usage.ToolTip="打开陪伴面板 · 朗读、对话与音色";usage.MouseLeftButtonUp+=(s,e)=>{OpenPanel();e.Handled=true;};
        glyph.FontFamily=new FontFamily("Segoe MDL2 Assets");glyph.Text="\uE720";glyph.HorizontalAlignment=HorizontalAlignment.Center;
        sound.Child=glyph;sound.Width=27;sound.Height=23;sound.Margin=new Thickness(0,1,2,1);sound.CornerRadius=new CornerRadius(13);
        sound.Cursor=Cursors.Hand; sound.MouseLeftButtonUp+=(s,e)=>{ToggleSpeaker();e.Handled=true;};
        row.Children.Add(usage);row.Children.Add(sound);bar.Child=row;
        Put(stage,bar,64,257);BuildEar();UpdateToggle();
        MouseRightButtonUp+=(s,e)=>{Menu();e.Handled=true;};
        MouseWheel+=(s,e)=>{if(Keyboard.Modifiers==ModifierKeys.Control){Resize(size+Math.Sign(e.Delta)*.1);e.Handled=true;}};
    }
    void Centre(FrameworkElement el){
        el.Measure(new Size(242,304));Canvas.SetLeft(el,Math.Round((252-el.DesiredSize.Width)/2));
    }
    void Show(string s,long ms){
        if(paused)return;

        words.Text=s;words.FontSize=(s.Length>27?12.5:14);words.MaxHeight=59;
        bubble.Visibility=Visibility.Visible;Centre(bubble);
        Canvas.SetTop(bubble,Math.Max(0,69-bubble.DesiredSize.Height));bubbleUntil=Now+ms;
    }
    void HideText(){bubbleUntil=0;bubble.Visibility=Visibility.Collapsed;}
    void Act(int rowId,int ms){action=rowId;actionStart=Now;actionEnd=Now+ms;}
    void Frame(int r,int col){
        int id=r*8+col;
        if(oldKey==id)return;
        oldKey=id; sprite.Source=sheet[r,col];
    }
    readonly Random blinks=new Random();
    long nextBlink=2700,openEyes;
    bool Blink(long now){
        if(now>=nextBlink){
            openEyes=now+blinks.Next(104,143);
            nextBlink=now+blinks.Next(2900,6900);
        }
        return now<openEyes;
    }
    void Animate(){
        long t=Now;
        SyncInput();
        if(t>=bubbleUntil && bubble.IsVisible)HideText();
        bool talk=playing || voice.Phase=="playing";
        mouth.Visibility=Visibility.Collapsed;
        if(playing && t-clipStart>8500){playing=false;player.Close();}
        if(!full){Expression(t,talk);return;}
        if(talk){
            int idx=Blink(t)?3:0;
            Frame(0,idx);
            double loud=playing?Level():voice.Level;
            if(loud>.07){
                double h=1.6+3.7*Math.Min(1,loud);
                mouth.Height=h; mouth.Width=4.4+loud;Canvas.SetLeft(mouth,new int[]{97,97,98,97,97,96}[idx]-mouth.Width*.5);
                Canvas.SetTop(mouth,84-h*.36);mouth.Visibility=Visibility.Visible;
            }
        }else if(dragging)Frame(6,(int)(t/145%6));
        else if(t<actionEnd){
            int[] counts={6,8,8,4,5,8,6,6,6};
            int i=(int)((t-actionStart)*counts[action]/Math.Max(1,actionEnd-actionStart));
            Frame(action,Math.Max(0,Math.Min(i,counts[action]-1)));
        }else if(hasVoice && (voice.Phase=="loading"||voice.Phase=="generating")) Frame(7,(int)(t/185%6));
        else{
            Frame(0,Blink(t)?3:0);
        }
    }

    double Level(){
        if(pcm==null || pcmStart<=0)return 0;
        int i=pcmStart+2*(int)(player.Position.TotalSeconds*rate);
        int j=Math.Min(pcm.Length-1,i+rate/12);double e=0;int n=0;
        for(;i<j;i+=8){double v=BitConverter.ToInt16(pcm,i)/32768.0;e+=v*v;n++;}
        return Math.Max(0,Math.Min(1,(Math.Sqrt(e/Math.Max(n,1))-.006)*15));
    }
    bool IsBusy(){return playing || (hasVoice && voice.Phase!="idle" && voice.Phase!="error");}
    void StopAudio(){replies.Clear();playing=false;player.Close();hasVoice=false;voice.Cancel();lastPhase="idle";}
    void Greeting(){
        if(paused || closing)return;
        StopAudio();int k=turn++%clips.Length;
        try{
            string path=Asset(clips[k]+".wav");
            pcm=File.ReadAllBytes(path);rate=BitConverter.ToInt32(pcm,24);pcmStart=-1;
            for(int i=12;i<pcm.Length-8;){
                if(BitConverter.ToInt32(pcm,i)==0x61746164){pcmStart=i+8;break;}
                i+=8+BitConverter.ToInt32(pcm,i+4);
            }
            Show(captions[k],(int)(1700+500.0*(pcm.Length-pcmStart)/rate));
            if(!speaker&&!preview){Act(3,900);return;}playing=true;SyncInput();clipStart=Now;player.Open(new Uri(path));player.Volume=preview?0:.88;player.Play();
        }catch{playing=false;Show("找不到这一句的录音",3200);}
    }
    string Brief(string sentence){
        if(sentence.Length<=30)return sentence;
        int cut=sentence.LastIndexOfAny(new[]{'，','。','？','！','\n',' '},29);
        if(cut<10)cut=29;
        if(char.IsHighSurrogate(sentence[cut-1]))cut--;
        return sentence.Substring(0,cut).TrimEnd()+"…";
    }
    readonly SpokenReplies replies=new SpokenReplies();
    void BeginLine(string text){
        if(!speaker){Show(Brief(text),5400);return;}
        lastPhase="pending";spoken=text;hasVoice=true;
        SyncInput();voice.Say(text);Show(Brief(text),9000);
    }
    void Poll(){
        long t=Now;
        if(isaac!=null)PollGame(t);
        if(feed!=null && !paused && t>=feedTime){
            feedTime=t+240;
            try{
                if(!File.Exists(chatPath)){Disconnect();Notify("会话文件不可用，请重新选择");return;}
                feed.Poll((text,final)=>{if(final || progress)replies.Add(text,final,t);});
            }catch{Disconnect();Notify("会话读取中断，请重新连接");}
        }
        if(!hasVoice && !playing && replies.Pending && feed!=null && !paused){
            string next=replies.Take(t);
            if(next!=null){SetTranscript(next);BeginLine(next);}
        }
        if(!hasVoice)return;
        string p=voice.Phase;
        if(p==lastPhase)return;
        lastPhase=p;
        if(p=="error"){hasVoice=false;Notify(voice.Error??"暂时无法朗读");return;}
        if(p=="playing")Show(Brief(spoken),60000);
        if(p=="idle"){hasVoice=false;bubbleUntil=t+1700;}
    }
    void Item(ContextMenu menu,string label,Action act,bool? on=null){
        var option=new MenuItem{Header=label,Padding=new Thickness(8,5,12,5)};
        if(on!=null){option.IsCheckable=true;option.IsChecked=on.Value;}
        option.Click+=(s,e)=>act();menu.Items.Add(option);
    }
    void Menu(){
        var m=new ContextMenu{FontFamily=FontFamily,FontSize=13,Foreground=Ink,Placement=System.Windows.Controls.Primitives.PlacementMode.MousePoint};
        Item(m,IsBusy()?"打断":"跟我打个招呼",()=>{if(IsBusy()){StopAudio();HideText();}else Greeting();});
        Item(m,"陪伴面板…",OpenPanel);
        Item(m,"开启声音",ToggleSpeaker,speaker);
        Item(m,"麦克风",ToggleMicrophone,mic.Active);
        Item(m,"以撒 · 游戏记录",()=>IsaacMode(isaac==null),isaac!=null);
        m.Items.Add(new Separator());
        if(closerCel!=null)Item(m,"靠近一点",()=>ChooseLook(Look.Closer),look==Look.Closer);
        Item(m,"托腮听你说",()=>ChooseLook(Look.Portrait),look==Look.Portrait);
        Item(m,"软线小龙 · 全身",()=>ChooseLook(Look.Full),full);
        Item(m,"显示控制栏",()=>{if(barVisible)StopMic();barVisible=!barVisible;bar.Visibility=barVisible?Visibility.Visible:Visibility.Collapsed;Centre(bar);Save();},barVisible);
        Item(m,"始终置顶",()=>{Topmost=!Topmost;Save();},Topmost);
        Item(m,"小一点",()=>Resize(size-.12));
        Item(m,"大一点",()=>Resize(size+.12));
        m.Items.Add(new Separator());
        Item(m,"收进托盘并暂停朗读",Minimise);
        Item(m,"退出陪玩",()=>Close());
        m.IsOpen=true;
    }
    void Minimise(){if(isaac!=null)IsaacMode(false);ClosePanel();Disconnect();HideText();paused=true;frame.Stop();logic.Stop();Hide();}
    void BringBack(){paused=false;Show();Clamp();frame.Start();logic.Start();Act(3,1100);}
    void Tray(){
        tray=new Forms.NotifyIcon{Text="Eva L · 桌面陪伴",Icon=Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location)};
        var m=new Forms.ContextMenuStrip();
        m.Items.Add("显示小龙",null,(s,e)=>BringBack());
        m.Items.Add("收起并暂停",null,(s,e)=>Minimise());
        m.Items.Add("退出陪玩",null,(s,e)=>Close());
        tray.ContextMenuStrip=m;tray.MouseClick+=(s,e)=>{if(e.Button==Forms.MouseButtons.Left){if(IsVisible)Minimise();else BringBack();}};tray.Visible=true;
    }
    class Pref {public bool? speaker{get;set;}public string selected{get;set;}public string service{get;set;}public bool progress{get;set;}public double left{get;set;}public double top{get;set;}public double scale{get;set;}public bool bar{get;set;}public bool topmost{get;set;}public bool fullBody{get;set;}public bool? closer{get;set;}}
    void Clamp(){
        var area=SystemParameters.WorkArea;
        Left=Math.Max(area.Left-24*size,Math.Min(Left,area.Right-Width+24*size));
        Top=Math.Max(area.Top,Math.Min(Top,area.Bottom-Height+6*size));
    }
    void Resize(double factor){
        double anchorX=Left+126*size,anchorY=Top+257*size;
        size=Math.Max(.55,Math.Min(1.35,factor));Width=size*252;Height=size*304;Left=anchorX-126*size;Top=anchorY-257*size;Clamp();Save();
    }
    void Save(){
        if(preview)return;
        try{File.WriteAllText(statePath,json.Serialize(new Pref{speaker=speaker,selected=voice.VoiceName,service=voice.LocalEndpoint,progress=progress,left=Left,top=Top,scale=size,bar=barVisible,topmost=Topmost,fullBody=full,closer=look==Look.Closer}));}catch{}
    }
    void Restore(){
        var area=SystemParameters.WorkArea;
        Left=area.Right-size*252-8;Top=area.Top+(area.Height-size*304)*.49;
        if(!preview && File.Exists(statePath))try{
            var p=json.Deserialize<Pref>(File.ReadAllText(statePath));size=Math.Max(.55,Math.Min(1.35,p.scale));Left=p.left;Top=p.top;
            Topmost=p.topmost;barVisible=p.bar;speaker=p.speaker!=false;progress=p.progress;
            voice.VoiceName=p.selected??"";if(!string.IsNullOrWhiteSpace(p.service))voice.LocalEndpoint=p.service;
            look=p.fullBody?Look.Full:p.closer==false?Look.Portrait:Look.Closer;
        }catch{}
        bar.Visibility=barVisible?Visibility.Visible:Visibility.Collapsed;
        Width=size*252;Height=size*304;Clamp();Frame(3,0);Centre(bar);
        UpdateToggle();if(preview){Left=-6000;Top=-6000;}
    }
    void CheckMedia(){
        int k=0,n=0,levels=0;string log=FileAt(@"tests\media-check.log");File.WriteAllText(log,"");
        var check=new Timer{Interval=TimeSpan.FromMilliseconds(55)};
        Greeting();
        check.Tick+=(s,e)=>{
            n++;Animate();if(full?mouth.Visibility==Visibility.Visible:lipDrawing>0)levels++;
            if(playing && n<140)return;
            File.AppendAllText(log,clips[k]+" / samples "+n+" / mouth frames "+levels+Environment.NewLine);
            if(levels<3)Environment.ExitCode=3;
            k++;n=levels=0;if(k<clips.Length)Greeting();else{check.Stop();Close();}
        };check.Start();
    }
    void Snapshot(){
        int i=0;
        foreach(var text in new[]{"我在听呀","晚安，今天也辛苦了","","test","full",""}){
            if(text.Length>0)Show(text,4000);else HideText();
            if(i!=4){
                glyph.Text="\uE995";glyph.Foreground=Brushes.White;sound.Background=Accent;
                micSymbol.Foreground=i==0?Brushes.White:Dim;micButton.Background=BrushOf(i==0?"#168065":"#F0EAF4");
            }
            Frame(i==0?3:i==1?8:0,i==0?2:0);
            if(i==3)Show("嗯？我在呀",2700);
            if(i==4){look=Look.Full;LayoutArt();HideText();UpdateToggle();}
            else if(i==5){look=Look.Portrait;LayoutArt();}
            else DrawFace(i==1?2:i==0?1:0,i==3?2:i==0?1:0);
            UpdateLayout();
            var shot=new RenderTargetBitmap(378,456,144,144,PixelFormats.Pbgra32);
            var vis=new DrawingVisual();
            using(var dc=vis.RenderOpen()){
                dc.DrawRectangle(BrushOf(i==1?"#F2EDE6":"#262436"),null,new Rect(0,0,252,304));
                var vb=new VisualBrush(stage){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(0,0,252,304),Stretch=Stretch.Fill};
                dc.DrawRectangle(vb,null,new Rect(0,0,252,304));
            }
            shot.Render(vis);
            var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(shot));
            using(var f=File.Create(FileAt(@"tests\scene"+i+".png")))enc.Save(f);
            i++;
        }
    }
}
}
