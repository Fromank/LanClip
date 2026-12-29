<p align="center">
  <img src="docs/assets/mark.svg" width="76" alt="随贴">
</p>

<h1 align="center">随贴 LanClip</h1>

<p align="center"><strong>手机截图，电脑粘贴。</strong> 在 Windows 和 Android 间直传文字、图片和文件。</p>

<p align="center">
  <a href="https://github.com/Fromank/LanClip/releases/latest/download/LanClip.exe"><img src="docs/assets/get-windows.svg" alt="下载 Windows x64 免安装版" width="205"></a>
  <a href="https://github.com/Fromank/LanClip/releases/latest/download/LanClip.apk"><img src="docs/assets/get-android.svg" alt="下载 Android 安装包" width="205"></a>
</p>

<p align="center">
  <a href="https://github.com/Fromank/LanClip/releases/latest">发布记录</a> ·
  <a href="out/使用说明.md">使用说明</a> ·
  <a href="agent/README.md">MCP / CLI</a> ·
  <a href="docs/development.md">构建</a>
</p>

![操作示意动画 · 手机截图通过局域网发送，电脑按 Ctrl + V 粘贴到笔记](docs/assets/transfer.svg)

<p align="center"><sub>操作示意　·　开启截图同步后，在电脑上按 Ctrl + V 即可粘贴到支持图片的应用。</sub></p>

> **[1.8.2 更新](https://github.com/Fromank/LanClip/releases/tag/v1.8.2)**　修复部分 OriginOS 手机自动发送文字失败的问题。电脑端可为已绑定的 USB 手机启动 Shizuku，默认关闭。[查看设置步骤](out/使用说明.md)

## 第一次连接

1. **打开两端。** 电脑运行 `LanClip.exe`，手机安装 `LanClip.apk`。需要 Windows 10 2004 或更高版本（x64）和 Android 13 或更高版本。
2. **扫码配对。** 两端连接同一个可信 Wi-Fi，或让电脑连接手机热点。电脑点「配对手机」，手机点「扫码配对」。二维码两分钟内有效，请勿分享。
3. **试一张截图。** 手机开启截图同步并允许照片访问，截一张新图。在电脑聊天框按 <kbd>Ctrl</kbd> + <kbd>V</kbd>，确认图片出现。

## 两端界面

<p align="center">
  <img src="docs/assets/windows.png" alt="Windows 端剪贴板历史和文件发送入口" width="52%">
  <img src="docs/assets/android.png" alt="Android 端剪贴板历史和收藏" width="41%">
</p>

### 文字和图片

| 想做的事 | 怎么操作 |
| --- | --- |
| 找回刚复制的内容 | 电脑按 **Ctrl + Shift + V**，搜索最近 50 条未收藏记录。常用内容可以收藏。 |
| 把手机文字发到电脑 | 复制后点控制中心快捷按钮或通知里的「发送剪贴板」。后台自动发送可选用 Shizuku。 |
| 同步新保存的图片 | 手机在「同步相册」中勾选目录。只同步启用后的新图，旧照片不会整批传输。 |
| 从图片里提取文字 | 电脑按 **Ctrl + Shift + O** 框选区域，调用 Windows 本地 OCR。识别语言取决于已安装的语言包。 |

### 文件互传

- **电脑发到手机**　拖入文件，或按 <kbd>Ctrl</kbd> + <kbd>Shift</kbd> + <kbd>F</kbd> 选择文件。手机收到后可以直接打开或分享。
- **手机发到电脑**　在系统分享菜单里选择随贴。传输中途断线，两端重新连接后可继续传输。
- **让对方稍后取件**　把文件放入「文件中转站」。两端在线时，对方可以按需选择保存。

### 让 Agent 发文件

安装 [MCP 与命令行工具](agent/README.md) 后，可以在 PowerShell 里把生成的文件直接发到已配对的手机。

```powershell
lanclip status
lanclip send "D:\资料\复习.pdf" --wait 15
```

支持 MCP 的客户端可调用 `lanclip_status`、`lanclip_send_file` 和 `lanclip_job`。**只有返回 `saved: true` 才表示手机已确认保存。** 超时后用任务 ID 查询进度，避免重复发送。

## 数据留在哪里

- **连接**　每台电脑配对一部手机。两端通过局域网 TLS 连接，手机校验配对证书。检查更新时会访问 GitHub，传输内容不经过 GitHub。
- **文件**　单个文件最大 8 GiB。发送端会暂存一份未单独加密的副本，成功后移除。过期副本在满 24 小时后由运行中的随贴清理。
- **本地接口**　同一 Windows 用户下的程序可以请求发送本地文件到已配对手机。只向可信的 Agent 授予文件访问权限。接口不提供读取剪贴板的功能。

遇到热点连接、锁屏断开或手机后台限制时，请看[使用说明](out/使用说明.md)。协议、构建和自检步骤见[开发指南](docs/development.md)。

## Star 与版本历程

[![截至 2026 年 12 月 30 日，随贴收到 1 个 Star，已发布三个版本](docs/assets/stars.svg)](https://github.com/Fromank/LanClip/stargazers)

<sub>2026.12.15 — 2026.12.30 · 按北京时间标注 [GitHub Star](https://github.com/Fromank/LanClip/stargazers) 和 [版本发布](https://github.com/Fromank/LanClip/releases) 日期。</sub>
