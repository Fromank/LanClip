using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace LanClip;

// 1/2 = clipboard. File messages have a type byte followed by a 16-byte opaque ID.
// 3 = begin (big endian length or -1, UTF-8 name), 4 = data, 5 = SHA-256,
// 6 = ack (1 success, 0 failure), 7 = abandon. One outstanding block per direction.
sealed class Transfers : IDisposable {
    const int Chunk=512*1024;
    const long Limit=8L*1024*1024*1024;
    readonly Func<byte[],Task<bool>> send;
    readonly Action<string> report;
    readonly string folder;
    readonly object gate=new();
    TaskCompletionSource<bool>? pending;
    Guid outgoing;
    bool disposed;
    Guid incoming;
    long expected;
    string name="",temp="";
    FileStream? output;
    IncrementalHash? digest;
    readonly Action<int>? progress;
    readonly FileJournal? journal;
    Guid receivingJob;
    public void Cancel(Guid id){
        journal?.Cancel(id);
        lock(gate){
            if(id==outgoing && !finishing)pending?.TrySetCanceled();
            if(id==receivingJob){if(resumable)_=send(Frame(7,incoming,[]));Reset("已取消");}
        }
    }
    bool finishing;
    public bool Modern {get;init;}
    long offset;
    bool resumable;
    public static void CleanParts(string folder){
        if(!Directory.Exists(folder))return;
        foreach(var path in Directory.EnumerateFiles(folder,".lanclip-*.part"))
            if(Regex.IsMatch(Path.GetFileName(path),@"^\.lanclip-[a-f0-9]{32}\.part$") && File.GetLastWriteTimeUtc(path)<DateTime.UtcNow.AddDays(-1))
                try{File.Delete(path);}catch(IOException){}
    }
    public Transfers(string folder,Func<byte[],Task<bool>> send,Action<string> report,Action<int>? progress=null,FileJournal? journal=null){
        this.journal=journal;
        this.folder=folder;this.send=send;this.report=report;this.progress=progress;
    }
    static byte[] Frame(byte kind,Guid id,ReadOnlySpan<byte> data){
        var buf=new byte[17+data.Length];buf[0]=kind;id.TryWriteBytes(buf.AsSpan(1));data.CopyTo(buf.AsSpan(17));return buf;
    }
    static string SafeName(string raw){
        var value=new string(raw.Select(c=>Path.GetInvalidFileNameChars().Contains(c)||char.IsControl(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format?'_':c).ToArray()).Trim(' ','.');
        if(value.Length==0)value="文件";
        if(Regex.IsMatch(value,@"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])\s*(\.|$)",RegexOptions.IgnoreCase))value="_"+value;
        if(value.Length>180)value=value[..120]+"_"+value[^48..];
        return value;
    }
    async Task Exchange(byte[] packet){
        var ack=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock(gate){if(disposed)throw new IOException();
            if(journal?.Cancelled(outgoing)==true)throw new OperationCanceledException();
            finishing=packet[0]==5;pending=ack;}
        if(!await send(packet) || !await ack.Task.WaitAsync(TimeSpan.FromSeconds(packet[0]==10?180:30)))throw new IOException();
    }
    public async Task SendFile(string path,Guid? ticket=null,string? display=null){
        var id=ticket??Guid.NewGuid();offset=0;
        lock(gate){if(disposed || outgoing!=Guid.Empty)throw new IOException();outgoing=id;}
        journal?.Begin(id,display??Path.GetFileName(path),-1,path);
        try{
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true);
            var length=file.Length;
            journal?.SetSize(id,length);
            if(length>Limit)throw new InvalidDataException("文件超过 8 GiB");
            var label=display??Path.GetFileName(path);
            var meta=new byte[8+Encoding.UTF8.GetByteCount(label)];
            BinaryPrimitives.WriteInt64BigEndian(meta,length);
            Encoding.UTF8.GetBytes(label,meta.AsSpan(8));
            await Exchange(Frame((byte)(Modern && ticket!=null?10:3),id,meta));
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf=new byte[Chunk];
            long next=0;
            if(offset<0 || offset>length)throw new IOException();
            while(file.Position<offset){
                if(journal?.Cancelled(id)==true)throw new OperationCanceledException();
                int n=await file.ReadAsync(buf.AsMemory(0,(int)Math.Min(Chunk,offset-file.Position)));
                if(n==0)throw new EndOfStreamException();
                hash.AppendData(buf,0,n);
            }
            journal?.Update(id,offset);
            if(offset>0)report($"断点续传 · 已保留 {offset} 字节");
            while(true){
                int n=await file.ReadAsync(buf.AsMemory());if(n==0)break;
                hash.AppendData(buf,0,n);
                await Exchange(Frame(4,id,buf.AsSpan(0,n)));
                journal?.Update(id,file.Position);
                if(Environment.TickCount64>=next){
                    int percent=(int)(file.Position*100/Math.Max(1,length));
                    progress?.Invoke(percent);report($"发送中 {percent}% · {label}");next=Environment.TickCount64+200;
                }
            }
            await Exchange(Frame(5,id,hash.GetHashAndReset()));
            journal?.Update(id,length,"已保存");
            progress?.Invoke(100);
            report("手机已保存 · "+label);
        }catch{
            var cancelled=journal?.Cancelled(id)==true && !finishing;
            journal?.Update(id,result:cancelled?"已取消":"未确认");
            if(!Modern || ticket==null || cancelled)await send(Frame(7,id,[]));
            if(cancelled)throw new OperationCanceledException();
            throw;
        }finally{lock(gate){pending=null;outgoing=Guid.Empty;finishing=false;}}
    }
    void Reset(string state="已中断"){
        if(receivingJob!=Guid.Empty)journal?.Update(receivingJob,result:state);
        receivingJob=Guid.Empty;
        try{output?.Dispose();}catch(IOException){}
        output=null;digest?.Dispose();digest=null;
        if(temp.Length>0 && !(resumable && state=="已中断")){try{File.Delete(temp);}catch{}}
        temp="";resumable=false;
    }
    void Process(byte[] packet,Guid id){
        if(packet[0]==3 || Modern && packet[0]==10){
            if(packet.Length is <26 or >1050)throw new InvalidDataException();
            Reset();
            expected=BinaryPrimitives.ReadInt64BigEndian(packet.AsSpan(17));
            if(expected is <-1 or >Limit)throw new InvalidDataException();
            incoming=id;name=SafeName(Encoding.UTF8.GetString(packet,25,packet.Length-25));
            receivingJob=Guid.NewGuid();journal?.Begin(receivingJob,name,expected);
            Directory.CreateDirectory(folder);
            resumable=packet[0]==10;
            var path=Path.Combine(folder,resumable?".lanclip-"+id.ToString("N")+".part":"."+Guid.NewGuid().ToString("N")+".part");
            if(File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
            output=new FileStream(path,resumable?FileMode.OpenOrCreate:FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
            temp=path;
            digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            if(output.Length>expected && expected>=0)output.SetLength(0);
            if(output.Length>0){
                var block=new byte[Chunk];int n;
                while((n=output.Read(block))>0)digest.AppendData(block,0,n);
                journal?.Update(receivingJob,output.Position);
            }
            report("接收中 · "+name);
            return;
        }
        if(output==null || incoming!=id)throw new InvalidDataException();
        if(packet[0]==4){
            int count=packet.Length-17;
            if(count is <=0 or >Chunk || output.Length+count>(expected<0?Limit:expected))throw new InvalidDataException();
            output.Write(packet,17,count);digest!.AppendData(packet,17,count);journal?.Update(receivingJob,output.Length);return;
        }
        if(packet[0]!=5 || packet.Length!=49 || (expected>=0 && expected!=output.Length) ||
            !CryptographicOperations.FixedTimeEquals(digest!.GetHashAndReset(),packet.AsSpan(17)))throw new InvalidDataException();
        output.Dispose();output=null;
        File.WriteAllText(temp+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n");
        for(int n=0;;n++){
            var leaf=n==0?name:$"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}";
            var path=Path.Combine(folder,leaf);
            try{File.Move(temp,path);temp="";journal?.Update(receivingJob,result:"已保存",name:leaf);Reset();report("已接收 · "+leaf);return;}
            catch(IOException) when(n<9999 && (File.Exists(path)||Directory.Exists(path))){}
        }
    }
    public Task Handle(byte[] packet){
        if(packet.Length<17)return Task.CompletedTask;
        var id=new Guid(packet.AsSpan(1,16));
        bool ok=true;byte[] reply=[1];
        lock(gate){
            if(disposed)return Task.CompletedTask;
            if(packet[0]==6){
                if(outgoing==id){
                    if(Modern && packet.Length==26)offset=BinaryPrimitives.ReadInt64BigEndian(packet.AsSpan(18));
                    pending?.TrySetResult((packet.Length==18 || Modern && packet.Length==26) && packet[17]==1);
                }
                return Task.CompletedTask;
            }
            if(packet[0]==7){
                if(id==incoming)Reset("已取消");
                if(Modern && id==outgoing && !finishing){journal?.Cancel(id);pending?.TrySetCanceled();}
                return Task.CompletedTask;
            }
            try{
                Process(packet,id);
                if(packet[0]==10){reply=new byte[9];reply[0]=1;BinaryPrimitives.WriteInt64BigEndian(reply.AsSpan(1),output!.Position);}
            }catch{if(id==incoming)Reset("失败");ok=false;report("接收失败 · 请检查文件大小和剩余空间");}
        }
        return send(Frame(6,id,ok?reply:[0]));
    }
    public void Dispose(){
        lock(gate){disposed=true;pending?.TrySetResult(false);Reset();}
    }
}
