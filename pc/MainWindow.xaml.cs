using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Text;
using Forms=System.Windows.Forms;
using Microsoft.Win32;
using QRCoder;

namespace LanClip;
public partial class MainWindow:Window
{
    [DllImport("user32")] static extern bool AddClipboardFormatListener(IntPtr h);
    [DllImport("user32")] static extern bool RegisterHotKey(IntPtr h,int id,uint mods,uint key);
    [DllImport("user32")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32")] static extern bool IsWindow(IntPtr h);
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly History history=new();
    readonly Link link;
    readonly Forms.NotifyIcon tray=new(){Text="随贴 · 双击打开"};
    readonly DispatcherTimer tick=new(){Interval=TimeSpan.FromSeconds(1)};
    int tab;
    uint last;
    IntPtr target,handle;
    bool quitting,online;
    string shortcut="Ctrl + Shift + V";
    [STAThread] public static int Main(string[] args){
        try{
            SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
            if(args.Contains("--test"))return Checks.Run(args);
            using var reveal=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\LanClipDesktop1.Show");
            using var single=new Mutex(true,@"Local\LanClipDesktop1",out bool first);
            if(!first){
                if(!args.Contains("--tray"))reveal.Set();
                return 0;
            }
            Directory.CreateDirectory(Vault.Dir);
            var app=new Application();
            var win=new MainWindow();
            app.MainWindow=win;win.Show();if(args.Contains("--tray"))win.Hide();
            var activation=ThreadPool.RegisterWaitForSingleObject(reveal,(_,_)=>{
                win.Dispatcher.InvokeAsync(()=>{if(!win.quitting && win.IsEnabled)win.Reveal();});
            },null,Timeout.Infinite,false);
            try{return app.Run();}finally{activation.Unregister(null);}
        }catch(Exception e){MessageBox.Show(e.Message,"随贴未能启动");return 1;}
    }
    public MainWindow(bool preview=false){
        link=new Link(preview);
        InitializeComponent();
        Brand.Source=Icon is System.Windows.Media.Imaging.BitmapFrame frame && frame.Decoder!=null
            ?frame.Decoder.Frames.MaxBy(f=>f.PixelWidth):Icon;
        tray.Icon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        if(preview){
            State.Text="本机记录中 · 尚未配对";
            Message.Text="Ctrl + Shift + V 唤出 · 关闭窗口后在托盘运行";
            history.Add(LanClip.Clip.Pack(1,Encoding.UTF8.GetBytes("打开随贴，扫描电脑配对码。")),"电脑");
            Render();history.Dispose();DisposeTray();return;
        }
        using var key=Registry.CurrentUser.OpenSubKey(RunKey);
        Auto.IsChecked=key?.GetValue("LanClip")!=null;
        tray.ContextMenuStrip=new Forms.ContextMenuStrip();
        tray.ContextMenuStrip.Items.Add("打开随贴",null,(_,_)=>Reveal());
        tray.ContextMenuStrip.Items.Add("暂停 / 恢复",null,(_,_)=>DoPause(this,new()));
        tray.ContextMenuStrip.Items.Add("退出",null,(_,_)=>ExitApp());
        tray.DoubleClick+=(_,_)=>Reveal();tray.Visible=true;
        Closing+=(_,e)=>{if(!quitting){e.Cancel=true;Hide();}};
        IsVisibleChanged+=(_,_)=>{if(IsVisible)Render();else Rows.Children.Clear();};
        PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape)Hide();};
        link.Received=bytes=>Dispatcher.InvokeAsync(()=>Receive(bytes));
        link.FileStatus=s=>Dispatcher.InvokeAsync(()=>FileState.Text=s);
        tick.Tick+=(_,_)=>UpdateState();tick.Start();
        SourceInitialized+=async(_,_)=>{
            handle=new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle)!.AddHook(WindowMessage);
            last=GetClipboardSequenceNumber();
            AddClipboardFormatListener(handle);
            if(!RegisterHotKey(handle,1,0x4006,0x56)){
                shortcut=RegisterHotKey(handle,1,0x4003,0x56)?"Ctrl + Alt + V":"双击托盘图标";
            }
            Message.Text=shortcut+" 唤出 · 关闭窗口后在托盘运行";
            try{await link.Start();online=true;}catch(Exception e){Message.Text="监听失败，检查端口 39451 · "+e.GetBaseException().Message;}
            UpdateState();
        };
    }
    bool sendingFiles;
    void PickFiles(object sender,RoutedEventArgs e){
        var picker=new OpenFileDialog{Title="选择发送到已配对手机的文件",Multiselect=true};
        if(picker.ShowDialog(this)==true)SendFiles(picker.FileNames);
    }
    void DragFiles(object sender,DragEventArgs e){
        if(!e.Data.GetDataPresent(DataFormats.FileDrop))return;
        e.Effects=DragDropEffects.Copy;e.Handled=true;
    }
    void DropFiles(object sender,DragEventArgs e){
        if(e.Data.GetData(DataFormats.FileDrop) is string[] paths){
            e.Handled=true;SendFiles(paths);
        }
    }
    async void SendFiles(string[] paths){
        if(sendingFiles){FileState.Text="正在发送，请稍候";return;}
        var files=link.Files;
        if(!link.Connected || files==null){FileState.Text=link.Connected?"请更新手机端至 1.1":"请先连接手机";return;}
        if(paths.Any(p=>!File.Exists(p))){FileState.Text="仅支持文件，文件夹请先压缩";return;}
        sendingFiles=true;
        int count=0;
        try{
            foreach(var path in paths){
                FileState.Text=$"正在发送 {count+1} / {paths.Length}";
                await Task.Run(()=>files.SendFile(path));count++;
            }
            FileState.Text=$"手机已保存 {count} 个文件";
        }catch(InvalidDataException ex){FileState.Text=ex.Message;}
        catch(Exception){FileState.Text=$"已确认 {count} 个，其余请检查连接或空间";}
        finally{sendingFiles=false;}
    }
    void OpenInbox(object sender,RoutedEventArgs e){
        try{
            Directory.CreateDirectory(link.Inbox);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link.Inbox){UseShellExecute=true});
        }catch{FileState.Text="无法打开接收目录";}
    }
    void Reveal(){
        if(!IsVisible || !IsActive){var fg=GetForegroundWindow();target=fg==handle?IntPtr.Zero:fg;}
        Show();WindowState=WindowState.Normal;Activate();Query.Focus();Query.SelectAll();
    }
    void UpdateState(){
        Pair.Content=link.Paired?"设备":"配对手机";
        State.Text=link.Paused?"已暂停记录和同步":!online?"仅本机":link.Connected?"●  手机已连接":link.Paired?"等待手机连接":"本机记录中 · 尚未配对";
    }
    void DisposeTray(){
        var icon=tray.Icon;
        tray.Dispose();
        icon?.Dispose();
    }
    async void ExitApp(){
        if(quitting)return;
        quitting=true;tick.Stop();DisposeTray();Hide();
        try{await link.Close();}finally{history.Dispose();Application.Current.Shutdown();}
    }
    void DoPause(object sender,RoutedEventArgs e){
        link.Paused=!link.Paused;Pause.Content=link.Paused?"恢复":"暂停";UpdateState();
    }
    void AutoStart(object sender,RoutedEventArgs e){
        try{
            using var key=Registry.CurrentUser.CreateSubKey(RunKey);
            if(Auto.IsChecked==true)key.SetValue("LanClip","\""+Environment.ProcessPath+"\" --tray");
            else key.DeleteValue("LanClip",false);
        }catch(Exception ex){Message.Text=ex.Message;}
    }
    void DoPair(object sender,RoutedEventArgs e){
        if(link.Paused||!online){Message.Text="请先恢复同步并确认端口可用";return;}
        var addrs=Link.Addresses().Select(u=>u.Address.ToString()).ToArray();
        if(link.Paired){
            if(MessageBox.Show(this,"本机地址  "+string.Join("  ",addrs)+"\n\n是否解除当前配对？原手机将无法继续同步。","设备管理",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes){
                link.Forget();UpdateState();
            }
            return;
        }
        if(addrs.Length==0){Message.Text="请先连接 Wi-Fi 或手机热点，再点配对";return;}
        var panel=new StackPanel{Margin=new Thickness(22)};
        var w=new Window{Title="扫码连接 · 仅配对自己的手机",Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=355,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,Content=panel,FontFamily=FontFamily};
        var ip=new ComboBox{ItemsSource=addrs,SelectedIndex=0,Padding=new Thickness(8)};
        var img=new Image{Width=292,Height=292};
        var hint=new TextBlock{TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center};
        panel.Children.Add(ip);panel.Children.Add(img);panel.Children.Add(hint);
        int seconds=0;
        void Refresh(){
            var content=link.Invite((string)ip.SelectedItem);
            using var data=QRCodeGenerator.GenerateQrCode(content,QRCodeGenerator.ECCLevel.M);
            using var qr=new PngByteQRCode(data);
            img.Source=LanClip.Clip.Decode(qr.GetGraphic(7),0);seconds=120;
            hint.Text="打开手机随贴，点击「扫码配对」\n二维码 120 秒内有效，请勿外传";
        }
        ip.SelectionChanged+=(_,_)=>Refresh();Refresh();
        var t=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        t.Tick+=(_,_)=>{if(link.Paired || --seconds<=0 || link.Paused)w.Close();else hint.Text=$"手机随贴 → 扫码配对 · 剩余 {seconds} 秒\n请勿分享二维码";};
        t.Start();w.ShowDialog();t.Stop();link.CancelInvite();UpdateState();
    }
    IntPtr WindowMessage(IntPtr h,int msg,IntPtr wp,IntPtr lp,ref bool done){
        if(msg==0x312){done=true;if(IsActive && IsVisible)Hide();else Reveal();}
        if(msg==0x31D && !link.Paused && !quitting)Dispatcher.InvokeAsync(Capture);
        return IntPtr.Zero;
    }
    async void Capture(){
        var seq=GetClipboardSequenceNumber();
        for(int retry=0;retry<5;retry++){
            if(link.Paused || quitting || last==seq || seq!=GetClipboardSequenceNumber())return;
            try{
                var obj=Clipboard.GetDataObject();if(obj==null)return;
                var frame=LanClip.Clip.Read(obj);
                if(seq!=GetClipboardSequenceNumber() || link.Paused || quitting)return;
                last=seq;
                if(frame==null||frame.Length<2)return;
                if(frame.Length>Link.Max+1){Message.Text="超过 16 MB，已跳过";return;}
                Remember(frame,"电脑");Send(frame);return;
            }catch(ExternalException){await Task.Delay(60);}
            catch(Exception e){Message.Text="读取失败 · "+e.Message;return;}
        }
    }
    async void Send(byte[] frame){
        if(link.Connected)Message.Text=await link.Send(frame)?"已发往手机":"发送失败，请检查手机连接";
    }
    void Remember(byte[] frame,string from){history.Add(frame,from);if(IsVisible)Render();}
    void Place(byte[] f){
        if(f[0]==1)Clipboard.SetText(Encoding.UTF8.GetString(f,1,f.Length-1));
        else Clipboard.SetImage(LanClip.Clip.Decode(f));
        last=GetClipboardSequenceNumber();
    }
    void Receive(byte[] f){
        if(link.Paused||quitting||!link.Paired)return;
        try{Place(f);Remember(f,"手机");Message.Text="已接收 · 可直接 Ctrl + V 粘贴";}
        catch(Exception){Message.Text="接收失败，剪贴板正忙或图片不可用";}
    }
    async void SelectClip(Clip c){
        try{
            Place(c.Frame);var selected=last;Send(c.Frame);
            var old=target;target=IntPtr.Zero;Hide();
            if(old!=IntPtr.Zero && IsWindow(old) && SetForegroundWindow(old)){
                await Task.Delay(130);
                if(GetForegroundWindow()==old && GetClipboardSequenceNumber()==selected)Forms.SendKeys.SendWait("^v");
            }
        }catch(Exception){Message.Text="请重试，或使用 Ctrl + V";}
    }
    void Clear(object sender,RoutedEventArgs e){
        if(MessageBox.Show(this,"删除所有未收藏的历史？系统当前剪贴板不受影响。","清空历史",MessageBoxButton.OKCancel)==MessageBoxResult.OK){history.Clear();Render();}
    }
    void Search(object s,TextChangedEventArgs e){if(Rows!=null)Render();}
    void Filter(object s,RoutedEventArgs e){tab=Tabs.Children.IndexOf((UIElement)s);Render();}
    void Render(){
        Rows.Children.Clear();Hint.Visibility=Query.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        for(int i=0;i<4;i++)((Button)Tabs.Children[i]).Background=i==tab?new SolidColorBrush(Color.FromRgb(213,230,255)):Brushes.White;
        Count.Text=$"{history.Items.Count(x=>!x.Star)} / 50 条";
        foreach(var c in history.Items){
            if(tab==1&&c.Picture || tab==2&&!c.Picture || tab==3&&!c.Star || !c.Text.Contains(Query.Text,StringComparison.OrdinalIgnoreCase))continue;
            var card=new StackPanel();
            var bar=new DockPanel{Margin=new Thickness(0,0,0,6)};
            void ActionButton(string text,Action f){
                var b=new Button{Content=text,Padding=new Thickness(6,3,6,3),FontSize=12};
                b.Click+=(_,_)=>f();DockPanel.SetDock(b,Dock.Right);bar.Children.Add(b);
            }
            ActionButton("删除",()=>{history.Delete(c);Render();});
            ActionButton(c.Star?"取消收藏":"收藏",()=>{history.Toggle(c);Render();});
            if(c.Picture)ActionButton("放大",()=>new Window{Owner=this,Title="图片预览",Width=700,Height=640,
                WindowStartupLocation=WindowStartupLocation.CenterScreen,Content=new Image{Source=LanClip.Clip.Decode(c.Frame)}}.ShowDialog());
            bar.Children.Add(new TextBlock{Text=c.Source+"   "+c.Time,VerticalAlignment=VerticalAlignment.Center,Foreground=Brushes.SlateGray,FontSize=12});
            card.Children.Add(bar);
            FrameworkElement body=c.Picture?new Image{Source=LanClip.Clip.Decode(c.Frame,1,320),MaxHeight=120,HorizontalAlignment=HorizontalAlignment.Left}:
                new TextBlock{Text=c.Text.Length>350?c.Text[..350]+"…":c.Text,FontSize=14,MaxHeight=76,TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.CharacterEllipsis};
            var hit=new Border{Child=body,Background=Brushes.Transparent,Cursor=System.Windows.Input.Cursors.Hand,ToolTip="点击复制，快捷键唤出时粘贴回原窗口"};
            hit.MouseLeftButtonUp+=(_,_)=>SelectClip(c);
            card.Children.Add(hit);
            Rows.Children.Add(new Border{Child=card,Padding=new Thickness(13,10,9,13),Background=Brushes.White,CornerRadius=new CornerRadius(10),Margin=new Thickness(0,0,4,8)});
        }
        Empty.Text=Rows.Children.Count>0?"":history.Items.Count==0?"复制文字或按 Win + Shift + S 截图\n最近 50 条保存在本机\n\n手机和电脑连入同一局域网后\n点击右上角「配对手机」":"没有符合条件的记录";
    }
}

