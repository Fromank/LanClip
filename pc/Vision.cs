using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Media.Ocr;
using Windows.Graphics.Imaging;
using System.Text.RegularExpressions;
using System.Text;
using Forms=System.Windows.Forms;
using ZXing;

namespace LanClip;
static class Vision {
    public static string Languages=>string.Join(" · ",OcrEngine.AvailableRecognizerLanguages.Select(x=>x.LanguageTag));
    public static async Task<string> Read(BitmapSource input){
        var source=new FormatConvertedBitmap(input,PixelFormats.Bgra32,null,0);
        int w=source.PixelWidth,h=source.PixelHeight;
        var bytes=new byte[checked(w*h*4)];source.CopyPixels(bytes,w*4,0);
        var qr=new BarcodeReaderGeneric{Options={PossibleFormats=[BarcodeFormat.QR_CODE],TryHarder=true}};
        var code=qr.Decode(bytes,w,h,RGBLuminanceSource.BitmapFormat.BGRA32)?.Text;
        var engine=OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("zh-Hans"))
            ??OcrEngine.TryCreateFromUserProfileLanguages()??OcrEngine.AvailableRecognizerLanguages.Select(OcrEngine.TryCreateFromLanguage).FirstOrDefault();
        if(engine==null)return code??"没有可用的 OCR 语言，请在 Windows 语言设置中安装文字识别";
        var lines=new List<string>();
        if(code!=null)lines.Add(code);
        int step=(int)OcrEngine.MaxImageDimension-80;
        for(int y=0;y<h;y+=step)for(int x=0;x<w;x+=step){
            int width=Math.Min(step+80,w-x),height=Math.Min(step+80,h-y);
            var tile=new byte[width*height*4];
            for(int row=0;row<height;row++)Buffer.BlockCopy(bytes,((y+row)*w+x)*4,tile,row*width*4,width*4);
            using var bitmap=SoftwareBitmap.CreateCopyFromBuffer(tile.AsBuffer(),BitmapPixelFormat.Bgra8,width,height,BitmapAlphaMode.Ignore);
            var result=await engine.RecognizeAsync(bitmap);
            foreach(var line in result.Lines){
                var str=Regex.Replace(line.Text,@"(?<=[\u3400-\u9fff])\s+|\s+(?=[\u3400-\u9fff])","");
                if(!string.IsNullOrWhiteSpace(str))lines.Add(str);
            }
        }
        return string.Join(Environment.NewLine,lines);
    }
    public static Task<string> Extract(byte[] frame)=>Task.Run(async()=>{
        var image=Clip.Decode(frame);
        if((long)image.PixelWidth*image.PixelHeight>24000000)throw new IOException("请先框选局部");
        return await Read(image);
    });
}
public partial class MainWindow {
    readonly Dictionary<long,string> recognized=new();
    bool indexing;
    async void IndexPictures(){
        if(indexing || quitting || !options.Index)return;
        indexing=true;
        try{
            foreach(var id in recognized.Keys.Where(id=>!history.Items.Any(c=>c.Id==id)).ToList())recognized.Remove(id);
            while(options.Index && !quitting && history.Items.FirstOrDefault(c=>c.Picture && !recognized.ContainsKey(c.Id)) is Clip item){
                string value;
                try{value=await Vision.Extract(item.Frame);}catch{value="";}
                if(!quitting && options.Index && history.Items.Any(x=>ReferenceEquals(item.Frame,x.Frame))){
                    recognized[item.Id]=value;
                    if(IsVisible && Query.Text.Length>0)Render();
                }
            }
        }finally{indexing=false;}
    }
    Button ToolButton(string title,Action action){
        var button=new Button{Style=(Style)Resources[typeof(Button)],Content=title,Foreground=Ink(34,76,180),
            Background=Ink(232,239,255),Margin=new Thickness(0,3,6,3),Padding=new Thickness(12,7,12,7)};
        button.Click+=(_,_)=>action();return button;
    }
    void Document(Clip clip){
        var win=new Window{Owner=this,Title=clip.Picture?"识别图片 · 拖动框选局部":"内容详情 · 随贴",Width=780,Height=680,
            MinWidth=420,MinHeight=350,WindowStartupLocation=WindowStartupLocation.CenterOwner,Icon=Icon,FontFamily=FontFamily,Background=Background};
        var layout=new DockPanel{Margin=new Thickness(15)};win.Content=layout;
        var actions=new WrapPanel{Margin=new Thickness(0,0,0,8)};DockPanel.SetDock(actions,Dock.Top);layout.Children.Add(actions);
        var note=new TextBlock{Foreground=Ink(67,89,125),Margin=new Thickness(0,6,0,0),TextWrapping=TextWrapping.Wrap};
        DockPanel.SetDock(note,Dock.Bottom);layout.Children.Add(note);
        var box=new TextBox{Text=clip.Picture?"":clip.Text,IsReadOnly=true,Padding=new Thickness(10),TextWrapping=TextWrapping.Wrap,
            FontFamily=new FontFamily("Consolas, Microsoft YaHei UI"),FontSize=15,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        string Value()=>box.SelectionLength>0?box.SelectedText:box.Text;
        void Copy(bool send){
            if(Value().Length==0)return;
            try{var data=LanClip.Clip.Pack(1,Encoding.UTF8.GetBytes(Value()));
                if(send){Send(data);note.Text=link.Connected?"已提交，回到首页查看回执":"请先连接手机";}
                else{Place(data);note.Text="已复制到本机";}
            }catch{note.Text="剪贴板正忙";}
        }
        actions.Children.Add(ToolButton("复制选中或全文",()=>Copy(false)));
        actions.Children.Add(ToolButton("发到手机",()=>Copy(true)));
        var open=ToolButton("打开网址",()=>{
            try{
                string value=Value().Trim();
                if(Uri.TryCreate(value,UriKind.Absolute,out var uri) && uri.Scheme is "http" or "https")
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});
                else if(Path.IsPathFullyQualified(value) && !value.StartsWith('\\') && (File.Exists(value)||Directory.Exists(value)))
                    System.Diagnostics.Process.Start("explorer.exe","/select,\""+value+"\"");
                else note.Text="请选中完整网址或本机路径";
            }catch{note.Text="无法打开";}});
        void Detect(){
            var value=Value().Trim();
            bool path=Path.IsPathFullyQualified(value) && !value.StartsWith('\\');
            bool url=Uri.TryCreate(value,UriKind.Absolute,out var u) && u.Scheme is "http" or "https";
            open.Visibility=path||url?Visibility.Visible:Visibility.Collapsed;open.Content=path?"定位文件":"打开网址";
        }
        actions.Children.Add(open);Detect();box.SelectionChanged+=(_,_)=>Detect();box.TextChanged+=(_,_)=>Detect();
        if(clip.Picture){
            var source=LanClip.Clip.Decode(clip.Frame);
            actions.Children.Add(ToolButton("另存图片",()=>{
                var pick=new Microsoft.Win32.SaveFileDialog{Filter="PNG 图片|*.png",FileName="随贴图片.png"};
                if(pick.ShowDialog(win)==true)try{File.WriteAllBytes(pick.FileName,LanClip.Clip.Encode(source)[1..]);}catch{note.Text="无法保存";}
            }));
            int seq=0;
            async void Scan(BitmapSource area){
                var order=++seq;note.Text="正在本机识别文字和二维码…";box.Clear();
                try{
                    area.Freeze();
                    var text=await Task.Run(()=>Vision.Read(area));
                    if(seq!=order)return;
                    box.Text=text;note.Text=text.Length==0?"未识别出文字，可重新框选":"拖动图片可重新框选 · 选中文字后可单独复制";
                }catch{if(order==seq)note.Text="识别失败，请检查 Windows OCR 语言或框选更小区域";}
            }
            box.Height=165;DockPanel.SetDock(box,Dock.Bottom);layout.Children.Add(box);
            var grid=new Grid{Width=source.PixelWidth,Height=source.PixelHeight};
            grid.Children.Add(new Image{Source=source,Stretch=Stretch.Fill});
            var rect=new Border{BorderBrush=Brushes.DodgerBlue,Background= new SolidColorBrush(Color.FromArgb(45,31,93,255)),
                HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Visibility=Visibility.Hidden};
            grid.Children.Add(rect);
            var view=new Viewbox{Child=grid,Margin=new Thickness(0,0,0,8),Cursor=System.Windows.Input.Cursors.Cross};
            layout.Children.Add(view);Point start=default;
            Rect Area(Point end)=>Rect.Intersect(new Rect(start,end),new Rect(0,0,grid.Width,grid.Height));
            grid.MouseLeftButtonDown+=(_,e)=>{start=e.GetPosition(grid);grid.CaptureMouse();};
            grid.MouseMove+=(_,e)=>{
                if(!grid.IsMouseCaptured)return;
                var r=Area(e.GetPosition(grid));if(r.IsEmpty)return;
                rect.Margin=new Thickness(r.X,r.Y,0,0);rect.Width=r.Width;rect.Height=r.Height;
                rect.BorderThickness=new Thickness(2*grid.Width/Math.Max(view.ActualWidth,1));rect.Visibility=Visibility.Visible;
            };
            grid.MouseLeftButtonUp+=(_,e)=>{
                if(!grid.IsMouseCaptured)return;
                grid.ReleaseMouseCapture();var r=Area(e.GetPosition(grid));
                if(!r.IsEmpty && r.Width>=4 && r.Height>=4)Scan(new CroppedBitmap(source,new Int32Rect((int)r.X,(int)r.Y,(int)r.Width,(int)r.Height)));
            };
            actions.Children.Add(ToolButton("识别整图",()=>{rect.Visibility=Visibility.Hidden;Scan(source);}));
            win.Loaded+=(_,_)=>Scan(source);
        }else{layout.Children.Add(box);note.Text="保留原文缩进和换行 · 可单独选择网址、路径或代码";}
        win.ShowDialog();
    }
    async void ScreenOcr(){
        try{
            Hide();await Task.Delay(180);
            var bounds=Forms.SystemInformation.VirtualScreen;
            using var bitmap=new System.Drawing.Bitmap(bounds.Width,bounds.Height);
            using(var g=System.Drawing.Graphics.FromImage(bitmap))g.CopyFromScreen(bounds.Location,System.Drawing.Point.Empty,bounds.Size);
            using var overlay=new Forms.Form{FormBorderStyle=Forms.FormBorderStyle.None,StartPosition=Forms.FormStartPosition.Manual,
                Bounds=bounds,ShowInTaskbar=false,TopMost=true,BackgroundImage=bitmap,Cursor=Forms.Cursors.Cross,KeyPreview=true};
            System.Drawing.Point origin=default;
            System.Drawing.Rectangle selection=default;
            overlay.KeyDown+=(_,e)=>{if(e.KeyCode==Forms.Keys.Escape)overlay.Close();};
            overlay.MouseDown+=(_,e)=>{if(e.Button!=Forms.MouseButtons.Left)overlay.Close();else origin=e.Location;};
            overlay.MouseMove+=(_,e)=>{
                if(e.Button!=Forms.MouseButtons.Left)return;
                selection=System.Drawing.Rectangle.Intersect(overlay.ClientRectangle,System.Drawing.Rectangle.FromLTRB(
                    Math.Min(origin.X,e.X),Math.Min(origin.Y,e.Y),Math.Max(origin.X,e.X),Math.Max(origin.Y,e.Y)));overlay.Invalidate();
            };
            overlay.Paint+=(_,e)=>{using var pen=new System.Drawing.Pen(System.Drawing.Color.DodgerBlue,3);e.Graphics.DrawRectangle(pen,selection);};
            overlay.MouseUp+=(_,e)=>{if(selection.Width>4 && selection.Height>4)overlay.DialogResult=Forms.DialogResult.OK;};
            if(overlay.ShowDialog()!=Forms.DialogResult.OK)return;
            using var crop=bitmap.Clone(selection,bitmap.PixelFormat);
            using var stream=new MemoryStream();crop.Save(stream,System.Drawing.Imaging.ImageFormat.Png);
            Reveal();Document(new Clip(-1,false,"本机","",LanClip.Clip.Pack(2,stream.ToArray())));
        }catch{Reveal();Message.Text="截图失败，请检查显示器设置";}
    }
}
