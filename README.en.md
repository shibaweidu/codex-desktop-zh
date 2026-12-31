# Codex Desktop Chinese Localization Enhancer

English | [简体中文](README.md)

![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20macOS-5B8DEF)
![Architecture](https://img.shields.io/badge/architecture-x64%20%7C%20arm64-6D7280)
[![Release](https://img.shields.io/github/v/release/shibaweidu/codex-desktop-zh?color=C4B5FD)](https://github.com/shibaweidu/codex-desktop-zh/releases/latest)
![License](https://img.shields.io/badge/license-MIT-31B77A)

**Codex Desktop Chinese Localization Enhancer** is a Windows and macOS launcher for the Chinese UI and native menu translation. The Windows v0.9.0 installs and updates only registered system packages (Microsoft Store / MSIX); it no longer deploys portable copies. macOS supports Apple Silicon and Intel, with first-time installation to `~/Applications/Codex.app` after confirmation.

Localization does not unpack or replace `app.asar`, modify installation files, or read Codex accounts, tokens, and project files. Downloading and deploying a Windows MSIX is a separate operation and does change the registered system installation.

## Import a Codex provider from Sub2API

Use this branch's launcher and the matching Sub2API frontend for **导入 Codex**. The upstream releases linked below predate this integration. On Windows, keep the EXE in a permanent location and enable web links in **导入 Codex**. This registers `codexzh://` for the current user and can be disabled there. On macOS, open the installed app once and use **概览 → 导入 Codex**.

From the API Keys page, choose **Import to Codex** on an active OpenAI or composite key, pick HTTP or WebSocket, then confirm the copy. Only a random ID goes in the URL. The system clipboard receives the configuration including the full key. You can also paste the configuration via the launcher or enter the fields manually. Check the destination carefully before confirming. Restart Codex and open a new conversation.

The importer updates the default model and the managed `codexzh` provider in `$CODEX_HOME/config.toml` (default `~/.codex/config.toml`) and leaves `auth.json` untouched. The key is stored in plaintext. Protect the file and any `config.toml.codexzh-*.bak` backups. Clear clipboard history and synced copies. To undo a change, quit Codex and restore the original backup.

## Download

[Windows x64 EXE](https://github.com/shibaweidu/codex-desktop-zh/releases/latest/download/Codex-Zh-Launcher-Windows-x64.exe) · [macOS Apple Silicon ZIP](https://github.com/shibaweidu/codex-desktop-zh/releases/latest/download/Codex-Zh-Launcher-macOS-arm64.zip) · [macOS Intel ZIP](https://github.com/shibaweidu/codex-desktop-zh/releases/latest/download/Codex-Zh-Launcher-macOS-x64.zip) · [SHA256SUMS.txt](https://github.com/shibaweidu/codex-desktop-zh/releases/latest/download/SHA256SUMS.txt)

Current version: **[v0.9.1](https://github.com/shibaweidu/codex-desktop-zh/releases/tag/v0.9.1)**. Fixes community mirror redirects on Windows/macOS, aligns Windows launch and verification entry points, and clarifies unavailable menu interfaces. The download links above select the latest stable release.

![Windows dark workspace showing successful Chinese UI and menu verification](docs/images/codex-zh-launcher-overview.png)

Actual v0.8.3 pre-release acceptance screenshot with Codex 26.1120.6357.0. All 46 labels in the inspected menu snapshot passed; this does not promise coverage of every page, third-party plugin description, or future release.

## Client updates and appearance

Version 0.8.2 added direct mirror downloads, resume support, and package cache reuse to Windows client downloads.

The native WPF / SwiftUI workspace provides Overview, Codex updates, Localization, Appearance, and Diagnostics. Client updates and launcher updates are separate operations. See the [update guide](docs/UPDATES.md) (Chinese).

In the Windows v0.9.0, **下载 Codex** compares the registered system package with the community mirror's MSIX version, not Store rollout availability. Equal or newer installed versions skip download. Missing system installations require **下载并安装**, then **继续安装** and explicit authorization. Existing portable copies prompt for migration consent; their files and data are not deleted or migrated. Updates preserve the system installation channel. Closing target processes and handling the verified sandbox service require confirmation; cancelling preserves the cache. UAC must use the current Windows account, otherwise use the Microsoft Store fallback. Existing portable localization remains compatible, but portable deployment and updates are removed.

macOS compares app version and build number, verifies Apple signing, Team ID, and architecture, then replaces and restarts Codex after confirmation. The system Applications directory may require macOS authorization.

Six reversible runtime color presets apply to launcher-created, process-verified sessions. A full page refresh can remove the runtime style.

Published releases include both Mac architectures. The v0.8.3 localization changes passed Windows builds, isolated tests, local integration, and CI builds/tests on both Mac architectures. Real Codex localization on Mac still requires manual acceptance. See the [v0.8.3 acceptance record](docs/LOCALIZATION-v0.8.3.md) (Chinese).

## Features

- Detects the Microsoft Store version of Codex Desktop
- Installs and updates registered Windows system packages using verified official MSIX files from a community mirror (v0.9.0)
- Creates a desktop shortcut to launch the managed copy in Chinese (development build)
- Retains localization compatibility for existing portable installations, without installing or updating them
- Detects `Codex.app` and `ChatGPT.app` in `/Applications` and `~/Applications`
- Provides a native SwiftUI application for Apple Silicon and Intel Macs running macOS 13+
- Selects Codex's built-in Chinese resources through current settings services, retaining older settings-bridge and i18n configuration compatibility
- Offers Windows repair and verification without restarting when an existing local endpoint can be verified
- Translates native Electron application menus at runtime
- Reports menu labels that need compatibility updates
- Safely closes a running Codex instance before localization and restart
- Revalidates the PID, executable path, and start time before termination
- Provides native dark WPF and SwiftUI interfaces with local diagnostic logs
- Optionally checks GitHub Releases at startup; confirmation starts verified download, replacement, and restart
- Provides an About view with version, update, support, and repository actions
- The launcher requires no administrator privileges for normal use; updating Codex under system Applications may request macOS authorization
- Does not patch official app files; Codex.app is replaced only after the user confirms a client update

## Download and Usage

Download the matching asset and `SHA256SUMS.txt` from [GitHub Releases](https://github.com/shibaweidu/codex-desktop-zh/releases/latest):

| System | Asset |
|---|---|
| Windows 10/11 x64 | `Codex-Zh-Launcher-Windows-x64.exe` |
| Apple Silicon | `Codex-Zh-Launcher-macOS-arm64.zip` |
| Intel Mac | `Codex-Zh-Launcher-macOS-x64.zip` |

In the Windows v0.9.0, choose **下载 Codex** to start automatic installation. When it finishes, choose **概览 → 汉化并启动** or create a desktop shortcut with **创建桌面汉化快捷方式**. Windows features that depend on package identity or system services may be unavailable in the extracted copy.

On macOS, unzip the app, move it to Applications, then right-click it and select Open. If macOS still blocks it, use System Settings > Privacy & Security > Open Anyway. Do not disable Gatekeeper or enable applications from anywhere.

1. Run the launcher for your platform.
2. Wait for Codex Desktop detection to complete.
3. Select **汉化并启动** when Codex is not running.
4. Select **关闭并汉化重启** when Codex is already running.
5. Review the visible log for UI and native-menu verification results.

## Safety Model

Windows only handles `Codex.exe` and `ChatGPT.exe` processes from the detected Store package or selected portable directory. macOS only handles the main executable and Helper processes inside the selected Codex App Bundle. Processes with an unreadable path or a reused PID are never terminated.

The shutdown sequence requests a graceful exit, waits five seconds, revalidates every remaining process, performs forced termination when necessary, waits up to eight seconds, and restarts only when no candidate process remains.

## How It Works

The launcher allocates two random loopback ports for each Codex session:

- Chromium DevTools for applying the official `localeOverride` setting
- Renderer menu services on newer Windows clients, with Electron main-process inspector support for older Windows clients and macOS

Both endpoints bind to `127.0.0.1`. Localization and color presets do not change Codex installation files. Since v0.9.0, the Windows download page installs or updates the registered system package; it no longer deploys a separate portable copy.

## Compatibility

| Platform | Installation | Status |
|---|---|---|
| Windows 10/11 x64 | Microsoft Store | Supported |
| Windows 10/11 x64 | Portable | Supported |
| Windows ARM64 | Any | Untested |
| macOS 13+ Apple Silicon | App Bundle | Supported |
| macOS 13+ Intel | App Bundle | Supported |
| Linux | Any | Not supported yet |

Codex updates may change Electron arguments, settings contracts, or menu labels. Open a compatibility issue with the Codex version, diagnostics output, and a redacted launcher log when this happens.

## Updates

The launcher checks this repository's latest GitHub Release at startup. After confirmation, it downloads the platform asset and `SHA256SUMS.txt`, verifies them, backs up and replaces the current EXE or App Bundle, and restarts. Failed replacements restore the previous version and offer the manual download page.

The macOS updater verifies the archive hash, Bundle ID, version, architecture, and ad-hoc signature before replacement. It works without an Apple Developer ID, but it cannot provide an Apple-recognized publisher identity and future Gatekeeper policy may still block the restarted app.

## Build and Test

The Windows application uses WPF and the .NET Framework 4.8 compiler. The macOS application uses Swift 5.9, Swift Package Manager, and SwiftUI.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\test-shutdown.ps1
.\dist\Codex-Zh-Launcher-Windows-x64.exe --self-test
.\dist\Codex-Zh-Launcher-Windows-x64.exe --diagnostics
```

```bash
bash scripts/test-macos.sh
bash scripts/build-macos.sh arm64
bash scripts/build-macos.sh x86_64
```

The packaged macOS app exposes `--self-test`, `--diagnostics`, `--launch-zh`, and `--launch-en` through `Contents/MacOS/CodexZhLauncherMac`. There is intentionally no force-close CLI command.

## Source Layout

Commit `src/`, `tests/`, `macos/`, `shared/`, `scripts/`, the PowerShell build/test scripts, repository documentation, and `.github/` automation. Do not commit `dist/`, `obj/`, `macos/.build/`, `macos/.artifacts/`, local logs, Codex installation files, credentials, tokens, or user project content.

See [docs/PUBLISHING.md](docs/PUBLISHING.md) for repository and release instructions.

## Sponsorship

Left sidebar sponsor: [**KAO LA API**](https://www.appkaola.com) — “One-stop access to leading large language models.” Sponsorship does not imply endorsement by or an official partnership with OpenAI, Microsoft, or Codex.

## License and Trademark Notice

This project is independently implemented and released under the [MIT License](LICENSE). It does not contain CodexPlusPlus source code or distribute Codex Desktop.

Codex, OpenAI, and related trademarks belong to their respective owners. This is not an official OpenAI, Microsoft, or Codex project.
