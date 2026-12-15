using Microsoft.Data.Sqlite;
using System.Text;
using System.Windows.Media.Imaging;
using System.Windows;

namespace LanClip;
sealed record Clip(long Id, bool Star, string Source, string Time,byte[] Frame){
    public bool Picture=>Frame[0]==2;
    public string Text=>Picture?"截图":Encoding.UTF8.GetString(Frame,1,Frame.Length-1);
    public static byte[]? Read(IDataObject obj){
        if(new[]{"ExcludeClipboardContentFromMonitorProcessing","Clipboard Viewer Ignore","application/x-kde-passwordManagerHint"}.Any(k=>obj.GetDataPresent(k,false)))return null;
        foreach(var k in new[]{"CanIncludeInClipboardHistory","CanUploadToCloudClipboard"}){
            if(!obj.GetDataPresent(k,false))continue;
            var policy=obj.GetData(k,false);
            if(policy is MemoryStream m && m.Length>=4 && BitConverter.ToInt32(m.ToArray())==1)continue;
            if(policy is not 1)return null;
        }
        if(obj.GetDataPresent(DataFormats.Bitmap,true)){
            var picture=obj.GetData(DataFormats.Bitmap,true);
            if(picture is BitmapSource source)return Encode(source);
            if(picture is System.Drawing.Bitmap dib){
                using var png=new MemoryStream();
                dib.Save(png,System.Drawing.Imaging.ImageFormat.Png);
                return Pack(2,png.ToArray());
            }
        }
        if(obj.GetData(DataFormats.UnicodeText,true) is not string text || string.IsNullOrEmpty(text))return null;
        if(System.Text.RegularExpressions.Regex.IsMatch(text,@"^\s*\d{4,8}\s*$"))return null;
        return Pack(1,Encoding.UTF8.GetBytes(text));
    }
    public static byte[] Pack(byte kind,byte[] payload){
        byte[] r=new byte[payload.Length+1];r[0]=kind;
        Buffer.BlockCopy(payload,0,r,1,payload.Length);return r;
    }
    public static BitmapImage Decode(byte[] bytes,int start=1,int width=0){
        using var input=new MemoryStream(bytes,start,bytes.Length-start);
        var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;
        image.StreamSource=input;if(width>0)image.DecodePixelWidth=width;
        image.EndInit();image.Freeze();return image;
    }
    public static byte[] Encode(BitmapSource image){
        var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(image));
        using var s=new MemoryStream();enc.Save(s);return Pack(2,s.ToArray());
    }
}
sealed class History:IDisposable{
    readonly SqliteConnection db;
    public readonly List<Clip> Items=new();
    public History(){
        db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(Vault.Dir,"history.db"),Pooling=false}.ToString());
        db.Open();
        Run("PRAGMA secure_delete=ON; CREATE TABLE IF NOT EXISTS clips(id INTEGER PRIMARY KEY, star INTEGER DEFAULT 0, origin TEXT, created TEXT, payload BLOB)");
        Trim();
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT * FROM clips ORDER BY id DESC";
        using var r=cmd.ExecuteReader();
        while(r.Read()){
            try{Items.Add(new Clip(r.GetInt64(0),r.GetBoolean(1),r.GetString(2),r.GetString(3),Vault.Open((byte[])r[4])));}
            catch(CryptographicException){}
        }
    }
    void Run(string sql,long id=0){
        using var cmd=db.CreateCommand();cmd.CommandText=sql;cmd.Parameters.AddWithValue("@id",id);cmd.ExecuteNonQuery();
    }
    public void Add(byte[] frame,string origin){
        if(Items.FirstOrDefault()?.Frame.AsSpan().SequenceEqual(frame)==true)return;
        using var cmd=db.CreateCommand();
        cmd.CommandText="INSERT INTO clips(origin,created,payload) VALUES(@o,@t,@p);SELECT last_insert_rowid()";
        var now=DateTime.Now.ToString("MM-dd HH:mm");
        cmd.Parameters.AddWithValue("@o",origin);cmd.Parameters.AddWithValue("@t",now);cmd.Parameters.AddWithValue("@p",Vault.Protect(frame));
        var id=(long)cmd.ExecuteScalar()!;
        Items.Insert(0,new Clip(id,false,origin,now,frame));Trim();
    }
    void Trim(){
        Run("DELETE FROM clips WHERE star=0 AND id NOT IN (SELECT id FROM clips WHERE star=0 ORDER BY id DESC LIMIT 50)");
        int count=0;Items.RemoveAll(c=>!c.Star && ++count>50);
    }
    public void Toggle(Clip c){
        Run("UPDATE clips SET star=1-star WHERE id=@id",c.Id);
        Items[Items.IndexOf(c)]=c with{Star=!c.Star};Trim();
    }
    public void Delete(Clip c){Run("DELETE FROM clips WHERE id=@id",c.Id);Items.Remove(c);}
    public void Clear(){Run("DELETE FROM clips WHERE star=0");Items.RemoveAll(c=>!c.Star);}
    public void Dispose()=>db.Dispose();
}
