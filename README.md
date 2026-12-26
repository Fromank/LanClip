# 随贴 LanClip 1.8

[下载 Windows 和 Android 版](https://github.com/Fromank/LanClip/releases/latest) · [使用说明](out/使用说明.md)

电脑支持离线 OCR、二维码和自定义快捷键，手机支持全文搜索、收藏和图片放大。两端可离线排队、按需取件和断点续传。

随贴在 Windows 和 Android 之间通过局域网同步文字、截图和选定相册的新图，也能双向传文件。电脑保留最近 50 条未收藏记录。使用步骤见 [使用说明](out/使用说明.md)。

仓库包含源码和构建脚本。构建后在 `out` 目录取得 Windows x64 程序和 Android 安装包。电脑需要 Windows 10 2004 或更高版本，手机需要 Android 13 或更高版本。

## 工程

- pc 是 .NET 10 WPF 应用。Link.cs 负责局域网地址限制、TLS、一次性二维码和单手机认证。History.cs 通过 Windows 内置 SQLite 和 DPAPI 保存内容。
- android 是 Kotlin 原生工程。Wire.kt 用固定证书的 OkHttp WebSocket，Sync.kt 负责常驻通知、接收和截图监听。Reader.kt 是可选的 Shizuku UserService。扫码采用 ZXing。未使用无障碍、Root 或第三方中转。
- Windows 监听 IPv4 TCP 39451，在 WebSocket 升级前检查私网和网卡子网。未连接时通过 UDP 39452 广播电脑证书指纹，手机仍需验证 TLS。
- 1.5 版通过 X-Receipts 和 RECEIPTS1 协商剪贴板回执。帧 8 携带 16 字节消息 ID 和原剪贴板帧，帧 9 携带同一个 ID 和写入结果。12 秒未确认或连接中断按未知处理。旧版继续收发帧 1 和 2。离线补传由用户在本机逐条触发。
- 手机的 ClipShelf 保存最近 50 条同步历史，Desk 提供剪贴板、待补传和传输中心。手机 FileLog 和电脑 FileJournal 保存文件任务记录，两端都升级到 1.8 时支持断点续传。
- X-Station 和 STATION1 协商中转能力。帧 10 使用固定任务 ID，开始应答附加 8 字节大端偏移量，双方重新计算前缀摘要并校验完整文件。帧 11 仅列出允许对端取件的副本元数据，帧 12 请求指定的任务 ID。旧版沿用普通文件模式。
- Windows OCR 依赖本机语言包，二维码使用 ZXing.Net。GitHub 只用于检查和下载版本，默认不自动联网检查。更新清单通过随包公钥验证，再核对 SHA-256。自行分发的版本应替换两端更新地址和 android/public/release.pub。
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

增加 --vision 可验证中文 OCR 和二维码，--manifest out/update.json 可验证更新清单和篡改拒绝。模拟器相机模式追加 --interrupt 后第一次取件中途会自动断开并重连。

测试包括精确续传字节计数、50 条轮换、收藏例外、清空、重新打开数据库、图片编解码、拒绝非法令牌、同一码重用失败、重新连接及解绑，以及文件分块、摘要错误、中断清理、重名和空文件。--test run .tools/render.log --preview 只渲染示例窗口。android/app/src/debug 下的 Probe.kt 仅用于模拟器内的连接测试，不在正式 APK 中。

模拟器相机测试使用 --test run <日志路径> --device --camera。测试模拟器的内部地址为 10.0.2.15，先在该模拟器执行 adb reverse tcp:39451 tcp:39453，虚拟相机读取日志同名 PNG。向日志路径追加 .file 的测试文件会发往模拟器，.stop 会结束测试。不要在真实设备上做此测试。
