using System.Text;
using System.Text.Json;

namespace LanClip;

// Each staged copy has its own random ticket. A peer can only request advertised tickets.
sealed record Parcel(Guid Id,string Name,long Size,DateTime Expires,string Peer="",bool Offer=false,int Attempts=0){
    public string Local()=>Path.Combine(Vault.Dir,"station",Id.ToString("N"));
}
sealed class Station {
    readonly Link link;
    readonly List<Parcel> jobs=new();
    public IReadOnlyList<Parcel> Jobs=>jobs;
    public Parcel[] Remote {get;private set;}=[];
    public Guid? Current {get;private set;}
    DateTime retry,clean,broadcast;
    Transfers? session;
    const long Limit=8L*1024*1024*1024;
    public Station(Link link){
        this.link=link;
        Directory.CreateDirectory(Path.Combine(Vault.Dir,"station"));
        if(Vault.Read("station.dat") is byte[] data)jobs.AddRange(JsonSerializer.Deserialize<Parcel[]>(data)??[]);
        foreach(var file in Directory.GetFiles(Path.Combine(Vault.Dir,"station")))
            if(Guid.TryParseExact(Path.GetFileName(file),"N",out var id) && !jobs.Any(j=>j.Id==id))
                try{File.Delete(file);}catch(IOException){}
    }
    void Save(){Vault.Save("station.dat",JsonSerializer.SerializeToUtf8Bytes(jobs));broadcast=default;}
    public async Task Stage(string source,bool offer,Guid? ticket=null){
        var peer=link.PeerId;
        if(peer.Length==0)throw new IOException("请先配对");
        var file=new FileInfo(source);
        var item=new Parcel(ticket??Guid.NewGuid(),file.Name,file.Length,DateTime.UtcNow.AddDays(1),peer,offer);
        if(item.Size>Limit)throw new IOException("单个文件不能超过 8 GiB");
        bool created=false;
        try{
            await Task.Run(()=>{
                using var input=File.OpenRead(source);
                using var output=new FileStream(item.Local(),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                created=true;
                input.CopyTo(output);
                if(output.Length!=item.Size)throw new IOException("源文件大小已改变");
            });
            if(peer!=link.PeerId || jobs.Count>=50 || ticket!=null && link.Paused)throw new IOException("配对状态已变化、已暂停或队列已满");
            jobs.Add(item);Save();
        }catch{jobs.Remove(item);if(created)File.Delete(item.Local());throw;}
    }
    public void Forget(){Remote=[];foreach(var j in jobs.ToArray())Remove(j.Id);}
    public void Remove(Guid id){
        if(Current==id)link.Files?.Cancel(id);
        jobs.RemoveAll(j=>j.Id==id);Save();
        try{File.Delete(new Parcel(id,"",0,default).Local());}catch(IOException){}
    }
    public void Retry(Guid id){
        int index=jobs.FindIndex(j=>j.Id==id);
        if(index<0)return;
        jobs[index]=jobs[index] with{Offer=false,Attempts=0};retry=default;Save();
    }
    public void Receive(byte[] data){
        if(link.Files?.Modern!=true || data.Length>65536)return;
        try{
            if(data[0]==11){
                var items=JsonSerializer.Deserialize<Parcel[]>(data.AsSpan(1))??[];
                Remote=items.Where(j=>j.Name is {Length:>0 and <=255} && j.Size is >=0 and <=Limit && j.Expires>DateTime.UtcNow)
                    .Take(50).Select(j=>new Parcel(j.Id,Path.GetFileName(j.Name),j.Size,j.Expires)).ToArray();
            }else if(data[0]==12 && Guid.TryParse(Encoding.ASCII.GetString(data,1,data.Length-1),out var id) &&
                jobs.Any(j=>j.Id==id && j.Offer && j.Peer==link.PeerId && j.Expires>DateTime.UtcNow))Retry(id);
        }catch(Exception){}
    }
    public Task<bool> Fetch(Guid id)=>link.Send([12,..Encoding.ASCII.GetBytes(id.ToString())]);
    public async Task Pump(){
        var now=DateTime.UtcNow;
        if(now>=clean){
            clean=now.AddMinutes(1);
            foreach(var item in jobs.Where(j=>j.Id!=Current && (j.Expires<now || j.Peer!=link.PeerId)).ToArray())Remove(item.Id);
            Transfers.CleanParts(link.Inbox);
        }
        var files=link.Files;
        if(files!=session){session=files;broadcast=default;if(files==null)Remote=[];retry=default;}
        if(files==null || !link.Connected)return;
        if(files.Modern && now>=broadcast){
            broadcast=now.AddSeconds(8);
            var offers=jobs.Where(j=>j.Offer && j.Peer==link.PeerId && j.Expires>now).Select(j=>new{j.Id,j.Name,j.Size,j.Expires});
            await link.Send([11,..JsonSerializer.SerializeToUtf8Bytes(offers)]);
        }
        if(Current!=null || now<retry || files!=link.Files)return;
        var next=jobs.FirstOrDefault(j=>!j.Offer && j.Peer==link.PeerId && j.Expires>now && j.Attempts<3);
        if(next==null)return;
        Current=next.Id;
        try{
            await Task.Run(()=>files.SendFile(next.Local(),next.Id,next.Name));
            Remove(next.Id);
        }catch(OperationCanceledException){Remove(next.Id);}
        catch(Exception){
            var i=jobs.IndexOf(next);
            if(i>=0){
                jobs.RemoveAt(i);
                jobs.Add(next with{Attempts=next.Attempts+(link.Connected && link.Files==files?1:0)});
                retry=now.AddSeconds(4);Save();
            }
        }finally{
            Current=null;
            if(!jobs.Any(j=>j.Id==next.Id))try{File.Delete(next.Local());}catch(IOException){}
        }
    }
}
