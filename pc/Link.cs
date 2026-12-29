global using Microsoft.Extensions.Hosting;
global using System;
global using System.IO;
global using System.Linq;
global using System.Collections.Generic;
global using System.Threading;
global using System.Threading.Tasks;
global using System.Security.Cryptography;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace LanClip;

static class Vault
{
    public static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LanClip");
    public static byte[] Protect(byte[] data) => ProtectedData.Protect(data,null,DataProtectionScope.CurrentUser);
    public static byte[] Open(byte[] data) => ProtectedData.Unprotect(data,null,DataProtectionScope.CurrentUser);
    public static void Save(string file,byte[] data){
        string path=Path.Combine(Dir,file);
        File.WriteAllBytes(path+".tmp",Protect(data));
        File.Move(path+".tmp",path,true);
    }
    public static byte[]? Read(string file){
        string path=Path.Combine(Dir,file);
        return File.Exists(path)?Open(File.ReadAllBytes(path)):null;
    }
}

sealed class Link
{
    public const int Port=39451, Max=16*1024*1024;
    public const int TestPort=39453;
    readonly object gate=new();
    readonly X509Certificate2 cert;
    readonly string pin;
    readonly bool test;
    WebApplication? host;
    readonly CancellationTokenSource stop=new();
    WebSocket? socket;
    byte[]? secret=Vault.Read("peer");
    byte[]? invite;
    long until;
    bool paused;
    public bool Connected {get {lock(gate)return socket?.State==WebSocketState.Open;} }
    public bool Paired {get {lock(gate)return secret!=null;} }
    public bool Paused { get {lock(gate)return paused;} set {lock(gate){paused=value;if(value){socket?.Abort();socket=null;invite=null;}}} }
    public Func<byte[],Task<bool>>? Received;
    public readonly FileJournal Journal=new();
    bool receipts;
    public string PeerVersion {get;private set;}="";
    public Action<byte[]>? Station;
    public string PeerId {get {lock(gate)return secret==null?"":Convert.ToHexString(SHA256.HashData(secret));}}
    readonly Dictionary<Guid,(WebSocket Peer,TaskCompletionSource<bool?> Done)> waiting=new();
    public enum Delivery { Failed, Sent, Confirmed, Rejected, Unconfirmed }
    public async Task<Delivery> Deliver(byte[] frame){
        if(frame.Length is <2 or >Max+1 || frame[0] is not (1 or 2))return Delivery.Failed;
        Guid id=Guid.NewGuid();
        WebSocket peer;
        TaskCompletionSource<bool?>? done=null;
        lock(gate){
            if(paused || socket==null)return Delivery.Failed;
            peer=socket;
            if(receipts){
                if(waiting.Count>=64)return Delivery.Failed;
                done=new(TaskCreationOptions.RunContinuationsAsynchronously);
                waiting[id]=(peer,done);
            }
        }
        if(done==null)return await SendOn(peer,frame)?Delivery.Sent:Delivery.Failed;
        try{
            var message=new byte[frame.Length+17];message[0]=8;
            id.TryWriteBytes(message.AsSpan(1));frame.CopyTo(message,17);
            if(!await SendOn(peer,message))return Delivery.Failed;
            var ok=await done.Task.WaitAsync(TimeSpan.FromSeconds(12));
            return ok switch{true=>Delivery.Confirmed,false=>Delivery.Rejected,null=>Delivery.Unconfirmed};
        }catch(TimeoutException){return Delivery.Unconfirmed;}
        finally{lock(gate)waiting.Remove(id);}
    }
    public Action<string>? FileStatus;
    public Action<int>? FileProgress;
    public string Inbox {get;}
    public Transfers? Files {get; private set;}
    public Link(bool testMode=false){
        test=testMode;
        Inbox=Path.Combine(test?Vault.Dir:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads"),"随贴");
        var pfx=Vault.Read("identity");
        if(pfx==null){
            using var key=RSA.Create(2048);
            var req=new CertificateRequest("CN=lanclip.local",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            var names=new SubjectAlternativeNameBuilder();names.AddDnsName("lanclip.local");
            req.CertificateExtensions.Add(names.Build());
            using var temp=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddYears(10));
            pfx=temp.Export(X509ContentType.Pfx);
            Vault.Save("identity",pfx);
        }
        cert=X509CertificateLoader.LoadPkcs12(pfx,null,X509KeyStorageFlags.UserKeySet);
        pin=Convert.ToHexString(SHA256.HashData(cert.RawData));
    }
    public static bool Private(IPAddress ip){
        byte[] b=ip.GetAddressBytes();
        return b.Length==4 && (b[0]==10 || b[0]==192 && b[1]==168 || b[0]==172 && b[1]>=16 && b[1]<=31);
    }
    public static IEnumerable<UnicastIPAddressInformation> Addresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
        .Where(n=>n.OperationalStatus==OperationalStatus.Up && (n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
        && !System.Text.RegularExpressions.Regex.IsMatch(n.Description+" "+n.Name,"virtual|VMware|vEthernet|VPN|tun|TAP-|Hyper-V|WSL|Loopback",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        .OrderByDescending(n=>n.NetworkInterfaceType==NetworkInterfaceType.Wireless80211)
        .SelectMany(n=>n.GetIPProperties().UnicastAddresses)
        .Where(u=>Private(u.Address) && u.PrefixLength is >= 8 and <= 30);
    bool Allowed(IPAddress? local,IPAddress? remote){
        if(local==null || remote==null)return false;
        if(test)return IPAddress.IsLoopback(local)&&IPAddress.IsLoopback(remote);
        return Private(remote) && Addresses().Any(u=>u.Address.Equals(local)&&new System.Net.IPNetwork(u.Address,u.PrefixLength).Contains(remote));
    }
    public async Task Start(){
        var b=WebApplication.CreateSlimBuilder(new WebApplicationOptions{Args=Array.Empty<string>(),ContentRootPath=AppContext.BaseDirectory});
        b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(o=>{
            o.AddServerHeader=false;
            o.Limits.MaxConcurrentConnections=16;
            o.Limits.MaxConcurrentUpgradedConnections=2;
            o.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(6);
            o.Listen(test?IPAddress.Loopback:IPAddress.Any,test?TestPort:Port,l=>l.UseHttps(cert));
        });
        host=b.Build();
        host.UseWebSockets(new WebSocketOptions{KeepAliveInterval=TimeSpan.FromSeconds(12),KeepAliveTimeout=TimeSpan.FromSeconds(10)});
        host.Run((RequestDelegate)Serve);
        await host.StartAsync();
        if(!test)_=Task.Run(Advertise);
    }
    public string Invite(string address){
        lock(gate){
            invite=RandomNumberGenerator.GetBytes(32);until=Environment.TickCount64+120000;
            return $"LC1|{address}|{pin}|{Convert.ToBase64String(invite)}";
        }
    }
    public void CancelInvite(){lock(gate)invite=null;}
    public void Forget(){
        lock(gate){
            File.Delete(Path.Combine(Vault.Dir,"peer"));secret=null;invite=null;socket?.Abort();socket=null;
        }
    }
    async Task Advertise(){
        while(!stop.IsCancellationRequested){
            try{
                if(!Paused && Paired && !Connected){
                    foreach(var u in Addresses()){
                        using var udp=new UdpClient(new IPEndPoint(u.Address,0)){EnableBroadcast=true};
                        byte[] a=u.Address.GetAddressBytes(),m=u.IPv4Mask.GetAddressBytes();
                        for(int i=0;i<4;i++)a[i]|=(byte)~m[i];
                        await udp.SendAsync(Encoding.ASCII.GetBytes("LC1|"+pin),new IPEndPoint(new IPAddress(a),Port+1));
                    }
                }
            }catch(Exception){}
            await Task.Delay(3500,stop.Token);
        }
    }
    static bool Match(byte[]? expected,byte[] candidate)=> expected!=null && CryptographicOperations.FixedTimeEquals(expected,candidate);
    async Task Serve(HttpContext ctx){
        var c=ctx.Connection;
        if(!Allowed(c.LocalIpAddress,c.RemoteIpAddress) || ctx.Request.Path!="/clip" || !ctx.WebSockets.IsWebSocketRequest){ctx.Response.StatusCode=404;return;}
        bool pairing=ctx.Request.Headers["X-Pair"]=="1";
        byte[] token;
        try{ token=Convert.FromBase64String(ctx.Request.Headers["X-Token"].ToString()); }
        catch(FormatException){ctx.Response.StatusCode=401;return;}
        byte[] current;
        lock(gate){
            if(paused){ctx.Response.StatusCode=503;return;}
            if(pairing && secret==null && Environment.TickCount64<until && Match(invite,token)){
                current=RandomNumberGenerator.GetBytes(32);
                Vault.Save("peer",current);
                secret=current;invite=null;
            }else if(!pairing && Match(secret,token))current=secret!;
            else {ctx.Response.StatusCode=401;return;}
        }
        bool modern=ctx.Request.Headers["X-Station"]=="1";
        bool ack=ctx.Request.Headers["X-Receipts"]=="1";
        using var ws=await ctx.WebSockets.AcceptWebSocketAsync();
        using var files=ctx.Request.Headers["X-Files"]=="1" ?
            new Transfers(Inbox,frame=>SendOn(ws,frame),s=>FileStatus?.Invoke(s),p=>FileProgress?.Invoke(p),Journal){Modern=modern}:null;
        try{
            await ws.SendAsync(Encoding.ASCII.GetBytes("OK|"+Convert.ToBase64String(current)),WebSocketMessageType.Text,true,ctx.RequestAborted);
            if(ack)await ws.SendAsync("RECEIPTS1"u8.ToArray(),WebSocketMessageType.Text,true,ctx.RequestAborted);
            if(modern)await ws.SendAsync("STATION1|1.8.2"u8.ToArray(),WebSocketMessageType.Text,true,ctx.RequestAborted);
            if(files!=null)await ws.SendAsync(Encoding.ASCII.GetBytes("FILES1"),WebSocketMessageType.Text,true,ctx.RequestAborted);
            lock(gate){
                if(paused || secret!=current)return;
                socket?.Abort();socket=ws;Files=files;receipts=ack;
                PeerVersion=modern?ctx.Request.Headers["X-Version"].ToString()[..Math.Min(16,ctx.Request.Headers["X-Version"].ToString().Length)]:"旧版";
            }
            byte[] buf=new byte[65536];
            while(ws.State==WebSocketState.Open){
                using var stream=new MemoryStream();
                WebSocketReceiveResult res;
                do{
                    res=await ws.ReceiveAsync(new ArraySegment<byte>(buf),ctx.RequestAborted);
                    if(res.MessageType!=WebSocketMessageType.Binary || stream.Length+res.Count>Max+18)return;
                    stream.Write(buf,0,res.Count);
                }while(!res.EndOfMessage);
                if(stream.Length<2)return;
                lock(gate)if(paused || socket!=ws)return;
                var bytes=stream.GetBuffer();
                if(ack && bytes[0]==9 && stream.Length==18){
                    var id=new Guid(bytes.AsSpan(1,16));
                    lock(gate)if(waiting.TryGetValue(id,out var item) && item.Peer==ws)item.Done.TrySetResult(bytes[17]==1);
                }else if(ack && bytes[0]==8 && stream.Length>=19 && bytes[17] is 1 or 2){
                    var reply=bytes.AsSpan(0,18).ToArray();reply[0]=9;
                    bool placed=Received!=null && await Received(bytes.AsSpan(17,(int)stream.Length-17).ToArray());
                    reply[17]=(byte)(placed?1:0);
                    if(!await SendOn(ws,reply))return;
                }else if(stream.Length>Max+1)return;
                else if(bytes[0] is 1 or 2){if(Received!=null)await Received(stream.ToArray());}
                else if(modern && bytes[0] is 11 or 12 && stream.Length<=65536)Station?.Invoke(stream.ToArray());
                else if(files!=null && (bytes[0] is >=3 and <=7 || modern && bytes[0]==10))await files.Handle(stream.ToArray());
                else return;
            }
        }catch(WebSocketException){}catch(OperationCanceledException){}
        finally{lock(gate){
            foreach(var item in waiting.Values)if(item.Peer==ws)item.Done.TrySetResult(null);
            if(socket==ws){socket=null;Files=null;}
        }}
    }
    readonly SemaphoreSlim sendLock=new(1);
    public Task<bool> Send(byte[] frame){
        WebSocket? ws;
        lock(gate)ws=socket;
        return SendOn(ws,frame);
    }
    async Task<bool> SendOn(WebSocket? ws,byte[] frame){
        if(ws==null || frame.Length>Max+18)return false;
        await sendLock.WaitAsync();
        try{
            lock(gate)if(ws!=socket || paused)return false;
            using var timeout=new CancellationTokenSource(12000);
            await ws.SendAsync(new ArraySegment<byte>(frame),WebSocketMessageType.Binary,true,timeout.Token);
            return true;
        }catch(Exception){return false;}finally{sendLock.Release();}
    }
    public async Task Close(){
        stop.Cancel();Paused=true;
        if(host!=null)await host.StopAsync(TimeSpan.FromSeconds(2));
        cert.Dispose();
    }
}
