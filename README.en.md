<div align="center">
  <img src="docs/images/hongxue-logo-large.png" width="180" alt="Hongxue Stronghold Companion logo"/>
  <h1>Hongxue Stronghold Companion (鸿雪·卫戍助手)</h1>
  <p><a href="README.md">简体中文</a> · <strong>English</strong></p>
  <p>
    <img src="https://img.shields.io/badge/Windows-x64-0078D4?style=flat-square" alt="Windows x64"/>
    <img src="https://img.shields.io/badge/.NET-8-512BD4?style=flat-square" alt=".NET 8"/>
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache%202.0-516376?style=flat-square" alt="Apache 2.0"/></a>
  </p>
  <p>
    <a href="https://github.com/bingyunhe/hongxue-stronghold-companion/releases/latest">Releases</a> ·
    <a href="https://mirrorchyan.com/zh/projects?rid=hongxue-stronghold-companion">MirrorChyan</a> ·
    <a href="https://github.com/bingyunhe/hongxue-stronghold-companion/issues">Issues</a> ·
    <a href="SECURITY.md">Security</a>
  </p>
</div>

## Overview & Scope

Hongxue is a WPF sidebar for *Arknights: Stronghold Protocol* (明日方舟·卫戍协议) on Windows 10 and 11 x64. It works alongside the PC client or a supported Android emulator.

**CN Server only.** The app has a Chinese interface and uses game data from the mainland China server.

## Key Features

| Module | What you can do |
| --- | --- |
| Codex | Look up operators, equipment, strategies and bosses. Compare skills before and after promotion. |
| Shop Tracking & Map Deploy | Highlight shopping targets, check remaining copies and draw odds, and plan positions on a map. |
| Lineups & Skland | Save lineups, import guides from Skland (森空岛) and edit plans for each stage. |
| Auto Planner | Get lineup recommendations and compare routes to your target lineup. |
| Match Sync | Track bans, reveal hidden bosses and preview enemy waves and paths. |
| Match History & Replay | Sync Skland results, review season statistics and replay locally recorded matches round by round. |

## Security, Privacy & Build Provenance

- **Read-only observation.** MaaFramework reads the screen, and ONNX Runtime runs visual inference locally on the CPU. The optional `CaptureHelper` passively listens for game events on your PC and may request administrator privileges. Neither method injects code into the game process, writes to its memory or alters game traffic. Separately, optional panel automation can simulate clicks to open in-game information panels.
- **Public builds.** The [release workflow](.github/workflows/release.yml) builds and packages each official release entirely from the tagged public source on a GitHub-hosted `windows-latest` runner. Each release includes `SHA256SUMS.txt` for the ZIP and `PACKAGE-MANIFEST.txt` for its contents.
- **Local settings.** Hongxue stores user settings in `%APPDATA%\HongxueCompanion\` by default and sends no telemetry. Online features such as Skland sync and update checks contact their respective services. Please [report vulnerabilities privately](SECURITY.md).

## Quick Start & Build from Source

1. Download the `-win-x64.zip` package from [GitHub Releases](https://github.com/bingyunhe/hongxue-stronghold-companion/releases/latest) or [MirrorChyan](https://mirrorchyan.com/zh/projects?rid=hongxue-stronghold-companion).
2. Extract the entire archive into a new folder. Keep the `app` directory intact and run `HongxueCompanion.exe` at the package root.
3. Open **设置 → 游戏** (Settings → Game) to choose the game connection and shop theme.

To build locally, install the .NET 8 SDK on Windows and run these commands in PowerShell from the repository root. The test filter excludes cases that need private screenshots. Set `ASPASSISTANT_SETTINGS_DIR` to keep development settings separate from your regular profile.

```powershell
$env:ASPASSISTANT_SETTINGS_DIR = Join-Path $env:TEMP 'hongxue-companion-dev-settings'
dotnet restore HongxueCompanion.sln
dotnet test src/HongxueCompanion.Tests/HongxueCompanion.Tests.csproj -c Release --filter "Category!=LocalScreenshot"
dotnet run --project src/HongxueCompanion.App

# Publish a self-contained Windows x64 build
dotnet publish src/HongxueCompanion.App/HongxueCompanion.App.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64
```

## Automated Game Data Channel

The [data update workflow](.github/workflows/data-hot-update.yml) replaces the [`data-channel`](https://github.com/bingyunhe/hongxue-stronghold-companion/tree/data-channel) rolling orphan branch with a new snapshot when game data changes. MirrorChyan (Mirror酱) also distributes game data separately from app releases. **Do not open pull requests against `data-channel`.** Please [contribute](CONTRIBUTING.md) to `main`.

## Code signing

Free code signing provided by SignPath.io, certificate by SignPath Foundation

Windows Authenticode signing covers the six first-party files listed in the [code signing policy](CODE_SIGNING_POLICY.md) for the portable package. The maintainer must manually approve each release signing request in SignPath.

## Upstream Attribution & License

This independently maintained fork builds on the code and design of [Moonfair/ASP_Assistant](https://github.com/Moonfair/ASP_Assistant) at [`93b2ba8`](https://github.com/Moonfair/ASP_Assistant/commit/93b2ba8514f6591a67e4cbf5a6169dee7d065bf6). We thank Moonfair and all upstream contributors.

Modifications are licensed under the [Apache License 2.0](LICENSE). When redistributing source or binaries, retain [LICENSE](LICENSE), the original [LICENSE.upstream](LICENSE.upstream), [NOTICE](NOTICE) and all applicable copyright and modification notices.

This project is for personal use and study. It is unaffiliated with Hypergryph (鹰角网络). Game names, data, artwork and other third-party assets remain the property of their respective owners.
