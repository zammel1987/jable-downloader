# Jable Download

面向 Windows 与 Chrome 的 HLS 下载辅助项目。当前版本已迁移到 Manifest V3，并用 Chrome Native Messaging 取代全局 `m3u8dl://` URL 协议。

> 仅下载你有权访问、保存和使用的内容，并遵守网站条款及所在地法律。项目不会绕过 DRM，也不会提供 Cookie、密钥或任意请求头注入能力。

## 当前状态

- 扩展端已完成 MV3 迁移，最低 Chrome 111。
- Native Host 可在 Windows x64 上从源码构建并通过自检。
- 点击下载后会显示准备、下载百分比、合并以及最终结果；旧版 Host 会自动降级为无进度下载。
- 最多可从 10 个不同标签页同时下载；每个视频仍使用 4 个分片线程。
- 一键安装器会从发布方下载固定版本的 `N_m3u8DL-RE` / FFmpeg，并在解压前校验固定 SHA-256；仓库本身仍不包含第三方二进制。
- 旧 `init.bat` / `unreg.bat` 已禁用，旧 URL 协议不再被扩展调用。

参考项目 [lindaoling/jable-download](https://github.com/lindaoling/jable-download) 的 MV3 清单与加载时序已纳入评估；它原有的 URL 协议、配置广播和 HTML 注入链路没有被复用。

## 安全架构

```text
Jable 页面 MAIN 世界（只读取 hlsUrl）
  → ISOLATED 内容脚本（用户手势、URL 校验、按钮状态）
  → MV3 service worker（校验 sender、读取受信任 storage）
  → Native Messaging（版本化、固定字段 JSON）
  → Native Host（再次校验 URL / DNS / 目录 / 哈希）
  → 固定路径 N_m3u8DL-RE（固定参数，不经过 shell）
```

网页永远看不到下载目录。页面提供的 URL 和标题始终被视为不可信数据；本地程序路径、CLI 选项和临时目录均不能由网页指定。详细取舍见 [ADR-0001](docs/decisions/0001-native-messaging-security-boundary.md)，威胁模型见 [SECURITY.md](SECURITY.md)。

## 一键安装（推荐）

要求 Windows 10/11 x64、PowerShell 5.1+ 和 Chrome 111+，不需要管理员权限、`winget`、Git、Node.js 或额外 .NET SDK。在 PowerShell 中运行：

```powershell
curl.exe -fsSL "https://raw.githubusercontent.com/zammel1987/jable-downloader/main/install.ps1" -o "$env:TEMP\jable-install.ps1"; if ($LASTEXITCODE -ne 0) { throw 'Installer download failed.' }; powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:TEMP\jable-install.ps1"
```

安装器约下载 150 MB，完成后会打印扩展目录。随后：

1. 打开 `chrome://extensions/` 并启用“开发者模式”。
2. 点击“加载已解压的扩展程序”。
3. 选择 `%LOCALAPPDATA%\Programs\JableDownload\extension`。
4. 确认扩展 ID 为 `pgbkhcpamgfoenkeofgnalckfedildgk`。
5. 打开 Jable 视频页、开始播放并点击“下载”。

首次使用默认保存到 `%USERPROFILE%\Downloads\Jable`，目录由 Host 安全创建。需要自定义时再打开扩展选项，选择一个已经存在的本机磁盘子目录。

命令会先把脚本保存到临时文件再执行，不使用 `iex`。希望先审查脚本时，可以只执行命令中 `curl.exe ... -o ...` 的部分，检查 `%TEMP%\jable-install.ps1` 后再运行第二部分。重新执行同一条命令可更新托管安装，旧版本会先归档以便恢复。

## 开发与验证

要求：Windows x64、Node.js 24+、Chrome 111+。Native Host 使用 Windows 自带的 .NET Framework 4.8 编译器，不需要安装额外 SDK。

```powershell
npm run check:js
npm run check:powershell
npm run test:powershell
npm test
npm run test:host
```

`npm run test:host` 会在 `native-host/bin/` 生成本地构建产物并运行无网络自检。完整检查可执行：

```powershell
npm run check
```

GitHub Actions 在 `windows-latest` / Node.js 24 上运行同一质量门槛。项目没有 npm 依赖，因此 CI 直接执行 `npm run check`，不运行 `npm install`。

PowerShell 行为测试会创建并立即删除一个随机的当前用户测试注册键，用于验证真实写入与回滚；它不会读取或修改已有的 Native Host 注册项。

## 手动安装扩展

1. 打开 `chrome://extensions/`，启用“开发者模式”。
2. 选择“加载已解压的扩展程序”，指向 `jable-chrome-extensions`。
3. 核对扩展 ID 为固定值 `pgbkhcpamgfoenkeofgnalckfedildgk`。

扩展可以先加载，但在 Host 安装完成前不会启动任何本地程序。

## 手动准备第三方组件

从可信发布页取得固定版本的 Windows x64 文件：

- [N_m3u8DL-RE Releases](https://github.com/nilaoda/N_m3u8DL-RE/releases)：截至 2026-08-02，最新正式发布为 `v0.6.0-beta`。
- 一个仍在维护并明确说明许可配置的 `ffmpeg.exe` 构建。

解压后，文件名必须恰好为 `N_m3u8DL-RE.exe` 和 `ffmpeg.exe`。分别计算 SHA-256，并与发布者提供的值核对：

```powershell
Get-FileHash -Algorithm SHA256 -LiteralPath 'C:\path\N_m3u8DL-RE.exe'
Get-FileHash -Algorithm SHA256 -LiteralPath 'C:\path\ffmpeg.exe'
```

不要使用仓库历史版本中的 `N_m3u8DL-CLI_v3.0.2.exe` 或 2019 年 FFmpeg。

## 手动安装 Native Host

先构建并用 `-WhatIf` 预览。以下命令不会被项目自动执行：

```powershell
npm run test:host

.\native-host\scripts\install.ps1 `
  -ExtensionId 'pgbkhcpamgfoenkeofgnalckfedildgk' `
  -DownloaderPath 'C:\path\N_m3u8DL-RE.exe' `
  -DownloaderSha256 '<verified-64-char-sha256>' `
  -FfmpegPath 'C:\path\ffmpeg.exe' `
  -FfmpegSha256 '<verified-64-char-sha256>' `
  -WhatIf
```

核对预览后，只有在你明确要安装时才移除 `-WhatIf` 再运行。脚本仅安装到 `%LOCALAPPDATA%\Programs\JableDownload`，并写入当前用户的精确注册项：

```text
HKCU\Software\Google\Chrome\NativeMessagingHosts\io.github.lindaoling.jable_download
```

它不需要管理员权限。安装器只会创建新注册项或更新已精确指向本项目 manifest 的注册项，并把可加载扩展复制到安装目录。更新时必须显式传入 `-Force`，旧安装会被移动到带时间戳的备份目录；若文件切换或注册失败，脚本会恢复旧注册表默认值及其类型，并尝试还原旧安装。

## 使用

1. 打开 `https://jable.tv/videos/.../` 页面并开始播放。
2. 点击标题旁的“下载”。

没有自定义设置时默认保存到 `%USERPROFILE%\Downloads\Jable`。如需修改，在扩展卡片中打开“扩展程序选项”，填写已存在的本机磁盘子目录，例如 `D:\Downloads\Jable`。

找不到媒体 URL 时，按钮会提示先播放后重试。扩展最多同时处理 10 个活动任务，同一标签页只能有一个；第 11 个任务会提示稍后重试。每个任务仍使用 4 个下载线程，因此满载时最多约有 40 个分片连接，请根据网络和磁盘性能控制实际打开的标签页数量。
下载百分比来自固定版本下载器的受约束进度输出；多轨任务按已识别的媒体轨道汇总，并在本地混流完成前最多显示 99%。

## 卸载与旧协议清理

预览卸载：

```powershell
& "$env:LOCALAPPDATA\Programs\JableDownload\scripts\uninstall.ps1" -WhatIf
```

确认后移除 `-WhatIf`。从源码手动运行时也可以使用 `.\native-host\scripts\uninstall.ps1`。脚本先确认 HKCU 默认值精确指向本项目 manifest，再删除注册项。默认卸载会把注册值、注册类型和预期 manifest 路径写入 `native-messaging-registration-*.backup.json`，并随安装文件一起移动到可恢复的时间戳归档目录；使用 `-KeepFiles` 时，备份记录保留在安装目录中。

如果旧版本曾注册 `m3u8dl://`，先按作用域预览：

```powershell
.\native-host\scripts\remove-legacy-protocol.ps1 -Scope CurrentUser -WhatIf
.\native-host\scripts\remove-legacy-protocol.ps1 -Scope LocalMachine -WhatIf
```

脚本会严格解析注册命令中的可执行文件，只接受精确文件名 `N_m3u8DL-CLI_v3.0.2.exe`，且路径必须是本项目旧路径，或现存文件的 SHA-256 与已知旧版一致。删除前会先用 `reg.exe export` 将完整注册项备份到 `%LOCALAPPDATA%\JableDownload\registry-backups`；导出失败则不会删除。`LocalMachine` 范围通常需要管理员权限。

## 项目结构

- `jable-chrome-extensions/`：MV3 扩展、选项页与共享校验逻辑。
- `install.ps1`：固定版本、固定哈希的一键在线安装入口。
- `native-host/src/`：Native Messaging Host 源码。
- `native-host/scripts/`：构建及可预览的安装、卸载、旧协议清理脚本。
- `tests/`：Node 内置测试运行器覆盖的扩展与安全回归测试。
- `docs/decisions/` 与 `docs/specs/`：架构决策和功能规格记录。
- `.github/workflows/quality.yml`：Windows / Node.js 24 自动质量门槛。

第三方许可和分发注意事项见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
