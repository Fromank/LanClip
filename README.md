![随贴 LanClip · Windows 与 Android 局域网互传](docs/assets/lanclip.svg)

<h2 align="center">随贴 · 手机截个图，电脑直接粘贴</h2>

<p align="center">文字、图片和文件在配对设备间直传。连同一个 Wi-Fi，或让电脑连上手机热点。</p>

<p align="center">
  <a href="https://github.com/Fromank/LanClip/releases/latest/download/LanClip.exe"><img src="docs/assets/get-windows.svg" alt="下载 Windows x64 免安装版" width="205"></a>
  &nbsp;
  <a href="https://github.com/Fromank/LanClip/releases/latest/download/LanClip.apk"><img src="docs/assets/get-android.svg" alt="下载 Android 安装包" width="205"></a>
</p>

<p align="center">
  <a href="https://github.com/Fromank/LanClip/releases/latest">版本与校验值</a> ·
  <a href="out/使用说明.md">使用说明</a> ·
  <a href="agent/README.md">MCP 与命令行</a> ·
  <a href="docs/development.md">自己构建</a>
</p>

<p align="center">
  <img src="docs/assets/windows.png" alt="Windows 端的剪贴板历史与发送入口" width="52%">
  &nbsp;
  <img src="docs/assets/android.png" alt="Android 端的剪贴板记录与收藏" width="41%">
</p>

## 第一次连接

1. **打开两端。** 电脑运行 `LanClip.exe`，手机安装 `LanClip.apk`。需要 Windows 10 2004 或更高版本（x64）和 Android 13 或更高版本。
2. **扫码配对。** 连到同一个可信局域网。电脑点「配对手机」，手机点「扫码配对」。二维码两分钟内有效，请别分享。
3. **试一张截图。** 手机开启截图同步并允许照片访问，截一张新图。在电脑聊天框按 <kbd>Ctrl</kbd> + <kbd>V</kbd>，确认图片出现。

> 手机已安装 1.8 的用户只需更新电脑端到 1.8.1。原有配对可以继续用。

## 每天怎么用

| 想做的事 | 操作 |
| --- | --- |
| 找回刚复制的内容 | 在电脑按 **Ctrl + Shift + V**，搜索最近 50 条未收藏记录。常用内容可以收藏。 |
| 把手机文字发到电脑 | 复制后点控制中心快捷按钮或通知里的「发送剪贴板」。需要后台自动发送文字时，可选用 Shizuku。 |
| 同步手机保存的新图片 | 在「同步相册」中勾选目录。只同步启用后的新图，旧照片不会整批上传。 |
| 从图片里提取文字 | 电脑按 **Ctrl + Shift + O** 框选区域，调用 Windows 本地 OCR。识别语言取决于已安装的语言包。 |
| 双向传文件 | 电脑拖入文件，手机通过系统分享选择随贴。断线后可续传，想让对方稍后选取时用「文件中转站」。 |

## 让 Agent 把文件发到手机

电脑端 1.8.1 增加了本地接口。安装 [命令行工具](agent/README.md) 后，可以在 PowerShell 里直接发送文件。

```powershell
lanclip status
lanclip send "D:\资料\复习.pdf" --wait 15
```

[接入 Codex 或其他 MCP 客户端](agent/README.md) 后，可调用 `lanclip_status`、`lanclip_send_file` 和 `lanclip_job`。**只有返回 `saved: true` 才表示手机已确认保存。** 超时后用任务 ID 查询进度，避免重复发送。

## 数据留在哪里

- **连接**　每台电脑配对一部手机。两端通过局域网 TLS 连接，手机校验配对证书。检查更新时会访问 GitHub，传输内容不经过 GitHub。
- **文件**　单个文件最大 8 GiB。发送端会暂存一份未单独加密的副本，成功后移除。过期副本在满 24 小时后由运行中的随贴清理。
- **本地接口**　同一 Windows 用户下的程序可以请求发送本地文件到已配对手机。只向可信的 Agent 授予文件访问权限。接口不提供读取剪贴板的功能。

遇到热点连接、锁屏断开或手机后台限制时，请看[使用说明](out/使用说明.md)。协议、构建和自检步骤见[开发指南](docs/development.md)。
