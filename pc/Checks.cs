using System.Net.WebSockets;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LanClip;
static class Checks {
    public static int Run(string[] args){
        Vault.Dir=Path.Combine(Path.GetTempPath(),"LanClip-"+Guid.NewGuid());
        Directory.CreateDirectory(Vault.Dir);
        string log=Path.GetFullPath(args[2]);
        void Log(string msg)=>File.AppendAllText(log,msg+"\n");
        try{
            using(var h=new History()){
                for(int i=0;i<55;i++){h.Add(Clip.Pack(1,Encoding.UTF8.GetBytes("你好"+i)),"电脑");if(i==0)h.Toggle(h.Items[0]);}
                if(h.Items.Count!=51||h.Items[49].Text!="你好5")throw new Exception("trim");
            }
            using(var h=new History()){
                h.Clear();if(h.Items.Single().Text!="你好0")throw new Exception("retain");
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
            if(args.Contains("--preview")){
                var app=new System.Windows.Application();
                var window=new MainWindow(true);
                if(window.Icon==null || window.Brand.Source==null)throw new Exception("no application icon");
                Log("window and header icon PASS");
                window.Query.Text="随贴";
                if(window.Rows.Children.Count!=1)throw new Exception("search hit");
                window.Query.Text="unmatched";
                if(window.Rows.Children.Count!=0)throw new Exception("search miss");
                window.Query.Text="";
                var view=(System.Windows.FrameworkElement)window.Content;
                view.Measure(new System.Windows.Size(476,650));
                view.Arrange(new System.Windows.Rect(0,0,476,650));
                view.UpdateLayout();
                var preview=new RenderTargetBitmap(476,650,96,96,PixelFormats.Pbgra32);
                preview.Render(view);
                File.WriteAllBytes(Path.ChangeExtension(log,"png"),Clip.Encode(preview)[1..]);
                Log("WPF PASS");return 0;
            }
            var image=Clip.Encode(BitmapSource.Create(2,2,96,96,PixelFormats.Bgr32,null,new byte[16],8));
            if(Clip.Decode(image).PixelHeight!=2)throw new Exception("image");
            TransferTests().GetAwaiter().GetResult();Log("file blocks, digest rejection, duplicate, empty, interrupted PASS");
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
                link.Received=f=>{Log("incoming "+f[0]+" len="+f.Length);};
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
                if(!camera){
                    link.Send(Clip.Pack(1,Encoding.UTF8.GetBytes("LanClip-integration"))).Wait();
                    Thread.Sleep(2000);link.Send(image).Wait();
                }
                bool wasConnected=true;
                for(int i=0;i<(camera?900:180) && !File.Exists(log+".stop");i++){
                    if(camera){
                        if(link.Connected!=wasConnected){wasConnected=link.Connected;Log(wasConnected?"reconnected":"disconnected");}
                        if(File.Exists(log+".file") && link.Files is Transfers transfer){
                            transfer.SendFile(log+".file").GetAwaiter().GetResult();
                            File.Delete(log+".file");Log("file confirmed");
                        }
                        foreach(var kind in new[]{"text","image"}){
                            string flag=log+"."+kind;
                            if(!File.Exists(flag))continue;
                            File.Delete(flag);
                            var frame=kind=="image"?image:Clip.Pack(1,Encoding.UTF8.GetBytes("LanClip-integration"));
                            Log(kind+" sent="+link.Send(frame).Result);
                        }
                    }
                    Thread.Sleep(500);
                }
                File.Delete(Path.ChangeExtension(log,"invite"));
            }else Exchange(link,invitation,image).GetAwaiter().GetResult();
            link.Close().GetAwaiter().GetResult();Log("PASS");return 0;
        }catch(Exception e){Log(e.ToString());return 1;}
        finally{Directory.Delete(Vault.Dir,true);}
    }
    static async Task TransferTests(){
        string path=Path.Combine(Vault.Dir,"中文 test.bin"),dir=Path.Combine(Vault.Dir,"transfer-test");
        File.WriteAllBytes(path,RandomNumberGenerator.GetBytes(1200000));
        Transfers? sender=null;
        int mode=0;
        using var receiver=new Transfers(dir,async frame=>{await sender!.Handle(frame);return true;},_=>{});
        using var tx=new Transfers(Vault.Dir,async frame=>{
            if(mode==1 && frame[0]==5)frame[17]^=1;
            if(mode==2 && frame[0]==4)return false;
            await receiver.Handle(frame);return true;
        },_=>{});
        sender=tx;
        await tx.SendFile(path);
        if(!File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(Path.Combine(dir,Path.GetFileName(path)))))throw new Exception("data");
        for(mode=1;mode<=2;mode++){
            try{await tx.SendFile(path);throw new Exception("accepted corrupted file");}catch(IOException){}
            if(Directory.GetFiles(dir).Length!=1)throw new Exception("orphaned transfer");
        }
        mode=0;File.WriteAllBytes(path,[]);await tx.SendFile(path);
        if(new FileInfo(Path.Combine(dir,"中文 test (1).bin")).Length!=0)throw new Exception("duplicate");
    }
    static async Task Exchange(Link link,string invite,byte[] frame){
        using var cancel=new CancellationTokenSource(12000);
        var ct=cancel.Token;
        var qr=invite.Split('|');
        async Task<ClientWebSocket> Open(string key,bool pair){
            var client=new ClientWebSocket();
            client.Options.RemoteCertificateValidationCallback=(_,cert,_,_)=>cert?.GetCertHashString(HashAlgorithmName.SHA256)==qr[2];
            client.Options.SetRequestHeader("X-Token",key);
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
        link.Received=f=>tcs.TrySetResult(f);
        await c.SendAsync(frame,WebSocketMessageType.Binary,true,ct);
        if(!(await tcs.Task.WaitAsync(ct)).SequenceEqual(frame))throw new Exception("receive");
        await link.Send(frame);n=await c.ReceiveAsync(buf,ct);
        if(!frame.SequenceEqual(buf.Take(n.Count)))throw new Exception("send");
        await Reject(qr[3],true);
        c.Abort();using var next=await Open(key,false);
        await next.ReceiveAsync(buf,ct);link.Forget();await Reject(key,false);
    }
}
