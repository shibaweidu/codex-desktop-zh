# macOS Codex 中文汉化安装教程

适用：macOS 13+。分别提供 Apple Silicon 与 Intel 应用包。

## 选择下载包

在“苹果菜单 > 关于本机”查看芯片类型：

| 本机芯片 | Release 文件 |
|---|---|
| Apple M 系列 | `Codex-Zh-Launcher-macOS-arm64.zip` |
| Intel | `Codex-Zh-Launcher-macOS-x64.zip` |

从 [最新 Release](https://github.com/shibaweidu/codex-desktop-zh/releases/latest) 下载对应 ZIP 和 `SHA256SUMS.txt`。ZIP 内是可执行的 `.app` 应用；ZIP 是压缩包装，DMG 是磁盘映像，两者均不是处理器架构。

## 首次打开

解压后，将“Codex 汉化增强工具.app”拖入“应用程序”。先尝试右键应用选择“打开”；若系统仍阻止，在“系统设置 > 隐私与安全性”中为该应用选择“仍要打开”，并核实下载来源。

发布包采用免费的 ad-hoc 签名，未提供 Apple Developer ID 签名与公证，因此不能保证没有 Gatekeeper 提示。本工具不提供关闭 Gatekeeper、允许任何来源或清除 quarantine 的功能。

## 使用

1. 工具自动扫描 `/Applications` 与 `~/Applications` 下的 `Codex.app` / `ChatGPT.app`。
2. 未发现应用时，可手动选择已有 `.app`；v0.9.0也支持进入“下载 Codex”从零安装。
3. 未运行时点击“汉化并启动”。
4. 已运行时保存工作，再确认“关闭并汉化重启”。
5. 分别检查中文界面与原生菜单结果，失败时查看详细日志。

“下载 Codex”使用社区镜像元数据，按版本和架构校验更新；替换系统 Applications 中的客户端可能需要 macOS 授权。汉化运行时补丁本身不修改 Codex.app。

## 首次下载并安装（v0.9.0）

1. 未检测到 Codex 时，进入“下载 Codex”，点击“下载并安装”。首次打开页面不会自动下载。
2. 工具自动按 Apple Silicon / Intel 选择社区镜像中的官方 DMG，校验大小与 SHA-256；验证通过的缓存可复用。
3. 点击“安装 Codex”，确认安装位置为当前用户的 `~/Applications/Codex.app`，不是系统 `/Applications`。该位置无需管理员授权。
4. 安装前再次校验私有副本，通过只读挂载读取应用，验证 Apple 签名、Team ID、Bundle ID、版本与架构。拒绝越界符号链接。
5. 复制、验证完成后才将应用放到最终目录；若已有应用或下载期间出现其他安装，停止并提示重新检测，不覆盖、不删除已有应用。
6. 成功后回到概览，点击“汉化并启动”。保留正常 Gatekeeper 检查；首次打开可能仍需通过 macOS 的安全提示。

取消确认不会安装或关闭应用。安装失败保留下载缓存，清理自己创建的暂存文件；若磁盘映像无法卸载，日志会记录挂载路径并保留暂存目录，不递归删除仍挂载的映像。已安装的 Codex 仍使用原来的“检查并下载更新 / 安装并重启”流程，相同或更新版本无需下载。

### 测试与验收状态

新增 `MacFirstInstallTests`、`MacInstallRequestTests` 和下载类型选择测试，使用临时目录与模拟 OS 边界，不操作真实 Codex。覆盖首次安装、重复安装与并发冲突、取消、哈希/签名/架构错误、复制失败、符号链接越界、卸载失败和缓存重试。

在 Mac 的仓库根目录运行 `bash scripts/test-macos.sh`；现有 Build 工作流对 Apple Silicon 和 Intel 都运行该脚本。发布工作流要求这些用例在两个 Mac 架构上成功后才会发布。CI 使用临时应用和模拟签名等系统边界，真实 DMG 下载、首次打开安全提示和完整汉化仍需在干净测试账户人工验收，不能用 Windows 静态检查代替。

日志位于 `~/Library/Logs/CodexZhLauncher/launcher.log`。v0.8.3 的两种 Mac 架构均已通过 CI 构建与测试；Windows 的本机汉化验收及 Mac CI 不代表 macOS 已通过真实 Codex 实机验收。

返回 [项目介绍](../README.md) · [更新说明](UPDATES.md) · [问题排查](TROUBLESHOOTING.md)
