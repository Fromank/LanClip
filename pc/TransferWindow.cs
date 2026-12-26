using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace LanClip;
public partial class MainWindow {
    Window? transfersWindow;
    void OpenTransfers(object sender,RoutedEventArgs args){
        if(transfersWindow!=null){transfersWindow.Activate();return;}
        var win=BuildTransferWindow();
        win.Owner=this;
        transfersWindow=win;
        win.Show();
    }
    internal Window BuildTransferWindow(bool preview=false){
        var win=new Window{Title="文件传输中心 · 随贴",Icon=Icon,Width=530,Height=560,
            MinWidth=420,MinHeight=320,Background=Background,Foreground=Foreground,FontFamily=FontFamily,
            FontSize=13,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var layout=new DockPanel{Margin=new Thickness(16)};
        win.Content=layout;
        var tools=new DockPanel{Margin=new Thickness(0,0,0,12)};
        DockPanel.SetDock(tools,Dock.Top);layout.Children.Add(tools);
        Button Make(string label,Action clicked){
            var b=new Button{Style=(Style)Resources[typeof(Button)],Content=label,Background=Brushes.White,
                Foreground=Ink(38,78,170),Margin=new Thickness(4,0,0,0),VerticalAlignment=VerticalAlignment.Center};
            b.Click+=(_,_)=>clicked();
            DockPanel.SetDock(b,Dock.Right);return b;
        }
        tools.Children.Add(Make("存入中转站",()=>{
            var pick=new Microsoft.Win32.OpenFileDialog{Multiselect=true,Title="手机可按需取件 · 副本保留 24 小时"};
            if(pick.ShowDialog(win)==true)SendFiles(pick.FileNames,true);
        }));
        tools.Children.Add(Make("接收目录",()=>OpenInbox(this,new())));
        tools.Children.Add(Make("清除记录",link.Journal.Clear));
        tools.Children.Add(new TextBlock{Text="传输中心",FontSize=19,FontWeight=FontWeights.Bold,VerticalAlignment=VerticalAlignment.Center});
        var note=new TextBlock{Text="中转副本保留 24 小时 · 清除记录会保留已接收的文件",TextWrapping=TextWrapping.Wrap,
            Foreground=Ink(74,91,126),Margin=new Thickness(0,8,0,0)};
        DockPanel.SetDock(note,Dock.Bottom);layout.Children.Add(note);
        var list=new StackPanel();
        var queue=new StackPanel();list.Children.Add(queue);
        string queueKey="";
        void DrawQueue(){
            var items=station.Remote.Concat(station.Jobs).Where(j=>j.Id!=station.Current && j.Expires>DateTime.UtcNow).ToArray();
            var key=string.Join("|",items.Select(j=>j.Id+":"+j.Attempts+":"+j.Offer));
            if(key==queueKey)return;
            queueKey=key;queue.Children.Clear();
            foreach(var j in items){
                var row=new DockPanel{Margin=new Thickness(12)};
                var remote=station.Remote.Contains(j);
                if(remote)row.Children.Add(Make("保存到电脑",async()=>note.Text=await station.Fetch(j.Id)?"已请求取件，请查看进度":"请先连接手机"));
                else{
                    row.Children.Add(Make("移除",()=>station.Remove(j.Id)));
                    if(j.Offer || j.Attempts>=3)row.Children.Add(Make(j.Offer?"直接发送":"重试",()=>station.Retry(j.Id)));
                }
                var state=remote?"来自手机":j.Offer?"等待手机取件":j.Attempts>=3?"需重试":"排队中";
                row.Children.Add(new TextBlock{Text=$"{j.Name}\n{state}  ·  {j.Size/1048576d:0.##} MB  ·  {j.Expires.ToLocalTime():HH:mm} 到期",ToolTip=j.Name,
                    TextTrimming=TextTrimming.CharacterEllipsis,Foreground=Ink(39,74,156),VerticalAlignment=VerticalAlignment.Center});
                queue.Children.Add(new Border{Background=Ink(229,238,255),CornerRadius=new CornerRadius(12),Child=row,Margin=new Thickness(0,0,0,8)});
            }
        }
        layout.Children.Add(new ScrollViewer{Content=list,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var rows=new Dictionary<Guid,(Border Panel,TextBlock Label,TextBlock Status,ProgressBar Bar,Button Cancel,Button Retry)>();
        var empty=new TextBlock{Text="暂无传输记录",HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,48,0,0)};
        list.Children.Add(empty);
        void Refresh(){
            DrawQueue();var entries=link.Journal.Snapshot();
            empty.Visibility=entries.Length==0 && queue.Children.Count==0?Visibility.Visible:Visibility.Collapsed;
            foreach(var id in rows.Keys.Where(id=>!entries.Any(e=>e.Id==id)).ToList()){
                list.Children.Remove(rows[id].Panel);rows.Remove(id);
            }
            foreach(var e in entries.Reverse()){
                if(!rows.TryGetValue(e.Id,out var row)){
                    var grid=new DockPanel();
                    var cancel=Make("取消",()=>{link.Files?.Cancel(e.Id);Refresh();});
                    var retry=Make("重试",()=>{
                        if(station.Jobs.Any(j=>j.Id==e.Id)){station.Retry(e.Id);return;}
                        if(!File.Exists(e.Source)){note.Text="找不到原文件，请重新选择";return;}

                        SendFiles([e.Source!]);
                    });
                    grid.Children.Add(cancel);grid.Children.Add(retry);
                    var body=new StackPanel();
                    var label=new TextBlock{FontSize=14,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis};
                    var status=new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=Ink(71,92,128),Margin=new Thickness(0,5,0,0)};
                    var bar=new ProgressBar{Height=4,Foreground=Ink(45,88,206),Margin=new Thickness(0,8,0,0)};
                    body.Children.Add(label);body.Children.Add(status);body.Children.Add(bar);grid.Children.Add(body);
                    var actions=new StackPanel{Orientation=Orientation.Horizontal};
                    void Launch(bool reveal){
                        try{
                            var entry=link.Journal.Snapshot().First(x=>x.Id==e.Id);
                            var path=Path.Combine(link.Inbox,Path.GetFileName(entry.Name));
                            if(!File.Exists(path))throw new IOException();
                            string ext=Path.GetExtension(path).ToLowerInvariant();
                            if(reveal || ext is not (".txt" or ".pdf" or ".png" or ".jpg" or ".jpeg" or ".webp" or ".mp4" or ".mp3" or ".gif" or ".wav"))
                                System.Diagnostics.Process.Start("explorer.exe","/select,\""+path+"\"");
                            else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path){UseShellExecute=true});
                        }catch{note.Text="文件已移动或没有可用的应用";}
                    }
                    actions.Children.Add(Make("打开",()=>Launch(false)));
                    actions.Children.Add(Make("定位",()=>Launch(true)));
                    body.Children.Add(actions);grid.Tag=actions;
                    var panel=new Border{Background=Brushes.White,Padding=new Thickness(13),CornerRadius=new CornerRadius(12),Child=grid,Margin=new Thickness(0,0,0,8)};
                    rows[e.Id]=row=(panel,label,status,bar,cancel,retry);list.Children.Insert(1,panel);
                }
                row.Label.Text=(e.Sending?"发送  ":"接收  ")+e.Name;row.Label.ToolTip=e.Name;
                row.Status.Text=$"{e.Started:MM-dd HH:mm} · {e.Status} · {e.Summary}";
                row.Bar.Visibility=row.Cancel.Visibility=e.Active?Visibility.Visible:Visibility.Collapsed;
                row.Bar.IsIndeterminate=e.Active && e.Total<0 && SystemParameters.ClientAreaAnimation;
                row.Bar.Value=e.Total>0?100d*e.Bytes/e.Total:0;
                row.Retry.Visibility=!e.Active && e.Sending && e.Status!="已保存"?Visibility.Visible:Visibility.Collapsed;
                row.Retry.IsEnabled=true;
                ((StackPanel)((DockPanel)row.Panel.Child).Tag).Visibility=!e.Sending && e.Status=="已保存"?Visibility.Visible:Visibility.Collapsed;
                row.Cancel.IsEnabled=e.Status=="传输中";
            }
        }
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(400)};
        timer.Tick+=(_,_)=>Refresh();
        win.Closed+=(_,_)=>{timer.Stop();transfersWindow=null;};
        win.IsVisibleChanged+=(_,_)=>{if(win.IsVisible){Refresh();timer.Start();}else timer.Stop();};
        if(preview)Refresh();
        return win;
    }
}
