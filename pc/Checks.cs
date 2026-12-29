using System.Net.WebSockets;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LanClip;
static class Checks {
    internal static byte[] ExampleImage(){
        var scene=new DrawingVisual();
        using(var g=scene.RenderOpen()){
            void Layer(string color,string shape)=>g.DrawGeometry((Brush)new BrushConverter().ConvertFromString(color)!,null,Geometry.Parse(shape));
            g.DrawRectangle(new LinearGradientBrush(Color.FromRgb(119,138,245),Color.FromRgb(255,185,164),90),null,new System.Windows.Rect(0,0,480,106));
            g.DrawEllipse(Brushes.LemonChiffon,null,new System.Windows.Point(295,77),27,27);
            Layer("#A282C1","M0,100L92,56 164,83 210,64 300,99 425,43 480,72V111H0Z");
            Layer("#655DB3","M0,35L54,61 81,55 142,82 166,78 242,105 320,99 383,76 396,80 480,45V110H0Z");
            g.DrawRectangle(new LinearGradientBrush(Color.FromRgb(255,181,158),Color.FromRgb(116,126,227),90),null,new System.Windows.Rect(0,105,480,55));
            Layer("#FFDFB2","M260,107H330L302,110 319,113H272L293,110Z M280,118H311L289,121Z M289,125H303L298,128Z");
            Layer("#37387C","M0,62L56,83 112,86 172,108 0,118Z M480,65L403,95 352,109 480,115Z M0,131L77,136 217,160H0Z");
        }
        var bitmap=new RenderTargetBitmap(480,160,96,96,PixelFormats.Pbgra32);
        bitmap.Render(scene);
        return Clip.Encode(bitmap);
    }
    static async Task UsbCheck(){
        var item=new UsbBinding(@"C:\platform-tools\adb.exe","testphone",new string('F',64));
        item.Save();
        if(UsbBinding.Load()!=item || (item with{Serial="127.0.0.1:5555"}).Valid ||
            UsbBinding.LocalAdb(@"\\network\share\adb.exe"))throw new Exception("USB binding");
        int calls=0;
        string serial="other",reply="running";
        Task<string> Fake(string[] cmd){
            calls++;
            if(cmd is ["-d","get-serialno"])return Task.FromResult(serial);
            if(cmd is ["-s","testphone","shell",var sh] && sh.Contains("pidof shizuku_server") && sh.Contains("libshizuku.so"))
                return Task.FromResult(reply);
            throw new Exception("Unexpected ADB command");
        }
        await UsbShizuku.Probe(item with{Enabled=false},()=>true,Fake);
        await UsbShizuku.Probe(item,()=>false,Fake);
        if(calls!=0)throw new Exception("Paused USB");
        await UsbShizuku.Probe(item,()=>true,Fake);
        if(calls!=1)throw new Exception("Wrong device");
        serial=item.Serial;
        await UsbShizuku.Probe(item,()=>calls==1,Fake);
        if(calls!=2)throw new Exception("USB cancelled");
        if(await UsbShizuku.Probe(item,()=>true,Fake)!="Shizuku 已在运行")throw new Exception("USB live");
        reply="started";
        if(await UsbShizuku.Probe(item,()=>true,Fake)!="已通过 USB 启动 Shizuku")throw new Exception("USB launch");
    }
    public static int Run(string[] args){
        Vault.Dir=Path.Combine(Path.GetTempPath(),"LanClip-"+Guid.NewGuid());
        Directory.CreateDirectory(Vault.Dir);
        string log=Path.GetFullPath(args[2]);
        void Log(string msg)=>File.AppendAllText(log,msg+"\n");
        try{
            if(args.Length==4 && args[1]=="--agent"){
                AgentChecks.Run(Guid.ParseExact(args[3],"N"),log,Log);
                return 0;
            }
            UsbCheck().GetAwaiter().GetResult();
            Log("USB device binding, pause, mismatch, start and active service PASS");
            using(var h=new History()){
                for(int i=0;i<55;i++){h.Add(Clip.Pack(1,Encoding.UTF8.GetBytes("你好"+i)),"电脑");if(i==0)h.Toggle(h.Items[0]);}
                if(h.Items.Count!=51||h.Items[49].Text!="你好5")throw new Exception("trim");
                h.Mark(h.Items[0].Id,true);
            }
            using(var h=new History()){
                if(!h.Pending.SetEquals(new[]{h.Items[0].Id}))throw new Exception("outbox reopen");
                h.Clear();if(h.Pending.Count!=0)throw new Exception("outbox trim");
                if(h.Items.Single().Text!="你好0")throw new Exception("retain");
                h.Delete(h.Items.Single());
            }
            Log("sqlite DPAPI trim 50 + star clear reopen PASS");
            var dto=new System.Windows.DataObject();
            dto.SetText("随贴 · 中文 English");
            var text=Clip.Read(dto) ?? throw new Exception("missing text");
            if(Encoding.UTF8.GetString(text,1,text.Length-1)!="随贴 · 中文 English")throw new Exception("text");
            dto.SetText("012345");
            if(Clip.Read(dto)!=null)throw new Exception("code");
            dto.SetText("marked");
            dto.SetData("ExcludeClipboardContentFromMonitorProcessing",new MemoryStream(new byte[4]));
            if(Clip.Read(dto)!=null)throw new Exception("sensitive");
            var pixels=new byte[]{4,92,182,255,7,38,130,255};
            var bitmap=BitmapSource.Create(2,1,96,96,PixelFormats.Bgra32,null,pixels,8);
            var picture=new System.Windows.DataObject();
            picture.SetImage(bitmap);
            var encoded=Clip.Read(picture) ?? throw new Exception("missing image");
            var restored=new FormatConvertedBitmap(Clip.Decode(encoded),PixelFormats.Bgra32,null,0);
            var actual=new byte[8];restored.CopyPixels(actual,8,0);
            if(!actual.SequenceEqual(pixels))throw new Exception("color mismatch");
            Log("WPF data text, numeric code, sensitive flag, bitmap pixel roundtrip PASS");
            if(args.Contains("--manifest")){
                var signed=File.ReadAllBytes(args[Array.IndexOf(args,"--manifest")+1]);
                var release=MainWindow.VerifyManifest(signed);
                Log("verified "+release.GetProperty("version").GetString());
                var env=System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,string>>(signed)!;
                env["data"]=Convert.ToBase64String("tampered"u8);
                try{MainWindow.VerifyManifest(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(env));throw new Exception("bad signature accepted");}
                catch(InvalidDataException){Log("tamper rejected PASS");}
            }
            if(args.Contains("--vision")){
                using var code=QRCoder.QRCodeGenerator.GenerateQrCode("https://example.org/lanclip",QRCoder.QRCodeGenerator.ECCLevel.M);
                using var png=new QRCoder.PngByteQRCode(code);
                var value=Vision.Extract(Clip.Pack(2,png.GetGraphic(7))).GetAwaiter().GetResult();
                if(!value.Contains("example.org/lanclip"))throw new Exception("QR decode");
                var scene=new DrawingVisual();
                using(var draw=scene.RenderOpen()){
                    draw.DrawRectangle(Brushes.White,null,new System.Windows.Rect(0,0,760,110));
                    draw.DrawText(new FormattedText("随贴文字测试 12345",System.Globalization.CultureInfo.CurrentCulture,System.Windows.FlowDirection.LeftToRight,
                        new Typeface("Microsoft YaHei"),52,Brushes.Black,1),new System.Windows.Point(16,10));
                }
                var test=new RenderTargetBitmap(760,110,96,96,PixelFormats.Pbgra32);
                test.Render(scene);
                var result=Vision.Extract(Clip.Encode(test)).GetAwaiter().GetResult();
                Log("OCR "+result);
                if(!result.Contains("文字") || !result.Contains("12345"))throw new Exception("OCR");
                if(!Options.Code("验证码 908765") || Options.Code("normal text"))throw new Exception("code filter");
                Log("QR, OCR, code filter PASS");
            }
            if(args.Contains("--preview")){
                var app=new System.Windows.Application();
                var window=new MainWindow(true);
                if(window.Icon==null || window.Brand.Source==null)throw new Exception("no application icon");
                Log("window and header icon PASS");
                var view=(System.Windows.FrameworkElement)window.Content;
                void Capture(int width,int height,string extension){
                    view.Measure(new System.Windows.Size(width,height));
                    view.Arrange(new System.Windows.Rect(0,0,width,height));
                    view.UpdateLayout();
                    var preview=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
                    preview.Render(view);
                    File.WriteAllBytes(Path.ChangeExtension(log,extension),Clip.Encode(preview)[1..]);
                }
                void Tab(int index,int expected){
                    ((System.Windows.Controls.Button)window.Tabs.Children[index]).RaiseEvent(
                        new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    if(window.Rows.Children.Count!=expected)throw new Exception("filter "+index);
                }
                Capture(552,774,"png");
                Tab(1,3);Tab(2,1);Tab(3,1);Tab(0,4);
                var firstRow=window.Rows.Children[0];
                window.Query.Text="随贴";
                if(window.Rows.Children.Count!=1)throw new Exception("search hit");
                window.Query.Text="unmatched 很长的搜索关键词测试";
                if(window.Rows.Children.Count!=0||window.Empty.Visibility!=System.Windows.Visibility.Visible)throw new Exception("search miss");
                window.FileState.Text="发送中 58% · 很长的文件名测试示例文件文档包含特殊符号.pdf";
                window.TransferProgress.Value=58;
                window.TransferProgress.Visibility=System.Windows.Visibility.Visible;
                window.Pick.IsEnabled=false;
                Capture(419,475,"compact.png");
                window.Query.Text="";
                if(window.Rows.Children.Count!=4 || window.Rows.Children[0]!=firstRow)throw new Exception("reset search or row cache");
                window.PresentConnection("等待手机连接",false,false);
                window.FileState.Text="请先连接手机";
                window.TransferProgress.Visibility=System.Windows.Visibility.Collapsed;
                window.Pick.IsEnabled=true;
                Capture(419,475,"offline.png");
                window.Feed.ScrollToBottom();
                view.UpdateLayout();
                if(window.Feed.VerticalOffset<=0)throw new Exception("scroll history");
                Tab(3,1);
                window.PresentConnection("同步已暂停",false,true);
                window.PauseLabel.Text="恢复";
                window.PauseSymbol.Data=Geometry.Parse("M2,1 L12,7 L2,13 Z");
                window.FileState.Text="拖入文件，发送到手机";
                Capture(419,475,"star.png");
                if(window.Feed.VerticalOffset!=0)throw new Exception("scroll reset");
                if(Math.Abs(window.Slide.X-144)>1)throw new Exception("selected tab position");
                var ledger=new FileJournal();
                var sample=Guid.NewGuid();
                ledger.Begin(sample,"期末复习资料 · 设计稿与图片.zip",1200000);
                ledger.Update(sample,1200000,"已保存");
                var secondary=new MainWindow(true);
                ((System.Windows.Controls.Button)secondary.PendingFilter).RaiseEvent(
                    new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                if(secondary.Rows.Children.Count!=1)throw new Exception("pending filter");
                view=(System.Windows.FrameworkElement)secondary.Content;
                Capture(419,475,"pending.png");
                var filesView=secondary.BuildTransferWindow(true);
                var body=(System.Windows.FrameworkElement)filesView.Content;
                filesView.Content=null;
                view=new System.Windows.Controls.Border{Background=filesView.Background,Child=body};
                System.Windows.Documents.TextElement.SetFontFamily(view,filesView.FontFamily);
                System.Windows.Documents.TextElement.SetFontSize(view,filesView.FontSize);
                Capture(465,475,"files.png");
                Log("transfer center preview PASS");
                Log("filter, search, reset, compact preview PASS");
                Log("WPF PASS");return 0;
            }
            var image=Clip.Encode(BitmapSource.Create(2,2,96,96,PixelFormats.Bgr32,null,new byte[16],8));
            if(Clip.Decode(image).PixelHeight!=2)throw new Exception("image");
            TransferTests().GetAwaiter().GetResult();Log("file blocks, digest rejection, duplicate, empty, interrupted, resume exact byte count, cancel, journal PASS");
            var link=new Link(true);link.Start().GetAwaiter().GetResult();
            bool camera=args.Contains("--camera");
            var invitation=link.Invite(camera?"10.0.2.15":"127.0.0.1");
            if(args.Contains("--device")){
                using var data=QRCoder.QRCodeGenerator.GenerateQrCode(invitation,QRCoder.QRCodeGenerator.ECCLevel.M);
                using var qr=new QRCoder.PngByteQRCode(data);
                if(camera){
                    var d=new DrawingVisual();
                    using(var g=d.RenderOpen()){
                        // The API 37 small-phone virtual camera crops to the left of a square image.
                        g.DrawRectangle(Brushes.White,null,new System.Windows.Rect(0,0,720,720));
                        var code=Clip.Decode(qr.GetGraphic(4),0);
                        g.DrawImage(code,new System.Windows.Rect(152-code.PixelWidth/2,360-code.PixelHeight/2,code.PixelWidth,code.PixelHeight));
                    }
                    var canvas=new RenderTargetBitmap(720,720,96,96,PixelFormats.Pbgra32);
                    canvas.Render(d);
                    File.WriteAllBytes(Path.ChangeExtension(log,"png"),Clip.Encode(canvas)[1..]);
                } else File.WriteAllBytes(Path.ChangeExtension(log,"invite"),qr.GetGraphic(7));
                link.Received=f=>{Log("incoming "+f[0]+" len="+f.Length);return Task.FromResult(true);};
                link.FileStatus=s=>{
                    if(s.StartsWith("已接收")){
                        foreach(var path in Directory.GetFiles(link.Inbox)){
                            using var input=File.OpenRead(path);Log("received file "+Convert.ToHexString(SHA256.HashData(input)));
                        }
                    }else if(!s.StartsWith("发送中"))Log(s);
                };
                for(int i=0;i<240 && !link.Connected;i++)Thread.Sleep(500);
                if(!link.Connected)throw new Exception("no emulator");
                Log("paired");
                var station=new Station(link);
                var frames=new System.Collections.Concurrent.ConcurrentQueue<byte[]>();
                link.Station=frames.Enqueue;
                var requested=new HashSet<Guid>();
                if(camera && link.Files?.Modern==true){
                    var path=Path.Combine(Vault.Dir,"LanClip-test.bin");
                    File.WriteAllBytes(path,RandomNumberGenerator.GetBytes(1572900));
                    Log("expected "+Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
                    station.Stage(path,true).GetAwaiter().GetResult();
                    File.Delete(path);
                    station=new Station(link);
                    Log("staged copy restored");
                    if(args.Contains("--interrupt")){
                        var dropped=false;
                        link.FileProgress=percent=>{
                            if(!dropped && percent>0 && percent<100){
                                dropped=true;Log("test interrupt at "+percent);link.Paused=true;
                                Task.Run(async()=>{await Task.Delay(1800);link.Paused=false;});
                            }
                        };
                    }
                }
                if(!camera){
                    Log("text delivery "+link.Deliver(Clip.Pack(1,Encoding.UTF8.GetBytes("LanClip-integration"))).Result);
                    Thread.Sleep(2000);Log("image delivery "+link.Deliver(image).Result);
                }
                bool wasConnected=true;
                for(int i=0;i<(camera?1800:180) && !File.Exists(log+".stop");i++){
                    if(camera){
                        while(frames.TryDequeue(out var msg))station.Receive(msg);
                        station.Pump().GetAwaiter().GetResult();
                        foreach(var offer in station.Remote)if(requested.Add(offer.Id)){
                            Log("requesting remote offer");
                            station.Fetch(offer.Id).GetAwaiter().GetResult();
                        }
                        if(!args.Contains("--interrupt") && link.Paused!=File.Exists(log+".pause"))link.Paused=!link.Paused;
                        if(link.Connected!=wasConnected){wasConnected=link.Connected;Log(wasConnected?"reconnected":"disconnected");}
                        if(File.Exists(log+".file") && link.Files is Transfers transfer){
                            transfer.SendFile(log+".file",Guid.NewGuid()).GetAwaiter().GetResult();
                            File.Delete(log+".file");Log("file confirmed");
                        }
                        foreach(var kind in new[]{"text","image"}){
                            string flag=log+"."+kind;
                            if(!File.Exists(flag))continue;
                            File.Delete(flag);
                            var frame=kind=="image"?ExampleImage():Clip.Pack(1,Encoding.UTF8.GetBytes("LanClip-integration"));
                            Log(kind+" delivery="+link.Deliver(frame).Result);
                        }
                    }
                    Thread.Sleep(500);
                }
                File.Delete(Path.ChangeExtension(log,"invite"));
            }else Exchange(link,invitation,image).GetAwaiter().GetResult();
            if(!args.Contains("--device"))Log("legacy, ACK, NACK, missing confirmation, pairing, reconnect PASS");
            link.Close().GetAwaiter().GetResult();Log("PASS");return 0;
        }catch(Exception e){Log(e.ToString());return 1;}
        finally{Directory.Delete(Vault.Dir,true);}
    }
    static async Task TransferTests(){
        string path=Path.Combine(Vault.Dir,"中文 test.bin"),dir=Path.Combine(Vault.Dir,"transfer-test");
        File.WriteAllBytes(path,RandomNumberGenerator.GetBytes(1200000));
        Transfers? sender=null;
        var progress=new List<int>();
        int mode=0;
        using var receiver=new Transfers(dir,async frame=>{await sender!.Handle(frame);return true;},_=>{});
        using var tx=new Transfers(Vault.Dir,async frame=>{
            if(mode==1 && frame[0]==5)frame[17]^=1;
            if(mode==2 && frame[0]==4)return false;
            await receiver.Handle(frame);return true;
        },_=>{},progress.Add);
        sender=tx;
        await tx.SendFile(path);
        if(progress.Count<2||progress[^1]!=100||progress.Any(p=>p<0||p>100)||!progress.SequenceEqual(progress.Order()))throw new Exception("progress");
        if(!File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(Path.Combine(dir,Path.GetFileName(path)))))throw new Exception("data");
        for(mode=1;mode<=2;mode++){
            try{await tx.SendFile(path);throw new Exception("accepted corrupted file");}catch(IOException){}
            if(Directory.GetFiles(dir).Length!=1)throw new Exception("orphaned transfer");
        }
        var journal=new FileJournal();
        using(var cancelled=new Transfers(Vault.Dir,async frame=>{
            if(frame[0]==4)journal.Cancel(journal.Snapshot().First().Id);
            await receiver.Handle(frame);return true;
        },_=>{},null,journal)){
            sender=cancelled;
            try{await cancelled.SendFile(path);throw new Exception("cancel was ignored");}catch(OperationCanceledException){}
            if(Directory.GetFiles(dir).Length!=1 || new FileJournal().Snapshot().Single().Status!="已取消")throw new Exception("cancellation cleanup");
            journal.Clear();
            if(new FileJournal().Snapshot().Length!=0 || !File.Exists(path))throw new Exception("journal clear");
            sender=tx;
        }
        var ticket=Guid.NewGuid();
        int bytes=0;
        for(int pass=0;pass<2;pass++){
            using var receive=new Transfers(dir,async data=>{await sender!.Handle(data);return true;},_=>{}){Modern=true};
            using var send=new Transfers(Vault.Dir,async data=>{
                if(data[0]==4){
                    if(bytes>0 && pass==0)return false;
                    bytes+=data.Length-17;
                }
                await receive.Handle(data);return true;
            },_=>{}){Modern=true};
            sender=send;
            try{await send.SendFile(path,ticket,"resumed.bin");if(pass==0)throw new Exception("no interruption");}
            catch(IOException) when(pass==0){}
        }
        if(bytes!=1200000 || !File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(Path.Combine(dir,"resumed.bin"))))throw new Exception("resume");
        sender=tx;
        mode=0;File.WriteAllBytes(path,[]);await tx.SendFile(path);
        if(new FileInfo(Path.Combine(dir,"中文 test (1).bin")).Length!=0)throw new Exception("duplicate");
    }
    static async Task Exchange(Link link,string invite,byte[] frame){
        using var cancel=new CancellationTokenSource(12000);
        var ct=cancel.Token;
        var qr=invite.Split('|');
        async Task<ClientWebSocket> Open(string key,bool pair,bool receipts=false){
            var client=new ClientWebSocket();
            client.Options.RemoteCertificateValidationCallback=(_,cert,_,_)=>cert?.GetCertHashString(HashAlgorithmName.SHA256)==qr[2];
            client.Options.SetRequestHeader("X-Token",key);
            if(receipts)client.Options.SetRequestHeader("X-Receipts","1");
            if(pair)client.Options.SetRequestHeader("X-Pair","1");
            await client.ConnectAsync(new Uri($"wss://127.0.0.1:{Link.TestPort}/clip"),ct);return client;
        }
        async Task Reject(string token,bool pair){
            try{using var sock=await Open(token,pair);}catch(WebSocketException){return;}
            throw new Exception("accepted invalid auth");
        }
        await Reject("YWJj",true);
        using var c=await Open(qr[3],true);
        byte[] buf=new byte[500];var n=await c.ReceiveAsync(buf,ct);
        var key=Encoding.ASCII.GetString(buf,0,n.Count).Split('|')[1];
        var tcs=new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        link.Received=f=>Task.FromResult(tcs.TrySetResult(f));
        await c.SendAsync(frame,WebSocketMessageType.Binary,true,ct);
        if(!(await tcs.Task.WaitAsync(ct)).SequenceEqual(frame))throw new Exception("receive");
        await link.Send(frame);n=await c.ReceiveAsync(buf,ct);
        if(!frame.SequenceEqual(buf.Take(n.Count)))throw new Exception("send");
        await Reject(qr[3],true);
        c.Abort();using var next=await Open(key,false,true);
        await next.ReceiveAsync(buf,ct);
        n=await next.ReceiveAsync(buf,ct);
        if(Encoding.ASCII.GetString(buf,0,n.Count)!="RECEIPTS1")throw new Exception("negotiation");
        link.Received=f=>Task.FromResult(f.SequenceEqual(frame));
        var envelope=new byte[]{8}.Concat(Guid.NewGuid().ToByteArray()).Concat(frame).ToArray();
        await next.SendAsync(envelope,WebSocketMessageType.Binary,true,ct);
        n=await next.ReceiveAsync(buf,ct);
        if(n.Count!=18 || buf[0]!=9 || buf[17]!=1 || !buf[1..17].SequenceEqual(envelope[1..17]))throw new Exception("receipt");
        foreach(var ok in new[]{true,false}){
            var delivery=link.Deliver(frame);
            n=await next.ReceiveAsync(buf,ct);
            if(buf[0]!=8||!frame.SequenceEqual(buf[17..n.Count]))throw new Exception("wrapped frame");
            var reply=buf[..18];reply[0]=9;reply[17]=(byte)(ok?1:0);
            await next.SendAsync(reply,WebSocketMessageType.Binary,true,ct);
            if(await delivery!=(ok?Link.Delivery.Confirmed:Link.Delivery.Rejected))throw new Exception("delivery");
        }
        var uncertain=link.Deliver(frame);
        await next.ReceiveAsync(buf,ct);
        next.Abort();
        if(await uncertain.WaitAsync(ct)!=Link.Delivery.Unconfirmed)throw new Exception("disconnect appeared delivered");
        link.Forget();await Reject(key,false);
    }
}
