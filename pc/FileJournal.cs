using System.Text.Json;
namespace LanClip;

sealed class FileJournal {
    public sealed record Entry(Guid Id,string Name,bool Sending,long Total,long Bytes,string Status,
        DateTime Started,string? Source,double Seconds=0){
        public bool Active=>Status=="传输中" || Status=="取消中";
        public string Summary {
            get {
                double speed=Bytes/Math.Max(.1,Seconds);
                string size=Size(Bytes)+(Total>=0?" / "+Size(Total):"");
                if(!Active || speed<=0)return size;
                return size+" · "+Size((long)speed)+"/s"+(Total>Bytes?$" · 约 {Math.Ceiling((Total-Bytes)/speed)} 秒":"");
            }
        }
        static string Size(long n)=>n>=1048576?$"{n/1048576d:0.#} MB":n>=1024?$"{n/1024d:0.#} KB":n+" B";
    }
    readonly object gate=new();
    readonly List<Entry> rows=new();
    const string FileName="transfers.dat";
    public FileJournal(){
        try{
            var data=Vault.Read(FileName);
            if(data!=null)foreach(var item in JsonSerializer.Deserialize<Entry[]>(data)??[])
                rows.Add(item.Active?item with{Status="已中断"}:item);
        }catch(Exception){rows.Clear();}
    }
    void Save(){
        try{Vault.Save(FileName,JsonSerializer.SerializeToUtf8Bytes(rows));}catch(Exception){}
    }
    public Entry[] Snapshot(){lock(gate)return rows.ToArray();}
    public void Clear(){lock(gate){rows.RemoveAll(r=>!r.Active);Save();}}
    public void Begin(Guid id,string name,long size,string? source=null){
        lock(gate){
            rows.RemoveAll(r=>r.Id==id);
            rows.Insert(0,new(id,name,source!=null,size,0,"传输中",DateTime.Now,source));
            foreach(var row in rows.Where(x=>!x.Active).Skip(49).ToArray())rows.Remove(row);
            Save();
        }
    }
    public void SetSize(Guid id,long length){
        lock(gate){
            int i=rows.FindIndex(r=>r.Id==id && r.Active);
            if(i>=0)rows[i]=rows[i] with{Total=length};
        }
    }
    public void Cancel(Guid id){
        lock(gate){
            int i=rows.FindIndex(r=>r.Id==id && r.Active);
            if(i>=0)rows[i]=rows[i] with{Status="取消中"};
        }
    }
    public bool Cancelled(Guid id){lock(gate)return rows.Any(r=>r.Id==id && r.Status=="取消中");}
    public void Update(Guid id,long bytes=-1,string? result=null,string? name=null){
        lock(gate){
            int i=rows.FindIndex(r=>r.Id==id && r.Active);
            if(i<0)return;
            var r=rows[i];
            rows[i]=r with{Bytes=bytes<0?r.Bytes:bytes,Seconds=(DateTime.Now-r.Started).TotalSeconds,
                Status=result??r.Status,Name=name??r.Name};
            if(result!=null)Save();
        }
    }
}
