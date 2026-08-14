# ADR-0001：用 Native Messaging 建立本地执行安全边界

## 状态

已接受

## 日期

2026-08-02

## 背景

旧实现把媒体 URL、网页标题和本地目录拼成完整 CLI 字符串，Base64 后交给全局 `m3u8dl://` URL 协议。任何能打开该协议的进程都能向旧下载器传入参数；网页输入也跨越了浏览器与本地文件系统边界。旧扩展还是 Manifest V2，且把全部 storage 配置注入页面主世界。

参考仓库 `lindaoling/jable-download` 已完成 MV3 清单迁移，但仍保留相同 URL 协议和页面配置传递，因此不能直接作为安全迁移方案。

## 决策

采用四层边界：

1. 静态 MAIN world 桥接只在收到版本化请求时读取 `window.hlsUrl`。
2. ISOLATED 内容脚本负责用户界面、一次性请求 ID 和第一轮输入校验，不读取 storage。
3. MV3 service worker 校验 sender，读取受信任 storage，并通过长连接 `connectNative()` 发送固定结构 JSON。
4. Native Host 再次校验 origin、JSON、URL、目录、文件名和二进制哈希，只以固定参数启动固定路径的 `N_m3u8DL-RE.exe`；下载器只能通过 Host 启动的受限 CONNECT 代理访问网络。

下载过程中 Host 用独立字符流线程排空 stdout/stderr；Chrome stdout 仅承载 Native Messaging 帧。Host 不执行 shell，不接受 `command`、`args`、`executable`、Header、Cookie 或临时目录字段。

### 进度事件扩展（2026-08-03）

进度采用同一协议版本内的显式能力选择：新扩展发送 `kind: "download-progress"`，新 Host 才会在 `accepted` 后发送 `progress`；旧扩展仍发送 `kind: "download"`，行为保持不变。新扩展遇到旧 Host 的 `INVALID_REQUEST` 时，会在任务尚未被接受的前提下用新连接重试一次旧操作，因此不会重复启动下载。

`progress` 响应只包含固定阶段枚举和 `0`–`99` 的整数百分比。Host 不转发下载器原始行、媒体 URL、本地路径、文件名或速度文本。下载器的交互式进度没有可靠换行，因此 Host 直接增量读取 stdout 字符流，并对固定版本的 `Vid` / `Aud` / `Sub` 进度令牌进行严格比例校验；stdout 的任意读取块不被当作完整快照，只有识别到完整刷新帧后才结算。每条轨道以类型和稳定描述独立识别，同类型的多音轨、字幕轨不会相互覆盖；stderr 仅排空。多轨百分比按已识别轨道等权汇总、保持单调并封顶 99，只有进程成功退出后的 `completed` 才表示真正完成。任何解析失败都只会降级为无百分比状态，不会改变下载结果。

受限代理只监听 `127.0.0.1` 的随机端口，只接受严格 DNS 主机名的 `CONNECT host:443`。它在每次隧道建立时解析全部地址、拒绝任何私网或特殊地址，并直接连接已验证的 IP，因而覆盖初始 URL、重定向和播放列表引用的子资源，同时避免 DNS 校验与实际连接之间的重绑定窗口。明文 HTTP 和非 CONNECT 请求会被拒绝。

Native Host 目前以 .NET Framework 4.8 / C# 5 构建，因为目标 Windows 环境已有可审查的系统编译器，而工作区没有 .NET SDK。由于旧 API 没有 `ProcessStartInfo.ArgumentList`，项目实现了 Windows CRT 参数引用算法并纳入自检。将来建立签名发布流水线后，可迁移到 .NET 10 LTS 自包含单文件并改用 `ArgumentList`。

## 备选方案

### 直接采用参考仓库 MV3 代码

拒绝。它解决浏览器兼容性，但仍广播目录、拼接 CLI 并调用全局 URL 协议，没有缩小本地执行能力。

### 使用 `chrome.scripting.executeScript()` 动态读取变量

可行，但需要额外的 `scripting` 和 host 权限。静态 MAIN 桥接无需 web-accessible resources 或额外权限，而且只暴露页面已有数据；所有返回值仍按不可信输入处理。

### 继续 URL 协议但强化 Base64/转义

拒绝。编码不等于授权或隔离，全局协议仍允许其他网页和本地进程调用，也无法表达严格的结构化能力边界。

### 纯浏览器下载

拒绝。多流选择、分片下载和 FFmpeg 混流需要本地工具；浏览器 Downloads API 不能完整替代。

### 立即使用 .NET 10 SDK

暂缓。它能提供 `ArgumentList` 和更现代的运行时，但当前环境没有 SDK，引入系统级工具链超出本次低风险改造。迁移前需要可重复构建、签名、SBOM 和更新策略。

## 后果

- 扩展最低要求 Chrome 111，并增加 `nativeMessaging` 权限。
- 用户必须用精确扩展 ID 安装 per-user Native Host；扩展 ID 变化后需重新安装。
- 安装和卸载脚本只管理默认值精确指向预期 manifest 的注册项，并保留可恢复的注册信息。
- 自动质量门槛使用 Windows / Node.js 24；`npm run check:powershell` 负责全部 PowerShell 脚本的 AST 语法检查，行为测试覆盖关键拒绝条件。
- 项目不再做到“拖入扩展即可下载”，但本地执行能力明显收窄且可审计。
- 现代下载器与 FFmpeg 由用户独立取得并核对哈希，仓库不自动下载第三方二进制。
- Host 用跨进程文件锁把同一用户限制为一个任务，并固定下载线程、HTTP 请求超时和 6 小时任务上限；任务结束时关闭代理并释放锁。
- 进度协议是可选增强；Host 与扩展可按任意顺序更新，旧组合仍能完成下载。
- 在真实 CDN 域名稳定后，仍应补媒体域名白名单和一条授权测试流的端到端测试。
