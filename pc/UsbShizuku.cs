using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LanClip;

// This is a per-PC, opt-in binding. No TCP discovery or ADB pairing.
sealed record UsbBinding(string Adb,string Serial,string Peer,bool Enabled=true) {
    public static bool LocalAdb(string path)=>Path.IsPathFullyQualified(path) &&
        char.IsAsciiLetter(path[0]) && path[1]==':' &&
        string.Equals(Path.GetFileName(path),"adb.exe",StringComparison.OrdinalIgnoreCase);
    public bool Valid => Regex.IsMatch(Serial,@"\A[A-Za-z0-9_-]{4,80}\z") &&
        Serial!="unknown" && Peer.Length==64 && LocalAdb(Adb);
    public static UsbBinding? Load(){
        try{
            var item=JsonSerializer.Deserialize<UsbBinding>(Vault.Read("usb.dat")??[]);
            return item?.Valid==true?item:null;
        }catch{return null;}
    }
    public void Save()=>Vault.Save("usb.dat",JsonSerializer.SerializeToUtf8Bytes(this));
}

sealed class UsbShizuku(Link link):IDisposable {
    readonly CancellationTokenSource stop=new();
    volatile UsbBinding? binding=UsbBinding.Load();
    public UsbBinding? Current=>binding?.Peer==link.PeerId?binding:null;
    public volatile string Status="等待 USB 连接";
    public void Configure(UsbBinding item){
        if(!item.Valid || item.Peer!=link.PeerId || (!File.Exists(item.Adb) && item.Enabled))
            throw new InvalidOperationException("请检查 USB 设备、配对和 adb.exe 路径");
        item.Save();
        binding=item;
        Status=item.Enabled?"等待检测":"未启用";
    }
    public void Start()=>_=Task.Run(Watch);
    public void Dispose()=>stop.Cancel();

    internal static async Task<string> Run(string path,CancellationToken token,params string[] args){
        var info=new ProcessStartInfo(path){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            WorkingDirectory=Path.GetDirectoryName(path)!
        };
        foreach(var arg in args)info.ArgumentList.Add(arg);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        token.ThrowIfCancellationRequested();
        using var p=Process.Start(info)??throw new IOException();
        try{
            var output=p.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors=p.StandardError.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            await errors;
            return p.ExitCode==0?(await output).Trim():"";
        }catch{
            try{if(!p.HasExited)p.Kill();}catch{}
            throw;
        }
    }

    // Official 13.6 starter, only from the installed package. No user-provided shell text.
    const string StartCommand = """
        if pidof shizuku_server >/dev/null; then echo running; exit 0; fi
        [ "$(getprop sys.boot_completed)" = 1 ] || exit 1
        apk=$(pm path moe.shizuku.privileged.api | head -n 1)
        case "$apk" in package:/data/app/*/base.apk) ;; *) exit 1;; esac
        dir=$(dirname "${apk#package:}")
        for f in "$dir"/lib/*/libshizuku.so; do
            [ -x "$f" ] || continue
            "$f" >/dev/null 2>&1 || exit 1
            sleep 1
            pidof shizuku_server >/dev/null && echo started
            exit 0
        done
        exit 1
        """;

    internal static async Task<string> Probe(UsbBinding item,Func<bool> allowed,
        Func<string[],Task<string>> adb){
        if(!item.Enabled || !item.Valid || !allowed())return "已暂停";
        // -d requires a single authorized USB transport. Recheck the binding before any shell call.
        var serial=await adb(["-d","get-serialno"]);
        if(serial!=item.Serial)return "等待已绑定手机通过 USB 连接";
        if(!allowed())return "已暂停";
        return await adb(["-s",item.Serial,"shell",StartCommand.Replace("\r","")]) switch {
            "running"=>"Shizuku 已在运行",
            "started"=>"已通过 USB 启动 Shizuku",
            _=>"未能启动，请检查手机授权和 Shizuku 版本"
        };
    }

    async Task Watch(){
        while(!stop.IsCancellationRequested){
            int seconds=12;
            try{
                var item=Current;
                if(item?.Enabled==true){
                    bool Allowed()=>!stop.IsCancellationRequested && Current==item && !link.Paused;
                    Status=await Probe(item,Allowed,args=>Run(item.Adb,stop.Token,args));
                    if(Status.StartsWith("未能"))seconds=60;
                }
            }catch{Status="USB 检测失败，请检查 adb.exe";seconds=60;}
            try{await Task.Delay(TimeSpan.FromSeconds(seconds),stop.Token);}
            catch(OperationCanceledException){break;}
        }
    }
}
