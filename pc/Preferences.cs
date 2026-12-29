using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LanClip;

sealed record Options{
    public string[] Keys{get;init;}=["Ctrl+Shift+V","Ctrl+Shift+S","Ctrl+Shift+F","Ctrl+Shift+O"];
    public string Skip{get;init;}="";
    public bool Index{get;init;}=true;
    public bool Filter{get;init;}=true;
    public bool Sync{get;init;}=true;
    public bool Updates{get;init;}
    public static Options Load(){
        try{return JsonSerializer.Deserialize<Options>(Vault.Read("settings.dat")??[])??new();}catch{return new();}
    }
    public static bool Code(string value)=>value.Length<=500 && Regex.IsMatch(value,@"^\s*\d{4,8}\s*$|(?:验证码|校验码|动态码|OTP|verification code)\D{0,16}\d{4,8}(?!\d)|(?<!\d)\d{4,8}\D{0,16}(?:验证码|OTP|verification code)",RegexOptions.IgnoreCase);
}
public partial class MainWindow{
    Options options=Options.Load();
    DateTime resumeAt;
    [DllImport("user32")]static extern bool UnregisterHotKey(IntPtr h,int id);
    [DllImport("user32")]static extern IntPtr GetClipboardOwner();
    [DllImport("user32")]static extern uint GetWindowThreadProcessId(IntPtr h,out uint id);
    bool SkipOwner(){
        if(string.IsNullOrWhiteSpace(options.Skip))return false;
        try{
            var owner=GetClipboardOwner();
            GetWindowThreadProcessId(owner==IntPtr.Zero?GetForegroundWindow():owner,out var pid);
            using var app=System.Diagnostics.Process.GetProcessById((int)pid);
            return options.Skip.Split([',','，',';', '；',' '],StringSplitOptions.RemoveEmptyEntries)
                .Any(x=>string.Equals(x,app.ProcessName,StringComparison.OrdinalIgnoreCase) || string.Equals(x,app.ProcessName+".exe",StringComparison.OrdinalIgnoreCase));
        }catch{return true;}
    }
    static (uint Mods,uint Key) ParseKey(string value){
        if(value.Length==0)return (0,0);
        var gesture=(KeyGesture)new KeyGestureConverter().ConvertFromInvariantString(value)!;
        if((gesture.Modifiers&(ModifierKeys.Control|ModifierKeys.Alt))==0 || gesture.Key==Key.None)throw new FormatException();
        return (0x4000|(uint)gesture.Modifiers,(uint)KeyInterop.VirtualKeyFromKey(gesture.Key));
    }
    string Bind(){
        for(int i=1;i<=4;i++)UnregisterHotKey(handle,i);
        var errors=new List<string>();shortcut="双击托盘图标";
        for(int i=0;i<4;i++){
            var label=options.Keys[i];
            if(label.Length==0)continue;
            var (mods,key)=ParseKey(label);
            if(!RegisterHotKey(handle,i+1,mods,key)){
                if(i==0 && RegisterHotKey(handle,1,0x4003,0x56))label="Ctrl+Alt+V";
                else{errors.Add(label);continue;}
            }
            if(i==0)shortcut=label;
        }
        KeyHint.Text=shortcut;
        return errors.Count==0?"":"快捷键被占用 · "+string.Join("、",errors);
    }
    void KeyAction(int id){
        if(!IsEnabled)return;
        switch(id){
            case 1:if(IsActive && IsVisible)Hide();else Reveal();break;
            case 2:
                try{
                    var obj=Clipboard.GetDataObject();
                    if(!SkipOwner() && obj!=null && LanClip.Clip.Read(obj,options.Filter) is byte[] frame && frame.Length<=Link.Max+1)Send(frame);
                    else Message.Text="剪贴板为空、受保护或过大";
                }catch{Message.Text="读取剪贴板失败";}
                if(!IsVisible)tray.ShowBalloonTip(1800,"随贴",Message.Text,System.Windows.Forms.ToolTipIcon.Info);
                break;
            case 3:Reveal();PickFiles(this,new());break;
            case 4:ScreenOcr();break;
        }
    }
    void Settings(object sender,RoutedEventArgs a){
        var panel=new StackPanel{Margin=new Thickness(22)};
        var win=new Window{Owner=this,Icon=Icon,Title="随贴 · 设置与诊断",WindowStartupLocation=WindowStartupLocation.CenterOwner,
            FontFamily=FontFamily,Width=510,Height=Math.Min(730,SystemParameters.WorkArea.Height),MinWidth=410,MinHeight=320,Background=Background,
            Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}};
        TextBlock Label(string s,bool title=false){
            var label=new TextBlock{Text=s,TextWrapping=TextWrapping.Wrap,FontSize=title?17:13,Foreground=title?Foreground:Ink(69,86,120),
                FontWeight=title?FontWeights.SemiBold:FontWeights.Normal,Margin=new Thickness(0,title?12:4,0,6)};
            panel.Children.Add(label);return label;
        }
        CheckBox Check(string label,bool value){
            var box=new CheckBox{Content=label,IsChecked=value,Margin=new Thickness(0,6,0,6)};
            panel.Children.Add(box);return box;
        }
        Label("连接与版本",true);
        var addr=string.Join("、",Link.Addresses().Select(x=>x.Address.ToString()));
        Label("电脑 1.8.2   ·   手机 "+(link.Connected?link.PeerVersion+(link.PeerVersion=="1.8.2"?"":"，建议同步升级"):"未连接")+
            "\n"+(online?"正在监听 39451":"监听失败")+"   ·   "+(addr.Length==0?"请连接 Wi-Fi 或热点":addr)+"\n本地 OCR   "+Vision.Languages);
        var actions=new WrapPanel();panel.Children.Add(actions);
        actions.Children.Add(ToolButton("检查更新",()=>CheckUpdate(win)));
        actions.Children.Add(ToolButton(link.Paused?"立即恢复":"暂停 10 分钟",()=>{
            DoPause(this,new());if(link.Paused)resumeAt=DateTime.UtcNow.AddMinutes(10);win.Close();
        }));
        var updates=Check("启动时检查 GitHub 更新，仅在确认后下载",options.Updates);
        var device=usb.Current;
        var wake=Check("USB 连接时自动启动 Shizuku",device?.Enabled==true);
        wake.IsEnabled=link.Paired;
        Label(device==null?"首次启用请只连接已配对的手机，保存时选择电脑上的 adb.exe。":
            (device.Enabled?usb.Status:"已关闭 USB 启动")+"。仅对已绑定的 USB 手机生效。");
        Label("剪贴板与隐私",true);
        var sync=Check("自动将新复制的内容发送到手机",options.Sync);
        var filter=Check("跳过疑似验证码，不记录也不发送",options.Filter);
        var index=Check("自动识别历史图片，支持搜索图中文字",options.Index);
        Label("忽略这些电脑应用的复制内容，用逗号隔开，例如 KeePass.exe");
        var skip=new TextBox{Text=options.Skip,Padding=new Thickness(8)};panel.Children.Add(skip);
        Label("全局快捷键",true);Label("包含 Ctrl 或 Alt，留空可停用。快捷键冲突时可重新设置。");
        var fields=new List<TextBox>();
        foreach(string name in new[]{"唤出历史","发送当前剪贴板","选择文件","框选屏幕识别"}){
            var row=new DockPanel{Margin=new Thickness(0,3,0,3)};
            row.Children.Add(new TextBlock{Text=name,Width=162,VerticalAlignment=VerticalAlignment.Center});
            var input=new TextBox{Text=options.Keys[fields.Count],Padding=new Thickness(7,5,7,5)};
            row.Children.Add(input);fields.Add(input);panel.Children.Add(row);
        }
        var result=Label("");
        var footer=new WrapPanel();panel.Children.Add(footer);
        footer.Children.Add(ToolButton("保存设置",async ()=>{
            try{
                var keys=fields.Select(f=>f.Text.Trim()).ToArray();
                var bindings=keys.Where(k=>k!="").Select(ParseKey).ToArray();
                if(bindings.Distinct().Count()!=bindings.Length)throw new FormatException();
                if(wake.IsChecked==true && device==null){
                    var dialog=new Microsoft.Win32.OpenFileDialog{Title="选择 Android SDK 中的 adb.exe",Filter="Android Debug Bridge|adb.exe"};
                    if(dialog.ShowDialog(win)!=true)return;
                    var peer=link.PeerId;
                    if(!link.Connected || peer.Length==0){result.Text="请先连接已配对的手机";return;}
                    if(!UsbBinding.LocalAdb(dialog.FileName)){result.Text="请选择本机的 adb.exe";return;}
                    win.IsEnabled=false;
                    string serial;
                    try{serial=await UsbShizuku.Run(dialog.FileName,CancellationToken.None,"-d","get-serialno");}
                    catch{result.Text="未能启动 adb.exe";return;}
                    finally{win.IsEnabled=true;}
                    var target=new UsbBinding(dialog.FileName,serial,peer);
                    if(!target.Valid || peer!=link.PeerId){result.Text="请只连接一台手机并允许 USB 调试";return;}
                    if(MessageBox.Show(win,$"仅允许 USB 设备 {serial} 自动启动 Shizuku？","确认手机",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
                    usb.Configure(target);
                    device=target;
                }else if(device!=null && wake.IsChecked!=device.Enabled){
                    usb.Configure(device with {Enabled=wake.IsChecked==true});
                    device=usb.Current;
                }
                options=new Options{Keys=keys,Skip=skip.Text.Trim(),Sync=sync.IsChecked==true,Filter=filter.IsChecked==true,
                    Index=index.IsChecked==true,Updates=updates.IsChecked==true};
                Vault.Save("settings.dat",JsonSerializer.SerializeToUtf8Bytes(options));
                result.Text=Bind();
                if(!options.Index)recognized.Clear();else IndexPictures();
                Render();
                if(result.Text.Length==0)win.Close();
            }catch{result.Text="无法保存，请检查快捷键格式及重复项";}
        }));
        footer.Children.Add(ToolButton("恢复默认快捷键",()=>{for(int i=0;i<4;i++)fields[i].Text=new Options().Keys[i];}));
        win.ShowDialog();
    }
}
