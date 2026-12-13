using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Web.Script.Serialization;
using Path=System.IO.Path;
namespace EvaPlay {
internal sealed partial class Companion {
    readonly Border micButton=new Border();
    readonly TextBlock micSymbol=Text("\uE720",13,Dim);
    bool speaker=true,progress,mutedForPlayback,autoSend;
    int inputId,connectionId;
    long rearm;
    string draft="",lastReply="",boundLabel="";
    Window panel;
    TextBlock status,sessionLabel,output;
    TextBox entry;
    Button talkButton,sendButton;
    CheckBox autoBox;
    static void Log(Exception ex){System.Diagnostics.Debug.WriteLine(ex.GetType().Name);}
    void BuildEar(){
        micButton.Child=micSymbol;micSymbol.FontFamily=new FontFamily("Segoe MDL2 Assets");
        micSymbol.HorizontalAlignment=HorizontalAlignment.Center;
        micButton.Width=27;micButton.Height=23;micButton.Margin=new Thickness(1,1,4,1);
        micButton.CornerRadius=new CornerRadius(13);micButton.Cursor=Cursors.Hand;
        micButton.MouseLeftButtonUp+=(s,e)=>{e.Handled=true;ToggleMicrophone();};
        row.Children.Add(micButton);
    }
    void UpdateToggle(){
        glyph.Text=speaker?"\uE995":"\uE74F";glyph.Foreground=speaker?Brushes.White:Dim;
        sound.Background=speaker?Accent:BrushOf("#F0EAF4");sound.ToolTip=speaker?"静音 · 仍显示字幕":"打开声音";
        micButton.Background=mic.Active?BrushOf(mutedForPlayback?"#807099":"#168065"):BrushOf("#F0EAF4");
        micSymbol.Foreground=mic.Active?Brushes.White:Dim;
        micButton.ToolTip=mic.Active?"关闭麦克风":"开启本机听写";
        number.Text=mic.Active?(autoSend?"自动发送":"听写中"):feed!=null?"已连接":"Eva L";
        if(panel!=null && sessionLabel!=null){
            sessionLabel.Text=feed!=null?"已连接  ·  "+boundLabel:"未连接  ·  可以直接试读";
            sessionLabel.ToolTip=feed==null?null:Path.GetFileName(chatPath);
            talkButton.Content=mic.Active?"关闭听写":"打开听写";
            sendButton.IsEnabled=feed!=null && !chat.Busy;
            autoBox.IsEnabled=feed!=null && mic.Active;
            autoBox.IsChecked=autoSend;
        }
        Centre(bar);
    }
    void ToggleSpeaker(){speaker=!speaker;StopAudio();UpdateToggle();Save();Notify(speaker?"声音已开启":"已静音，字幕仍会显示");}
    void Notify(string text){
        if(string.IsNullOrEmpty(text)||closing)return;
        if(status!=null)status.Text=text;
        Show(Brief(text),4400);
    }
    void SetTranscript(string text){lastReply=text;if(output!=null){output.Text=text;output.Visibility=string.IsNullOrEmpty(text)?Visibility.Collapsed:Visibility.Visible;}}
    void SyncInput(){
        if(!mic.Active || closing)return;
        if(playing || hasVoice)rearm=Now+540;
        bool mute=playing || hasVoice || Now<rearm;
        if(mute==mutedForPlayback)return;
        mutedForPlayback=mute;mic.SetMuted(mute);UpdateToggle();
    }
    void StopMic(){
        ++inputId;autoSend=false;mic.Stop();mutedForPlayback=false;rearm=0;
        UpdateToggle();
    }
    void ToggleMicrophone(){
        if(mic.Active){StopMic();Notify("麦克风已关闭");return;}
        if(!barVisible){barVisible=true;bar.Visibility=Visibility.Visible;Centre(bar);Save();}
        StartMic(false);
    }
    void StartMic(bool automatic){
        autoSend=automatic;
        OpenPanel();
        StopAudio();
        int token=++inputId;
        mic.Start(text=>Dispatcher.BeginInvoke(new Action(()=>{
            if(token!=inputId || !mic.Active || mutedForPlayback || closing || paused || string.IsNullOrWhiteSpace(text))return;
            if(autoSend && feed!=null){
                if(chat.Busy){autoSend=false;UpdateToggle();CaptureText(text);OpenPanel();Notify("上一句还在发送，本句暂存为草稿");return;}
                Send(text,true);
            }else{
                CaptureText(text);OpenPanel();Notify("已听写到输入框，尚未发送");
            }
        })),err=>Dispatcher.BeginInvoke(new Action(()=>{
            if(token!=inputId || closing)return;
            StopMic();Notify(err);
        })));
        UpdateToggle();
        if(mic.Active)Notify(autoSend?"自动发送已开启，点麦克风停止":"正在本机听写 "+mic.Language+"，不会自动发送");
    }
    void CaptureText(string text){
        string value=(entry==null?draft:entry.Text);
        value=(value.Length==0?text:value+" "+text);
        draft=value.Length>1000?value.Substring(0,1000):value;
        if(entry!=null){entry.Text=draft;entry.CaretIndex=draft.Length;}
    }
    void Disconnect(){
        ++connectionId;StopMic();chat.Cancel();feed=null;chatPath=boundLabel="";
        SetTranscript("");StopAudio();UpdateToggle();
    }
    void Connect(string path,string title){
        if(string.IsNullOrWhiteSpace(path) || !ChatPort.IsSession(path)){
            Notify("请选择自己的 Codex 会话文件");return;
        }
        try{
            var next=new ReplyFeed(path);Disconnect();
            chatPath=path;feed=next;boundLabel=title;UpdateToggle();
            Notify("已连接，只接收接下来的新回复");
        }catch{Notify("无法读取会话，请重新选择");}
    }
    void Send(string text,bool automatic){
        if(chat.Busy || feed==null || string.IsNullOrWhiteSpace(text))return;
        if(text.Length>1000){Notify("一次最多发送 1000 个字");return;}
        if(automatic && isaac!=null){IsaacAtStart();text=WithIsaac(text);}
        int token=connectionId;
        string saved=entry==null?"":entry.Text;
        if(status!=null)status.Text="正在交给本机 Codex…";
        chat.Send(chatPath,text,err=>Dispatcher.BeginInvoke(new Action(()=>{
            if(closing)return;
            if(token!=connectionId){UpdateToggle();return;}
            if(string.IsNullOrEmpty(err)){
                if(!automatic && draft==saved){draft="";if(entry!=null)entry.Clear();}
                Notify("已提交给 Codex，等待回复");
            }else{
                autoSend=false;
                if(automatic && string.IsNullOrEmpty(draft))CaptureText(text);
                OpenPanel();Notify(err);
            }
            UpdateToggle();
        })));
        UpdateToggle();
    }
    static TextBlock LabelText(string text,double size=13,bool strong=false){
        var t=Text(text,size,Ink);t.TextWrapping=TextWrapping.Wrap;t.LineHeight=size*1.5;
        if(strong)t.FontWeight=FontWeights.SemiBold;
        return t;
    }
    static Button ButtonFor(string label,Action clicked,bool main=false){
        var button=new Button{Content=label,Height=32,MinWidth=72,FontSize=13,
            Padding=new Thickness(11,2,11,2),BorderThickness=new Thickness(0),Cursor=Cursors.Hand,
            Margin=new Thickness(0,0,6,0),Background=main?Accent:BrushOf("#EDE8F5"),Foreground=main?Brushes.White:Ink};
        button.Click+=(s,e)=>clicked();return button;
    }
    static StackPanel Strip(params UIElement[] items){
        var strip=new StackPanel{Orientation=Orientation.Horizontal};
        foreach(var el in items)strip.Children.Add(el);
        return strip;
    }
    static void Group(StackPanel content,params FrameworkElement[] items){
        var inner=new StackPanel();
        foreach(var el in items){if(inner.Children.Count>0)el.Margin=new Thickness(0,9,0,0);inner.Children.Add(el);}
        content.Children.Add(new Border{Padding=new Thickness(15,12,15,13),Background=Brushes.White,
            BorderBrush=BrushOf("#EAE4F0"),BorderThickness=new Thickness(1),Margin=new Thickness(0,9,0,0),
            CornerRadius=new CornerRadius(14),Child=inner});
    }
    static TextBox Input(int count){return new TextBox{MaxLength=count,FontSize=13,Padding=new Thickness(8,6,8,6),Foreground=Ink,
        BorderBrush=BrushOf("#D3C8DF"),BorderThickness=new Thickness(1),Background=BrushOf("#FDFBFF")};}
    void ClosePanel(){if(panel!=null)panel.Close();}
    void OpenPanel(){
        if(paused || closing)return;
        if(panel!=null){if(panel.WindowState==WindowState.Minimized)panel.WindowState=WindowState.Normal;panel.Activate();return;}
        var area=SystemParameters.WorkArea;
        var w=new Window{Title="Eva L  ·  陪伴面板",Width=432,Height=Math.Min(area.Height-36,694),
           ResizeMode=ResizeMode.CanMinimize,Background=BrushOf("#F7F4FA"),Foreground=Ink,FontFamily=FontFamily,
           WindowStartupLocation=WindowStartupLocation.Manual,ShowInTaskbar=true,Topmost=Topmost};
        double x=Left+Width/2<area.Width/2?Left+Width-4:Left-w.Width+4;
        w.Left=Math.Max(area.Left,Math.Min(x,area.Right-w.Width));w.Top=Math.Max(area.Top,Math.Min(Top,area.Bottom-w.Height));
        var bodyPanel=new StackPanel{Margin=new Thickness(17,11,17,16)};
        var heading=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)};
        heading.Children.Add(LabelText("Eva L",22,true));heading.Children.Add(LabelText("桌面陪伴   /   语音与对话",12));
        var portraitIcon=new Image{Source=closerCel??restCel,Width=60,Height=60};
        var topRow=Strip(portraitIcon,heading);
        var greet=ButtonFor("听问候",()=>{if(!speaker)ToggleSpeaker();Greeting();});
        greet.Margin=new Thickness(66,0,0,0);topRow.Children.Add(greet);bodyPanel.Children.Add(topRow);
        status=LabelText("点小龙听问候，想听其他文字可以在下面试读",12);
        status.Foreground=Accent; status.Margin=new Thickness(4,5,0,0);bodyPanel.Children.Add(status);
        sessionLabel=LabelText("",14,true);sessionLabel.TextTrimming=TextTrimming.CharacterEllipsis;
        sessionLabel.TextWrapping=TextWrapping.NoWrap;
        var sessionRow=Strip(ButtonFor("选择会话",ChooseSession,true),ButtonFor("断开",()=>{Disconnect();Notify("已断开，麦克风已关闭");}));
        var track=new CheckBox{Content="也朗读进度消息",IsChecked=progress,Foreground=Ink,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,0,0)};
        track.Click+=(s,e)=>{progress=track.IsChecked==true;Save();};
        sessionRow.Children.Add(track);
        Group(bodyPanel,sessionLabel,sessionRow,LabelText("只读取所选会话后续的公开回复，关闭桌宠后断开",12));
        entry=Input(1000);entry.Text=draft;entry.TextWrapping=TextWrapping.Wrap;entry.AcceptsReturn=true;entry.Height=66;
        entry.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        entry.TextChanged+=(s,e)=>{draft=entry.Text;};
        var entryRef=entry;
        var read=ButtonFor("朗读",()=>{
            if(string.IsNullOrWhiteSpace(entryRef.Text)){Notify("先输入一段想听的文字");return;}
            if(!speaker)ToggleSpeaker();StopAudio();BeginLine(entryRef.Text);
        });
        talkButton=ButtonFor("打开听写",ToggleMicrophone);
        sendButton=ButtonFor("发送到会话",()=>Send(entryRef.Text.Trim(),false),true);
        autoBox=new CheckBox{Content="听写后自动发送到所选会话",Foreground=Ink};
        autoBox.Click+=(s,e)=>{
            bool requested=autoBox.IsChecked==true && mic.Active && feed!=null;
            int id=connectionId;
            StopMic();
            bool enabled=requested &&
                MessageBox.Show(w,"开启后，环境人声和视频对白也可能直接发送到所选 Codex 会话并触发操作。关闭面板后仍会收音，点桌宠的麦克风或收进托盘即可停止。仅在安静环境和可信会话中使用。","启用自动发送",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
            if(!closing && !paused && w==panel && id==connectionId && feed!=null)StartMic(enabled);
        };
        output=LabelText(lastReply,12);output.Foreground=Dim;output.MaxHeight=42;output.TextTrimming=TextTrimming.CharacterEllipsis;
        output.Visibility=string.IsNullOrEmpty(lastReply)?Visibility.Collapsed:Visibility.Visible;
        Group(bodyPanel,LabelText("写一句，或用麦克风听写",14,true),entry,Strip(read,ButtonFor("停止",()=>{StopAudio();HideText();}),talkButton,sendButton),autoBox,output);
        var voices=new ComboBox{Height=30,Padding=new Thickness(8,3,8,3),Foreground=Ink};
        voices.Items.Add("自动选择  ·  优先中文");
        foreach(var name in voice.Voices())voices.Items.Add(name);
        voices.SelectedIndex=Math.Max(0,voices.Items.IndexOf(voice.VoiceName));
        voices.SelectionChanged+=(s,e)=>{voice.VoiceName=voices.SelectedIndex>0?(string)voices.SelectedItem:"";Save();};
        var tt=Input(240);tt.Text=voice.LocalEndpoint;
        var advanced=new StackPanel();
        advanced.Children.Add(LabelText("留空用系统音色，启用后朗读文字会发往该本机服务",12));
        advanced.Children.Add(tt);
        var apply=ButtonFor("保存地址",()=>{
            string address=tt.Text.Trim();
            Uri u;
            if(address.Length>0 && (!Uri.TryCreate(address,UriKind.Absolute,out u)||u.Scheme!="http"||
               (u.Host!="localhost" && u.Host!="127.0.0.1") || u.UserInfo!=""||u.Query!=""||u.Fragment!="")){
                Notify("只支持本机 HTTP 地址，不能带密钥或查询参数");return;}
            voice.LocalEndpoint=address;Save();Notify(address==""?"已切回系统音色":"已启用本机语音服务");
        });apply.Margin=new Thickness(0,6,0,0);advanced.Children.Add(apply);
        var local=new Expander{Header="本机 TTS 服务  ·  可选",Content=advanced,Foreground=Ink,IsExpanded=tt.Text.Length>0};
        Group(bodyPanel,LabelText("实时朗读音色",14,true),voices,LabelText("六句问候使用内置音色，朗读和新回复使用此处设置",12),local);
        w.Content=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=bodyPanel};
        w.Closed+=(s,e)=>{
            panel=null;sessionLabel=null;status=null;output=null;entry=null;sendButton=null;talkButton=null;autoBox=null;
            if(mic.Active && !autoSend)StopMic();
        };
        panel=w;UpdateToggle();
        if(preview){
            var view=(FrameworkElement)w.Content;
            var shell=new Border{Background=w.Background,Child=null};
            w.Content=null;shell.Child=view;
            shell.Measure(new Size(420,655));shell.Arrange(new Rect(0,0,420,655));shell.UpdateLayout();
            var img=new RenderTargetBitmap(630,983,144,144,PixelFormats.Pbgra32);
            img.Render(shell);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(img));
            using(var stream=File.Create(FileAt(@"tests\panel.png")))enc.Save(stream);
            w.Close();return;
        }
        w.Show();w.Activate();
    }
}
}
