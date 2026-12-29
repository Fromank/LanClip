using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Windows.Threading;

namespace LanClip;

// Only the desktop process owns the paired connection. Commands are dispatched on
// the same thread as drag-and-drop. No generic clipboard or filesystem RPC.
sealed class AgentEndpoint(Link link,Station station,Dispatcher dispatcher,string name="LanClip.Agent.v1"):IDisposable{
    readonly CancellationTokenSource stop=new();
    readonly Dictionary<Guid,string> preparing=[];
    readonly Dictionary<Guid,string> failed=[];
    readonly SemaphoreSlim clients=new(8);
    public static bool LocalFile(string value){
        if(value.Length is <4 or >32000 || !char.IsAsciiLetter(value[0]) || value[1]!=':' ||
            value[2] is not ('\\' or '/') || value.AsSpan(2).Contains(':'))return false;
        try{
            var full=Path.GetFullPath(value);
            if(new DriveInfo(full).DriveType is not (DriveType.Fixed or DriveType.Removable))return false;
            var file=new FileInfo(full);
            if(!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint))return false;
            for(var folder=file.Directory;folder!=null;folder=folder.Parent)
                if(folder.Attributes.HasFlag(FileAttributes.ReparsePoint))return false;
            return true;
        }catch(Exception){return false;}
    }
    static object Error(string message)=>new{ok=false,error=message};
    NamedPipeServerStream Create(){
        using var me=WindowsIdentity.GetCurrent();
        var acl=new PipeSecurity();
        acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),
            PipeAccessRights.FullControl,AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(me.User!,PipeAccessRights.FullControl,AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(name,PipeDirection.InOut,9,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,4096,4096,acl);
    }
    public void Start()=>_=Task.Run(Listen);
    public void Dispose()=>stop.Cancel();
    async Task Listen(){
        while(!stop.IsCancellationRequested){
            NamedPipeServerStream? pipe=null;
            try{
                pipe=Create();
                await pipe.WaitForConnectionAsync(stop.Token);
                if(!clients.Wait(0))continue;
                _=Serve(pipe);
                pipe=null;
            }catch(OperationCanceledException){break;}
            catch(Exception){await Task.Delay(1000);}
            finally{pipe?.Dispose();}
        }
    }
    async Task Serve(NamedPipeServerStream pipe){
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var ct=timeout.Token;
        try{
            var data=new byte[131072];
            int used=0;
            while(used<data.Length){
                int count=await pipe.ReadAsync(data.AsMemory(used),ct);
                if(count==0)return;
                int end=Array.IndexOf(data,(byte)10,used,count);
                used+=count;
                if(end<0)continue;
                object reply;
                try{
                    var request=JsonSerializer.Deserialize<JsonElement>(data.AsSpan(0,end));
                    reply=await dispatcher.InvokeAsync(()=>Handle(request),DispatcherPriority.Normal,ct);
                }catch(JsonException){reply=Error("无效的 JSON 请求");}
                await pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(reply),ct);
                return;
            }
        }catch(Exception){/* A disconnected caller can look up its original ticket. */}
        finally{pipe.Dispose();clients.Release();}
    }
    internal object Handle(JsonElement request){
        dispatcher.VerifyAccess();
        if(request.ValueKind!=JsonValueKind.Object)return Error("请求格式错误");
        string Field(string key)=>request.TryGetProperty(key,out var prop) && prop.ValueKind==JsonValueKind.String?prop.GetString()!:"";
        var method=Field("op");
        if(method=="status")return new{ok=true,version=typeof(MainWindow).Assembly.GetName().Version!.ToString(3),paired=link.Paired,connected=link.Connected,
            paused=link.Paused,canSend=link.Connected && link.Files!=null && !link.Paused,
            queued=station.Jobs.Count,active=station.Current!=null};
        if(!Guid.TryParseExact(Field("id"),"D",out var id) || id==Guid.Empty)return Error("需要有效的任务 ID");
        if(method=="job")return Describe(id);
        if(method!="send")return Error("不支持的命令");
        var source=Field("path");
        if(preparing.TryGetValue(id,out var pending))return pending==source?Describe(id):Error("任务 ID 已占用");
        if(failed.ContainsKey(id) || station.Jobs.Any(j=>j.Id==id) || link.Journal.Snapshot().Any(j=>j.Id==id))
            return Error("任务已存在，请按 ID 查询");
        if(!link.Paired || link.Paused)return Error("请先配对并恢复同步");
        var offline=request.TryGetProperty("allowOffline",out var flag) && flag.ValueKind==JsonValueKind.True;
        if(!offline && (!link.Connected || link.Files==null))return Error("手机未连接或不支持文件接收，未排队");
        if(preparing.Count>=3 || station.Jobs.Count+preparing.Count>=50)return Error("队列忙，请稍后重试");
        if(!LocalFile(source))return Error("只允许存在的本地普通文件，需绝对路径，不支持网络路径、目录或链接");
        try{
            if(new FileInfo(source).Length>8L*1024*1024*1024)return Error("超过 8 GiB");
        }catch(Exception){return Error("文件已移动或没有读取权限");}
        preparing.Add(id,source);
        _=Prepare(id,source);
        return Describe(id);
    }
    async Task Prepare(Guid id,string source){
        try{await station.Stage(source,false,id);}
        catch(Exception){
            if(failed.Count>=50)failed.Remove(failed.Keys.First());
            failed[id]="暂存失败，请检查文件权限、磁盘空间和配对状态";
        }finally{preparing.Remove(id);}
    }
    object Describe(Guid id){
        if(preparing.ContainsKey(id))return new{ok=true,id,state="preparing",saved=false};
        if(failed.TryGetValue(id,out var error))return new{ok=false,id,state="failed",saved=false,error};
        var job=station.Jobs.FirstOrDefault(j=>j.Id==id);
        var record=link.Journal.Snapshot().FirstOrDefault(r=>r.Id==id && r.Sending);
        if(job==null && record==null)return new{ok=false,id,state="unknown",saved=false,error="未找到任务，可能已清理。请核对手机后再决定是否重发"};
        bool saved=record?.Status=="已保存";
        string state=saved?"saved":record?.Status=="已取消"?"cancelled":job?.Attempts>=3?"failed":
            record?.Active==true?"sending":job!=null?"queued":"unconfirmed";
        return new{ok=state is not ("failed" or "cancelled" or "unconfirmed"),id,state,saved,
            bytes=record?.Bytes??0,total=job?.Size??record?.Total,connected=link.Connected};
    }
}
