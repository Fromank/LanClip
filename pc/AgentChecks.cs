using System.Net.WebSockets;
using System.Windows.Threading;

namespace LanClip;

// Isolated, loopback-only paired phone for testing the real CLI and MCP client.
static class AgentChecks {
    public static void Run(Guid instance,string log,Action<string> report){
        var ui=Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(ui));
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var link=new Link(true);
        var station=new Station(link);
        using var agent=new AgentEndpoint(link,station,ui,"LanClip.Agent.test."+instance.ToString("N"));
        var ct=limit.Token;
        async Task Phone(){
            var parts=link.Invite("127.0.0.1").Split('|');
            using var ws=new ClientWebSocket();
            ws.Options.RemoteCertificateValidationCallback=(_,cert,_,_)=>cert?.GetCertHashString(HashAlgorithmName.SHA256)==parts[2];
            ws.Options.SetRequestHeader("X-Pair","1");
            ws.Options.SetRequestHeader("X-Token",parts[3]);
            ws.Options.SetRequestHeader("X-Files","1");
            ws.Options.SetRequestHeader("X-Station","1");
            await ws.ConnectAsync(new Uri($"wss://127.0.0.1:{Link.TestPort}/clip"),ct);
            var folder=Path.Combine(Vault.Dir,"test-phone");
            using var files=new Transfers(folder,async reply=>{
                await ws.SendAsync(reply,WebSocketMessageType.Binary,true,ct);
                return true;
            },message=>{
                if(message.StartsWith("已接收")){
                    var path=Path.Combine(folder,message.Substring("已接收 · ".Length));
                    using var input=File.OpenRead(path);
                    report("received "+Convert.ToHexString(SHA256.HashData(input)));
                }
            }){Modern=true};
            var buffer=new byte[600000];
            while(!ct.IsCancellationRequested){
                int len=0;
                WebSocketReceiveResult res;
                do{
                    res=await ws.ReceiveAsync(new ArraySegment<byte>(buffer,len,buffer.Length-len),ct);
                    len+=res.Count;
                }while(!res.EndOfMessage);
                if(res.MessageType==WebSocketMessageType.Close)return;
                if(res.MessageType==WebSocketMessageType.Binary && buffer[0]!=11)await files.Handle(buffer[..len]);
            }
        }
        async Task Test(){
            try{
                await link.Start();
                var phone=Phone();
                agent.Start();
                while(!File.Exists(log+".stop")){
                    if(phone.IsCompleted)await phone;
                    await station.Pump();
                    await Task.Delay(80,ct);
                }
                if(station.Jobs.Count!=0)throw new Exception("unprocessed file");
                report("PASS");
            }finally{limit.Cancel();await link.Close();}
        }
        var test=Test();
        var frame=new DispatcherFrame();
        test.GetAwaiter().OnCompleted(()=>frame.Continue=false);
        Dispatcher.PushFrame(frame);
        test.GetAwaiter().GetResult();
    }
}
