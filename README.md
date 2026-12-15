# 随贴 LanClip

随贴在 Windows 和 Android 之间通过局域网同步文字、截图和选定相册的新图，也能双向传文件。电脑保留最近 50 条未收藏记录。使用步骤见 [使用说明](out/使用说明.md)。

仓库包含源码和构建脚本。构建后在 `out` 目录取得 Windows x64 程序和 Android 安装包。手机需要 Android 13 或更高版本。

## 工程

- pc 是 .NET 10 WPF 应用。Link.cs 负责局域网地址限制、TLS、一次性二维码和单手机认证。History.cs 通过 Windows 内置 SQLite 和 DPAPI 保存内容。
- android 是 Kotlin 原生工程。Wire.kt 用固定证书的 OkHttp WebSocket，Sync.kt 负责常驻通知、接收和截图监听。Reader.kt 是可选的 Shizuku UserService。扫码采用 ZXing。未使用无障碍、Root 或第三方中转。
- Windows 监听 IPv4 TCP 39451，在 WebSocket 升级前检查私网和网卡子网。未连接时通过 UDP 39452 广播电脑证书指纹，手机仍需验证 TLS。剪贴板不提供离线补发或送达回执。
- 1.1 版的 Albums.kt 用主存储媒体库的版本和代次筛选新图，完整目录匹配。两端 Transfers 通过 X-Files 和 FILES1 协商文件能力，复用已认证的连接。类型 3–7 分别为开始、数据、摘要、应答和中止。每块最大 512 KiB，等待接收方应答后继续，末块校验 SHA-256 后发布文件。测试模式只监听回环 TCP 39453。
- Android 端专为机主主用户环境设计。Shizuku 通过 Android 内部剪贴板接口读取主用户文本，系统更新、工作资料和厂商后台管控都可能影响它。

## 在 Windows 上构建

1. 将 .NET 10 SDK 解压到项目的 `.tools/dotnet`，确保该目录下有 `dotnet.exe`。
2. 安装 Android Studio 和 Android SDK，包含平台 37、Build Tools 36.0.0。按本机路径调整 `build.ps1` 中的 `JAVA_HOME` 和 `$bt`。在 `android/local.properties` 写入 SDK 路径，例如 `sdk.dir=D:/Android sdk`。
3. 在 PowerShell 7 中进入项目目录，首次运行 `./build.ps1 -Online`。构建前退出运行中的随贴，避免占用目标文件。

后续构建可运行 `./build.ps1` 复用 Gradle 缓存。AIDL 使用相对路径预生成，避免 Windows 下中文父目录导致构建失败。android/deps.ps1 下载本地 AAR 和 JAR。首次发布的签名密钥保存在 %LOCALAPPDATA%\LanClipBuild，密码由当前用户 DPAPI 保护。不要分发签名密钥。若丢失密钥，旧安装无法直接覆盖更新。

## 自检

在项目根目录从 PowerShell 执行以下命令，使用临时历史和回环监听，不访问用户剪贴板。

~~~powershell
Start-Process -FilePath .\out\LanClip.exe -WindowStyle Hidden -ArgumentList '--test run .tools/check.log' -Wait
Get-Content .tools/check.log -Tail 2
~~~

测试包括 50 条轮换、收藏例外、清空、重新打开数据库、图片编解码、拒绝非法令牌、同一码重用失败、重新连接及解绑，以及文件分块、摘要错误、中断清理、重名和空文件。--test run .tools/render.log --preview 只渲染示例窗口。android/app/src/debug 下的 Probe.kt 仅用于模拟器内的连接测试，不在正式 APK 中。

模拟器相机测试使用 --test run <日志路径> --device --camera。测试模拟器的内部地址为 10.0.2.15，先在该模拟器执行 adb reverse tcp:39451 tcp:39453，虚拟相机读取日志同名 PNG。向日志路径追加 .file 的测试文件会发往模拟器，.stop 会结束测试。不要在真实设备上做此测试。
