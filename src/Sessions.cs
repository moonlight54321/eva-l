using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Path=System.IO.Path;
namespace EvaPlay {
internal sealed partial class Companion {
    IEnumerable<string> SessionDates(string root,int level){
        if(level==3){yield return root;yield break;}
        string[] items;
        try{items=Directory.GetDirectories(root);}catch{yield break;}
        foreach(string d in items.OrderByDescending(k=>k)){
            var part=Path.GetFileName(d);
            if(!Regex.IsMatch(part,level==0?@"^\d{4}$":@"^\d{2}$"))continue;
            try{if((File.GetAttributes(d)&FileAttributes.ReparsePoint)!=0)continue;}catch{continue;}
            foreach(var child in SessionDates(d,level+1))yield return child;
        }
    }
    // Read display names only after the owner opens the picker. Never read a chat body for preview.
    Dictionary<string,string> IndexTitles(string root){
        var titles=new Dictionary<string,string>();
        try{
            var file=Path.Combine(Path.GetDirectoryName(root),"session_index.jsonl");
            if(!File.Exists(file)||(File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)return titles;
            using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                if(stream.Length>1024*1024)stream.Position=stream.Length-1024*1024;
                using(var reader=new StreamReader(stream)){
                    string line;
                    while((line=reader.ReadLine())!=null){
                        if(line.Length>4096)continue;
                        try{
                            var row=json.Deserialize<Dictionary<string,object>>(line);
                            string id=row["id"] as string,title=row["thread_name"] as string;
                            if(id!=null && !string.IsNullOrWhiteSpace(title))titles[id]=Regex.Replace(title,@"\s+"," ").Trim();
                        }catch{}
                    }
                }
            }
        }catch{}
        return titles;
    }
    void ChooseSession(){
        StopMic();
        var root=ChatPort.SessionsDirectory;
        if(root==null){Notify("没找到本机 Codex 会话，请先在桌面版创建一次对话");return;}
        var window=new Window{Title="选择一个本机会话",Owner=panel,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=416,Height=Math.Min(460,SystemParameters.WorkArea.Height-28),ResizeMode=ResizeMode.NoResize,Background=BrushOf("#F7F4FA"),FontFamily=FontFamily};
        var content=new DockPanel{Margin=new Thickness(15)};
        var note=LabelText("按最近修改时间排列，只会连接你选中的那一项",13);
        note.Margin=new Thickness(0,0,0,9);DockPanel.SetDock(note,Dock.Top);content.Children.Add(note);
        var choices=new ListBox{BorderThickness=new Thickness(0),Background=Brushes.White};
        var titles=IndexTitles(root);
        var files=new List<FileInfo>();
        foreach(string dir in SessionDates(root,0).Take(75)){
            try{files.AddRange(new DirectoryInfo(dir).GetFiles("rollout-*.jsonl").Where(f=>(f.Attributes&FileAttributes.ReparsePoint)==0));}catch{}
        }
        foreach(var f in files.OrderByDescending(x=>x.LastWriteTimeUtc).Take(45)){
            string stem=Path.GetFileNameWithoutExtension(f.Name);
            if(stem.Length<36)continue;
            string id=stem.Substring(stem.Length-36),title;
            if(!titles.TryGetValue(id,out title))title="对话 "+id.Substring(24);
            var t=LabelText(title,13,true);t.TextWrapping=TextWrapping.NoWrap;t.TextTrimming=TextTrimming.CharacterEllipsis;t.Width=317;
            var sub=LabelText(f.LastWriteTime.ToString("yyyy/MM/dd  HH:mm")+"   ·   "+id.Substring(28),11);sub.Foreground=Dim;
            var block=new StackPanel{Margin=new Thickness(8,4,0,6)};
            block.Children.Add(t);block.Children.Add(sub);
            choices.Items.Add(new ListBoxItem{Content=block,Tag=new[]{f.FullName,title},ToolTip=f.Name});
        }
        Action select=()=>{
            var item=choices.SelectedItem as ListBoxItem;if(item==null)return;
            var res=(string[])item.Tag;window.Close();Connect(res[0],res[1]);
        };
        var confirm=ButtonFor("连接所选",select,true);confirm.IsEnabled=false;
        choices.SelectionChanged+=(s,e)=>confirm.IsEnabled=choices.SelectedItem!=null;
        choices.MouseDoubleClick+=(s,e)=>{if(choices.SelectedItem!=null)select();};
        choices.KeyDown+=(s,e)=>{if(e.Key==Key.Enter)select();};
        var browse=ButtonFor("浏览文件…",()=>{
            var picker=new OpenFileDialog{Title="选择 Codex 会话",InitialDirectory=root,Filter="Codex 会话|rollout-*.jsonl",CheckFileExists=true};
            if(picker.ShowDialog(window)==true){window.Close();Connect(picker.FileName,Path.GetFileName(picker.FileName));}
        });
        var actions=Strip(confirm,browse);actions.Margin=new Thickness(0,10,0,0);
        DockPanel.SetDock(actions,Dock.Bottom);content.Children.Add(actions);content.Children.Add(choices);
        if(choices.Items.Count==0)note.Text="近期没有会话，点「浏览文件」手动选择";
        window.Content=content;window.ShowDialog();
    }
}
}
