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
    public Transfers(string folder,Func<byte[],Task<bool>> send,Action<string> report){
        this.folder=folder;this.send=send;this.report=report;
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
        lock(gate){if(disposed)throw new IOException();pending=ack;}
        if(!await send(packet) || !await ack.Task.WaitAsync(TimeSpan.FromSeconds(30)))throw new IOException();
    }
    public async Task SendFile(string path){
        var id=Guid.NewGuid();
        lock(gate){if(disposed || outgoing!=Guid.Empty)throw new IOException();outgoing=id;}
        try{
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,true);
            var length=file.Length;
            if(length>Limit)throw new InvalidDataException("文件超过 8 GiB");
            var label=Path.GetFileName(path);
            var meta=new byte[8+Encoding.UTF8.GetByteCount(label)];
            BinaryPrimitives.WriteInt64BigEndian(meta,length);
            Encoding.UTF8.GetBytes(label,meta.AsSpan(8));
            await Exchange(Frame(3,id,meta));
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf=new byte[Chunk];
            long next=0;
            while(true){
                int n=await file.ReadAsync(buf.AsMemory());if(n==0)break;
                hash.AppendData(buf,0,n);
                await Exchange(Frame(4,id,buf.AsSpan(0,n)));
                if(Environment.TickCount64>=next){report($"发送中 {file.Position*100/Math.Max(1,length)}% · {label}");next=Environment.TickCount64+200;}
            }
            await Exchange(Frame(5,id,hash.GetHashAndReset()));
            report("手机已保存 · "+label);
        }catch{
            await send(Frame(7,id,[]));throw;
        }finally{lock(gate){pending=null;outgoing=Guid.Empty;}}
    }
    void Reset(){
        try{output?.Dispose();}catch(IOException){}
        output=null;digest?.Dispose();digest=null;
        if(temp.Length>0){try{File.Delete(temp);}catch{}temp="";}
    }
    void Process(byte[] packet,Guid id){
        if(packet[0]==3){
            if(packet.Length is <26 or >1050)throw new InvalidDataException();
            Reset();
            expected=BinaryPrimitives.ReadInt64BigEndian(packet.AsSpan(17));
            if(expected is <-1 or >Limit)throw new InvalidDataException();
            incoming=id;name=SafeName(Encoding.UTF8.GetString(packet,25,packet.Length-25));
            Directory.CreateDirectory(folder);
            var path=Path.Combine(folder,"."+Guid.NewGuid().ToString("N")+".part");
            output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            temp=path;
            digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            report("接收中 · "+name);
            return;
        }
        if(output==null || incoming!=id)throw new InvalidDataException();
        if(packet[0]==4){
            int count=packet.Length-17;
            if(count is <=0 or >Chunk || output.Length+count>(expected<0?Limit:expected))throw new InvalidDataException();
            output.Write(packet,17,count);digest!.AppendData(packet,17,count);return;
        }
        if(packet[0]!=5 || packet.Length!=49 || (expected>=0 && expected!=output.Length) ||
            !CryptographicOperations.FixedTimeEquals(digest!.GetHashAndReset(),packet.AsSpan(17)))throw new InvalidDataException();
        output.Dispose();output=null;
        File.WriteAllText(temp+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n");
        for(int n=0;;n++){
            var leaf=n==0?name:$"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}";
            var path=Path.Combine(folder,leaf);
            try{File.Move(temp,path);temp="";Reset();report("已接收 · "+leaf);return;}
            catch(IOException) when(n<9999 && (File.Exists(path)||Directory.Exists(path))){}
        }
    }
    public Task Handle(byte[] packet){
        if(packet.Length<17)return Task.CompletedTask;
        var id=new Guid(packet.AsSpan(1,16));
        bool ok=true;
        lock(gate){
            if(disposed)return Task.CompletedTask;
            if(packet[0]==6){
                if(outgoing==id)pending?.TrySetResult(packet.Length==18 && packet[17]==1);
                return Task.CompletedTask;
            }
            if(packet[0]==7){if(id==incoming)Reset();return Task.CompletedTask;}
            try{Process(packet,id);}catch{if(id==incoming)Reset();ok=false;report("接收失败 · 请检查文件大小和剩余空间");}
        }
        return send(Frame(6,id,[(byte)(ok?1:0)]));
    }
    public void Dispose(){
        lock(gate){disposed=true;pending?.TrySetResult(false);Reset();}
    }
}
