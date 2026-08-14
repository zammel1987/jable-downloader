# Native dependencies

安装时只接受以下现代组件，且必须提供从可信发布页核对过的 SHA-256：

- `N_m3u8DL-RE.exe`：使用固定版本的 Windows x64 正式发布资产。
- `ffmpeg.exe`：使用仍在安全维护期内的 Windows x64 构建。

不要把仓库根目录的 `N_m3u8DL-CLI_v3.0.2.exe` 或旧 `ffmpeg.exe` 复制到这里。安装脚本会把传入文件复制为固定文件名，Native Host 每次启动都会重新校验哈希。

本目录中的 `.exe`/`.dll` 已由 `.gitignore` 排除；项目不自动下载或执行第三方二进制。
