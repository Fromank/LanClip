using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Input;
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
    readonly UsbShizuku usb;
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
            if(args.Length==2 && args[0]=="--relaunch" && int.TryParse(args[1],out int processId))try{System.Diagnostics.Process.GetProcessById(processId).WaitForExit(15000);}catch(ArgumentException){}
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
            using var agent=new AgentEndpoint(win.link,win.station,win.Dispatcher);
            using var monitor=win.usb;
            int bind=Array.IndexOf(args,"--bind-shizuku");
            if(bind>=0 && bind+2<args.Length && win.link.Paired)
                monitor.Configure(new UsbBinding(args[bind+1],args[bind+2],win.link.PeerId));
            monitor.Start();
            agent.Start();
            app.MainWindow=win;win.Show();if(args.Contains("--tray"))win.Hide();
            var activation=ThreadPool.RegisterWaitForSingleObject(reveal,(_,_)=>{
                win.Dispatcher.InvokeAsync(()=>{if(!win.quitting && win.IsEnabled)win.Reveal();});
            },null,Timeout.Infinite,false);
            try{return app.Run();}finally{activation.Unregister(null);}
        }catch(Exception e){MessageBox.Show(e.Message,"随贴未能启动");return 1;}
    }
    public MainWindow(bool preview=false){
        link=new Link(preview);station=new Station(link);usb=new UsbShizuku(link);
        link.Station=bytes=>Dispatcher.InvokeAsync(()=>station.Receive(bytes));
        InitializeComponent();
        Tabs.SizeChanged+=(_,_)=>PositionIndicator(false);
        MaxHeight=Math.Max(MinHeight,SystemParameters.WorkArea.Height);
        Brand.Source=Icon is System.Windows.Media.Imaging.BitmapFrame frame && frame.Decoder!=null
            ?frame.Decoder.Frames.MaxBy(f=>f.PixelWidth):Icon;
        tray.Icon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        if(preview){
            history.ForgetPending();
            PresentConnection("手机已连接",true,false);PairLabel.Text="设备管理";
            history.Add(LanClip.Clip.Pack(1,Encoding.UTF8.GetBytes("打开随贴，扫描电脑配对码。")),"电脑");
            history.Add(LanClip.Clip.Pack(1,Encoding.UTF8.GetBytes("明天下午三点，在图书馆二楼讨论课程设计。")),"手机");
            history.Toggle(history.Items[0]);
            history.Add(Checks.ExampleImage(),"手机");
            history.Add(LanClip.Clip.Pack(1,Encoding.UTF8.GetBytes("按 Win + Shift + S 截取屏幕区域，再到手机上粘贴。")),"电脑");
            history.Mark(history.Items[0].Id,true);
            for(int i=0;i<history.Items.Count;i++)history.Items[i]=history.Items[i] with{Time=DateTime.Now.AddMinutes(-3*i).ToString("MM-dd HH:mm")};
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
        IsVisibleChanged+=(_,_)=>{if(IsVisible)Render();else {Rows.Children.Clear();rowCache.Clear();transfersWindow?.Close();}};
        PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape)Hide();
            if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control){Query.Focus();Query.SelectAll();e.Handled=true;}
        };
        link.Received=bytes=>Dispatcher.InvokeAsync(()=>Receive(bytes)).Task;
        link.FileStatus=s=>Dispatcher.InvokeAsync(()=>FileState.Text=s);
        link.FileProgress=p=>Dispatcher.InvokeAsync(()=>{if(sendingFiles)TransferProgress.Value=p;});
        tick.Tick+=(_,_)=>{UpdateState();Pump();};tick.Start();
        SourceInitialized+=async(_,_)=>{
            handle=new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle)!.AddHook(WindowMessage);
            last=GetClipboardSequenceNumber();
            AddClipboardFormatListener(handle);
            var issue=Bind();if(issue!="")Message.Text=issue;
            IndexPictures();
            if(options.Updates)CheckUpdate(this,true);
            try{await link.Start();online=true;}catch(Exception e){Message.Text="监听失败，检查端口 39451 · "+e.GetBaseException().Message;}
            UpdateState();
        };
    }
    bool sendingFiles;
    void SizeScene(object sender,SizeChangedEventArgs e){
        ((Grid)sender).Clip=new RectangleGeometry(new Rect(e.NewSize),18,18);
    }
    void HighlightDrop(bool active){
        TransferPanel.BorderBrush=active?Brushes.Turquoise:Brushes.Transparent;
    }
    void LeaveFiles(object sender,DragEventArgs e)=>HighlightDrop(false);
    void PickFiles(object sender,RoutedEventArgs e){
        var picker=new OpenFileDialog{Title="选择发送到已配对手机的文件",Multiselect=true};
        if(picker.ShowDialog(this)==true)SendFiles(picker.FileNames);
    }
    void DragFiles(object sender,DragEventArgs e){
        if(!e.Data.GetDataPresent(DataFormats.FileDrop))return;
        HighlightDrop(true);
        e.Effects=DragDropEffects.Copy;e.Handled=true;
    }
    void DropFiles(object sender,DragEventArgs e){
        HighlightDrop(false);
        if(e.Data.GetData(DataFormats.FileDrop) is string[] paths){
            e.Handled=true;SendFiles(paths);
        }
    }
    readonly Station station;
    async void SendFiles(string[] paths,bool offer=false){
        if(!link.Paired){FileState.Text="请先配对手机";return;}
        if(paths.Any(p=>!File.Exists(p))){FileState.Text="仅支持文件，文件夹请先压缩";return;}
        var count=0;
        string error="";
        foreach(var path in paths){
            FileState.Text=$"正在准备副本 {count+1} / {paths.Length}";
            try{await station.Stage(path,offer);count++;}
            catch(Exception e){error=e.Message;}
        }
        FileState.Text=error!=""?$"已加入 {count} 个 · "+error:offer?$"已放入中转站 {count} 个":$"已排队 {count} 个 · 连接后发送";
        if(error!="")Message.Text=FileState.Text;
        Pump();
    }
    async void Pump(){
        if(quitting)return;
        try{
            var work=station.Pump();
            if(station.Current!=null && !sendingFiles)TransferProgress.Value=0;
            sendingFiles=station.Current!=null;
            TransferProgress.Visibility=sendingFiles?Visibility.Visible:Visibility.Collapsed;
            await work;
        }catch(Exception){FileState.Text="请检查中转站空间及文件权限";}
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
        if(resumeAt!=default && DateTime.UtcNow>=resumeAt){DoPause(this,new());return;}
        if(link.Connected && FileState.Text=="请先连接手机")FileState.Text="拖入文件，发送到手机";
        PairLabel.Text=link.Paired?"设备管理":"配对手机";
        var connected=link.Connected;
        var paused=link.Paused;
        string label=paused?"同步已暂停":!online?"仅本机":connected?"手机已连接":link.Paired?"等待手机连接":"暂未配对";
        PresentConnection(label,connected,paused);
    }
    internal void PresentConnection(string label,bool connected,bool paused){
        if(State.Text==label)return;
        Dot.Fill=paused?Brushes.DarkOrange:connected?Ink(18,177,128):Brushes.SlateGray;
        State.Foreground=paused?Ink(140,82,12):connected?Ink(17,105,80):Ink(70,87,113);
        StatusBadge.Background=paused?Ink(255,240,209):connected?Ink(225,246,239):Ink(231,236,246);
        State.Text=label;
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
        resumeAt=default;link.Paused=!link.Paused;PauseLabel.Text=link.Paused?"恢复":"暂停";
        PauseSymbol.Data=Geometry.Parse(link.Paused?"M2,1 L12,7 L2,13 Z":"M3,2 V13 M10,2 V13");
        UpdateState();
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
                link.Forget();station.Forget();history.ForgetPending();Render();UpdateState();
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
        if(msg==0x312){done=true;KeyAction(wp.ToInt32());}
        if(msg==0x31D && !link.Paused && !quitting)Dispatcher.InvokeAsync(Capture);
        return IntPtr.Zero;
    }
    async void Capture(){
        var seq=GetClipboardSequenceNumber();
        for(int retry=0;retry<5;retry++){
            if(link.Paused || quitting || last==seq || seq!=GetClipboardSequenceNumber())return;
            try{
                if(SkipOwner()){last=seq;return;}
                var obj=Clipboard.GetDataObject();if(obj==null)return;
                var frame=LanClip.Clip.Read(obj,options.Filter);
                if(seq!=GetClipboardSequenceNumber() || link.Paused || quitting)return;
                last=seq;
                if(frame==null||frame.Length<2)return;
                if(frame.Length>Link.Max+1){Message.Text="超过 16 MB，已跳过";return;}
                history.Add(frame,"电脑");IndexPictures();
                if(!options.Sync)Message.Text="仅保存在电脑";
                else if(link.Connected)Send(frame,history.Items.FirstOrDefault());
                else if(link.Paired && history.Items.FirstOrDefault() is Clip local){
                    history.Mark(local.Id,true);Message.Text="已离线 · 可选补传";
                }
                if(IsVisible)Render();
                return;
            }catch(ExternalException){await Task.Delay(60);}
            catch(Exception e){Message.Text="读取失败 · "+e.Message;return;}
        }
    }
    long lastSend;
    readonly HashSet<long> sendingIds=new();
    async void Send(byte[] frame,Clip? item=null){
        if(!link.Connected){Message.Text="请先连接手机";return;}
        if(item!=null && !sendingIds.Add(item.Id))return;
        var n=++lastSend;
        Message.Text="等待手机确认";
        var result=await link.Deliver(frame);
        if(item!=null)sendingIds.Remove(item.Id);
        if(quitting)return;
        if(item!=null && link.Paired && history.Items.Any(c=>ReferenceEquals(c.Frame,item.Frame))){
            bool pending=result!=Link.Delivery.Confirmed && (result!=Link.Delivery.Sent || history.Pending.Contains(item.Id));
            if(history.Pending.Contains(item.Id)!=pending){
                try{history.Mark(item.Id,pending);}
                catch(Exception){Message.Text="无法更新补传列表，请检查磁盘";return;}
                if(IsVisible)Render();
            }
        }
        if(lastSend==n)Message.Text=result switch{
            Link.Delivery.Confirmed=>"手机已写入剪贴板",
            Link.Delivery.Rejected=>"手机写入失败，请重试",
            Link.Delivery.Unconfirmed=>"未收到确认，请在手机核对",
            Link.Delivery.Sent=>"已发送 · 旧版无回执",
            _=>"发送失败，请检查手机连接"
        };
    }
    void Remember(byte[] frame,string from){history.Add(frame,from);IndexPictures();if(IsVisible)Render();}
    void Place(byte[] f){
        if(f[0]==1)Clipboard.SetText(Encoding.UTF8.GetString(f,1,f.Length-1));
        else Clipboard.SetImage(LanClip.Clip.Decode(f));
        last=GetClipboardSequenceNumber();
    }
    bool Receive(byte[] f){
        if(link.Paused||quitting||!link.Paired || options.Filter && f[0]==1 && Options.Code(Encoding.UTF8.GetString(f,1,f.Length-1)))return false;
        try{Place(f);}
        catch(Exception){Message.Text="接收失败，剪贴板正忙或图片不可用";return false;}
        try{Remember(f,"手机");Message.Text="已接收 · 可直接 Ctrl + V 粘贴";}
        catch(Exception){Message.Text="已复制，未能保存历史";}
        return true;
    }
    async void SelectClip(Clip c){
        try{
            Place(c.Frame);var selected=last;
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
    void Search(object s,TextChangedEventArgs e){if(Rows!=null){Feed.ScrollToTop();Render();}}
    void ClearQuery(object sender,RoutedEventArgs e){Query.Clear();Query.Focus();}
    void Filter(object s,RoutedEventArgs e){
        onlyPending=false;
        tab=Tabs.Children.IndexOf((UIElement)s);
        Feed.ScrollToTop();Render();PositionIndicator(InputManager.Current.MostRecentInputDevice is MouseDevice);
    }
    void PositionIndicator(bool animate){
        var button=(Button)Tabs.Children[tab];
        if(button.ActualWidth==0)return;
        var x=button.TranslatePoint(new Point(0,0),Tabs).X+(button.ActualWidth-Indicator.Width)/2;
        var start=Slide.X;
        Slide.BeginAnimation(TranslateTransform.XProperty,null);
        Slide.X=x;
        if(animate && IsVisible && SystemParameters.ClientAreaAnimation)
            Slide.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(start,x,TimeSpan.FromMilliseconds(135)){
                EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
    }
    static SolidColorBrush Ink(byte r,byte g,byte b)=>new(Color.FromRgb(r,g,b));
    static System.Windows.Shapes.Path Symbol(string geometry,Brush color,bool solid=false)=>new(){
        Data=Geometry.Parse(geometry),Stroke=color,Fill=solid?color:null,
        StrokeThickness=1.6,StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,
        StrokeEndLineCap=PenLineCap.Round,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center
    };
    static Button ActionIcon(string label,string geometry,Action click,bool filled=false){
        var icon=Symbol(geometry,filled?Ink(228,149,14):Ink(98,115,143),filled);
        var button=new Button{Content=icon,ToolTip=label,Width=30,Height=29,Padding=new Thickness(0),Margin=new Thickness(3,0,0,0)};
        System.Windows.Automation.AutomationProperties.SetName(button,label);
        button.MouseEnter+=(_,_)=>button.Background=label=="删除"?Ink(255,234,236):Ink(235,241,255);
        button.MouseLeave+=(_,_)=>button.Background=Brushes.Transparent;
        button.Click+=(_,_)=>click();
        DockPanel.SetDock(button,Dock.Right);
        return button;
    }
    bool onlyPending;
    readonly Dictionary<long,(Clip Item,bool Pending,Border Row)> rowCache=new();
    void ShowPending(object sender,RoutedEventArgs e){
        onlyPending=!onlyPending;tab=0;Query.Clear();Feed.ScrollToTop();Render();PositionIndicator(false);
    }
    Border ClipRow(Clip clip){
        bool phone=clip.Source=="手机";
        var bar=new DockPanel();
        bar.Children.Add(ActionIcon("删除","M1,4H15 M6,1H10 M3,4L4,15H12L13,4 M6.5,7V12 M9.5,7V12",
            ()=>{history.Delete(clip);Render();}));
        bar.Children.Add(ActionIcon(clip.Star?"取消收藏":"收藏","M9,1L11.5,6L17,7L13,11L14,16.5L9,14L4,16.5L5,11L1,7L6.5,6Z",
            ()=>{history.Toggle(clip);Render();},clip.Star));
        bar.Children.Add(ActionIcon(clip.Picture?"预览、识别文字或二维码":"查看全文、网址或路径","M2,7V2H7 M11,2H16V7 M2,11V16H7 M11,16H16V11",()=>Document(clip)));
        if(!history.Pending.Contains(clip.Id))bar.Children.Add(ActionIcon("发到手机","M1,7 L16,1 L11,16 L7,10 Z M7,10 L16,1",()=>Send(clip.Frame,clip)));
        if(history.Pending.Contains(clip.Id)){
            var retry=new Button{Content="补传",Padding=new Thickness(5,3,5,3),Foreground=Ink(34,78,169),
                Background=Ink(232,240,255),ToolTip="只发到手机，不改变电脑剪贴板"};
            retry.Click+=(_,_)=>Send(clip.Frame,clip);
            DockPanel.SetDock(retry,Dock.Right);bar.Children.Add(retry);
        }
        var color=phone?Ink(6,125,107):Ink(43,89,190);
        var row=new DockPanel();
        row.Children.Add(new Border{Width=34,Height=34,CornerRadius=new CornerRadius(11),VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,4,11,0),
            Background=phone?Ink(224,248,241):Ink(232,240,255),
            Child=Symbol(phone?"M3,1H10Q12,1 12,3V15Q12,17 10,17H3Q1,17 1,15V3Q1,1 3,1Z M5,14H8":
                "M3,1H15Q17,1 17,3V10Q17,12 15,12H3Q1,12 1,10V3Q1,1 3,1Z M9,12V15 M5,15H13",color)});
        bar.Children.Add(new TextBlock{Text=clip.Source+(clip.Picture?" · 图片":" · 文字"),FontWeight=FontWeights.SemiBold,
            Foreground=color,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(2,0,0,0)});
        bar.Children.Add(new TextBlock{Text=clip.Time,FontFamily=new FontFamily("Segoe UI"),FontSize=12,Foreground=Ink(96,113,139),
            VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0,0,0),TextTrimming=TextTrimming.CharacterEllipsis});
        var stack=new StackPanel();
        stack.Children.Add(bar);
        FrameworkElement body;
        if(clip.Picture){
            var thumbnail=new Image{Source=LanClip.Clip.Decode(clip.Frame,1,520),MaxHeight=103,HorizontalAlignment=HorizontalAlignment.Left};
            RenderOptions.SetBitmapScalingMode(thumbnail,BitmapScalingMode.HighQuality);
            thumbnail.SizeChanged+=(_,e)=>thumbnail.Clip=new RectangleGeometry(new Rect(e.NewSize),8,8);
            body=thumbnail;
        }else{
            var text=clip.Text;
            body=new TextBlock{Text=text.Length>350?text[..350]+"…":text,FontSize=14,LineHeight=22,MaxHeight=88,
                TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.CharacterEllipsis};
        }
        var hit=new Button{Content=body,Padding=new Thickness(1,1,1,3),HorizontalContentAlignment=HorizontalAlignment.Stretch,
            Foreground=Ink(31,46,73),ToolTip="点击复制，快捷键唤出时粘贴回原窗口"};
        if(clip.Picture)System.Windows.Automation.AutomationProperties.SetName(hit,"复制图片");
        hit.Click+=(_,_)=>SelectClip(clip);
        stack.Children.Add(hit);
        row.Children.Add(stack);
        var tile=new Border{Child=row,Background=Brushes.Transparent,Padding=new Thickness(11,8,7,8),
            BorderThickness=new Thickness(0,0,0,1),BorderBrush=Ink(233,238,247),Margin=new Thickness(3,0,3,0)};
        tile.MouseEnter+=(_,_)=>tile.Background=Ink(244,248,255);
        tile.MouseLeave+=(_,_)=>tile.Background=Brushes.Transparent;
        return tile;
    }
    void Render(){
        if(history.Pending.Count==0)onlyPending=false;
        PendingFilter.Visibility=history.Pending.Count>0?Visibility.Visible:Visibility.Collapsed;
        PendingFilter.Content=onlyPending?"返回全部":$"待补传 {history.Pending.Count}";
        foreach(var key in rowCache.Keys.Where(id=>!history.Items.Any(c=>c.Id==id)).ToArray())rowCache.Remove(key);
        bool searching=Query.Text.Length>0;
        Hint.Visibility=searching?Visibility.Collapsed:Visibility.Visible;
        ResetQuery.Visibility=searching?Visibility.Visible:Visibility.Collapsed;
        for(int i=0;i<Tabs.Children.Count;i++){
            var b=(Button)Tabs.Children[i];
            b.Foreground=i==tab?(Brush)Resources["Accent"]:(Brush)Resources["Muted"];
            b.FontWeight=i==tab?FontWeights.Bold:FontWeights.Normal;
        }
        int count=history.Items.Count(x=>!x.Star);
        ClearHistory.IsEnabled=count>0;
        Count.Text=$"{count} / 50 条";
        int index=0;
        foreach(var clip in history.Items){
            bool pending=history.Pending.Contains(clip.Id);
            if(onlyPending && !pending)continue;
            if(tab==1&&clip.Picture || tab==2&&!clip.Picture || tab==3&&!clip.Star ||
                searching&&!clip.Text.Contains(Query.Text,StringComparison.OrdinalIgnoreCase) && !(recognized.TryGetValue(clip.Id,out var ocr) && ocr.Contains(Query.Text,StringComparison.OrdinalIgnoreCase)))continue;
            if(!rowCache.TryGetValue(clip.Id,out var cached) || !ReferenceEquals(cached.Item,clip) || cached.Pending!=pending)
                rowCache[clip.Id]=cached=(clip,pending,ClipRow(clip));
            var row=cached.Row;
            row.BorderThickness=new Thickness(0,0,0,1);
            if(index>=Rows.Children.Count || Rows.Children[index]!=row){
                if(row.Parent==Rows)Rows.Children.Remove(row);
                Rows.Children.Insert(index,row);
            }
            index++;
        }
        if(Rows.Children.Count>index)Rows.Children.RemoveRange(index,Rows.Children.Count-index);
        if(Rows.Children.Count>0)((Border)Rows.Children[Rows.Children.Count-1]).BorderThickness=new Thickness(0);
        Empty.Visibility=Rows.Children.Count==0?Visibility.Visible:Visibility.Collapsed;
        if(Rows.Children.Count==0){
            (EmptyTitle.Text,EmptyDetail.Text)=searching?("没有找到匹配的记录","换个关键词，或清除搜索"):
                tab switch{
                    1=>("还没有文字","复制一段文字后，就能在这里找到它"),
                    2=>("还没有图片","按 Win + Shift + S 截图，或从手机同步图片"),
                    3=>("还没有收藏","点击记录右上角的星标，即可长期保留"),
                    _=>("剪贴板还是空的","复制文字或按 Win + Shift + S 截图，最近 50 条会保存在本机")
                };
        }
    }
}
