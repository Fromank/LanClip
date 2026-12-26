using System.Net.Http;
using System.Text.Json;
using System.Windows;
namespace LanClip;
public partial class MainWindow{
    const string Releases="https://github.com/Fromank/LanClip/releases/";
    static readonly HttpClient http=new(){Timeout=TimeSpan.FromMinutes(5),MaxResponseContentBufferSize=65536};
    internal static JsonElement VerifyManifest(byte[] input){
        var env=JsonSerializer.Deserialize<JsonElement>(input);
        var data=env.GetProperty("data").GetBytesFromBase64();
        using var pub=new StreamReader(typeof(MainWindow).Assembly.GetManifestResourceStream("release.pub")!);
        using var rsa=RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(pub.ReadToEnd()),out _);
        if(!rsa.VerifyData(data,env.GetProperty("signature").GetBytesFromBase64(),HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))
            throw new InvalidDataException();
        return JsonSerializer.Deserialize<JsonElement>(data);
    }
    bool updating;
    async void CheckUpdate(Window owner,bool automatic=false){
        if(updating)return;
        updating=true;
        try{
            if(!automatic)owner.Title="正在检查更新…";
            var release=VerifyManifest(await http.GetByteArrayAsync(Releases+"latest/download/update.json"));
            var v=Version.Parse(release.GetProperty("version").GetString()!);
            if(quitting || !automatic && !owner.IsVisible)return;
            if(v<=typeof(MainWindow).Assembly.GetName().Version){
                if(!automatic)MessageBox.Show(owner,"已是最新版本","随贴");return;
            }
            if(automatic && !IsVisible){
                tray.ShowBalloonTip(4000,"随贴 "+v,"有新版本，请打开设置进行更新",System.Windows.Forms.ToolTipIcon.Info);
                return;
            }
            if(MessageBox.Show(owner,release.GetProperty("notes").GetString()+"\n\n下载并重启随贴？","随贴 "+v,MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            var exe=Environment.ProcessPath!;
            var staged=exe+"."+Guid.NewGuid().ToString("N")+".download";
            var backup=exe+"."+DateTime.UtcNow.Ticks+".bak";
            try{
                owner.Title="正在下载并验证更新…";
                using var input=await http.GetStreamAsync(Releases+"download/v"+v+"/LanClip.exe");
                using(var output=new FileStream(staged,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
                    var block=new byte[131072];int n;
                    while((n=await input.ReadAsync(block))>0){
                        if(output.Length+n>300000000)throw new InvalidDataException();
                        await output.WriteAsync(block.AsMemory(0,n));
                    }
                    output.Position=0;
                    if(!Convert.ToHexString(await SHA256.HashDataAsync(output)).Equals(release.GetProperty("exe").GetString(),StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException();
                }
                if(!owner.IsVisible || quitting)return;
                if(station.Current!=null || link.Journal.Snapshot().Any(j=>j.Active)){
                    MessageBox.Show(owner,"还有文件在传输，请在完成后更新。");return;
                }
                File.Replace(staged,exe,backup);
                try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe,"--relaunch "+Environment.ProcessId){UseShellExecute=false});}
                catch{File.Replace(backup,exe,null);throw;}
                ExitApp();
            }finally{if(File.Exists(staged))File.Delete(staged);}
        }catch(Exception){
            if(!automatic && owner.IsVisible)MessageBox.Show(owner,"无法完成更新，请检查 GitHub 连接、安装目录权限和版本签名。","随贴");
        }finally{updating=false;if(!automatic && owner.IsVisible)owner.Title="随贴 · 设置与诊断";}
    }
}
