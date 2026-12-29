# 随贴本地接口

适用于 Windows 电脑端 1.8.1 及以上和 Node.js 20 或更高版本。保留现有手机配对。手机需要支持普通文件接收，使用 1.8 或更高版本可断点续传。

## 从发布包安装

在电脑端完成配对后，从 [1.8.1 发布页](https://github.com/Fromank/LanClip/releases/tag/v1.8.1) 下载 `lanclip-local-agent-1.8.1.tgz`。在下载目录打开 PowerShell，运行以下命令。

```powershell
npm install --global --offline --ignore-scripts --no-audit --no-fund ./lanclip-local-agent-1.8.1.tgz
lanclip status
```

如需接入 Codex CLI，继续运行以下命令，再重新加载客户端。其他支持 stdio 的客户端也可使用相同的 Node 路径和脚本参数。

```powershell
$scriptPath = Join-Path (npm root -g) 'lanclip-local-agent/lanclip.mjs'
codex mcp add lanclip -- (Get-Command node.exe).Source $scriptPath mcp
```

## 给其他 Agent 的使用说明

在用户明确指定要发送的文件后，调用 `lanclip_send_file`，传入本地文件的绝对路径。一次一个。可以先用 `lanclip_status` 查询连接。只有 `saved: true` 才代表手机端已确认保存。返回任务 ID 后用 `lanclip_job` 查进度，超时后不要自动重新发送。对端保存 APK 不代表安装。

| MCP 工具 | 参数 | 用途 |
|---|---|---|
| lanclip_status | 无 | 查询电脑端版本、配对、连接、暂停和队列数量 |
| lanclip_send_file | path，选填 waitSeconds、allowOffline | 暂存一个文件，默认等 10 秒。仅在用户要求离线排队时传 allowOffline=true |
| lanclip_job | id，选填 waitSeconds | 查询这次传输，最多等 30 秒 |

## 从源码配置

支持标准输入输出 MCP 的客户端可使用以下配置。替换为本机实际路径。无需令牌，无需向插件提供手机地址或配对密钥。

```json
{
  "mcpServers": {
    "lanclip": {
      "command": "node",
      "args": ["D:/Tools/LanClip/agent/lanclip.mjs", "mcp"]
    }
  }
}
```

Codex CLI 可在仓库根目录运行以下命令。

```powershell
codex mcp add lanclip -- (Get-Command node.exe).Source (Resolve-Path agent/lanclip.mjs).Path mcp
```

通用命令行在项目根目录下运行 `npm install --global --offline --ignore-scripts --no-audit --no-fund --install-links ./agent` 即可安装。只需 Node.js，无第三方运行依赖。升级插件时重新执行安装命令，重新加载接入它的 MCP 客户端。卸载命令为 `npm uninstall --global lanclip-local-agent`。若已注册 Codex 工具，可用 `codex mcp remove lanclip` 取消注册。

## 无 MCP 的命令行环境

```powershell
node agent/lanclip.mjs status
node agent/lanclip.mjs send "D:\资料\复习.pdf" --wait 15
node agent/lanclip.mjs job "<任务 ID>" --wait 15
```

安装了 lanclip.cmd 的电脑也可用 `lanclip status`、`lanclip send "D:\资料\复习.pdf"`、`lanclip job "<任务 ID>"`。多文件可依次列在 send 后。命令行输出 JSON。状态查询成功或已保存时退出码为 0，失败为 1，处理中为 2。可显式加 --queue 允许离线排队。中途断线时已接收的任务沿用桌面端的续传策略。副本最长保留 24 小时，随贴运行时过期清理。

## 边界与自检

电脑端通过 Windows 本地命名管道提供接口，只允许当前用户，拒绝网络访问。同一用户下的程序都能请求发送本地文件，建议只向可信 Agent 开放工具。接口不提供浏览磁盘、列出历史记录、读取剪贴板、改配对或任意指定接收地址的功能。拒绝目录、网络路径、重解析点和大于 8 GiB 的文件。关闭随贴后接口停止。电脑端只需在首次升级时重新打开一次，之后修改 MCP 插件只需重新加载客户端。

运行 `node agent/test.mjs out/LanClip.exe` 测试隔离的临时配对、回环文件传输和回执。测试使用独立命名管道、临时目录和 TCP 39453，不接触真实手机。
