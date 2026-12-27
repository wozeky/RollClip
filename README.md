<div align="center">

# RollClip

**Native Windows 11 instant replay and game clipper built in .NET 10 and WPF.**

[![Windows CI](https://github.com/wozeky/RollClip/actions/workflows/windows.yml/badge.svg?branch=main)](https://github.com/wozeky/RollClip/actions/workflows/windows.yml)
[![Linux CI](https://github.com/wozeky/RollClip/actions/workflows/linux-ci.yml/badge.svg?branch=main)](https://github.com/wozeky/RollClip/actions/workflows/linux-ci.yml)
[![Latest Release](https://img.shields.io/github/v/release/wozeky/RollClip?include_prereleases&color=161b24)](https://github.com/wozeky/RollClip/releases/latest)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-ef4444.svg)](LICENSE)
![Platform](https://img.shields.io/badge/Windows%2011-x64-0d1016)
![Stack](https://img.shields.io/badge/.NET%2010-WPF%20%C2%B7%20FFmpeg-1e2633)

[Interactive Website](https://wozeky.github.io/RollClip/) · [Download v1.4.0](https://github.com/wozeky/RollClip/releases/tag/v1.4.0) · [Changelog](CHANGELOG.md) · [Capture Architecture](docs/recording.md) · [Performance](docs/performance.md) · [Security](SECURITY.md)

</div>

---

Press **`F8`** to save the last **15 to 180 seconds** of `1080p60` hardware-encoded gameplay with isolated per-game audio, trim frame-by-frame in the built-in editor, and export MP4, PNG, or looping GIF files locally. No accounts, no Electron runtime, and no paywalls.

![RollClip Windows 11 Home Screen](docs/screenshots/home.png)

| Clip Library | Clip Editor |
| :---: | :---: |
| ![RollClip Clip Library](docs/screenshots/library.png) | ![RollClip Clip Editor](docs/screenshots/editor.png) |
| **Settings** | **Audio, Backup & Storage** |
| ![RollClip Settings](docs/screenshots/settings.png) | ![RollClip Audio and Storage Settings](docs/screenshots/archive.png) |

---

## Capabilities

| Area | Details |
| --- | --- |
| **GPU Instant Replay** | Captures via Windows Graphics Capture (`WGC`), `GDI`, or confirmed full-display `DXGI` (`ddagrab`) using a bundled, SHA-256 verified FFmpeg binary. Auto-selects **NVIDIA NVENC**, **AMD AMF**, or **Intel QSV** for `1080p60` (`High`, 12 Mbps), `1080p30` (`Balanced`, 8 Mbps), or `720p30` (`Light`, 4 Mbps) with zero re-encoding on save. |
| **Isolated Game Audio** | Uses Windows 11 WASAPI *process loopback* to capture only the selected game's process tree, keeping Discord voice chat and music out of clips. Records your microphone onto an independent second AAC track so you can mute or mix it on export. |
| **Hotkeys & Auto-Profiles** | Rolling `15 / 30 / 60 / 120 / 180 s` buffer plus up to 8 extra hotkeys (`F6–F12` or `Ctrl`/`Shift` + key) with independent durations. Save per-executable profiles to arm capture automatically when a game launches, or watch external folders such as ShadowPlay. |
| **Built-In Editor & Export** | Scrub at `0.25×` to `2×`, step single frames (`-1f` / `+1f`), drop timeline bookmarks (`B`), set trim bounds (`I` / `O`), toggle mic audio, and export original quality MP4, target-size MP4 (`10–500 MB`), source-resolution **PNG**, or 12 fps looping **GIF** (`640×640`). |
| **Local-First Sharing** | Copies exported MP4, PNG, or GIF files directly to the clipboard (`Ctrl+V`), posts to DPAPI-encrypted Discord channel webhooks, or creates account-free share links (**Litterbox**, **Gofile**, **Catbox**). |
| **Native Windows 11 UI** | Clear Liquid Glass presets (`Crystal`, `Clear`, `Frosted`, `Lite`), velocity-preserving spring interactions, bundled **Outfit**, **DM Sans**, and **IBM Plex Mono** typography, Drive-synced backup with verified quota cleanup, and live **English / Türkçe** switching. |

---

## Installation

**Requirements:** Windows 11 x64 (build 22000 or newer). Both packages are self-contained and bundle the .NET 10 runtime and pinned FFmpeg binary.

- **[Windows Installer (`RollClip-Setup-win-x64.exe`)](https://github.com/wozeky/RollClip/releases/download/v1.4.0/RollClip-Setup-win-x64.exe)** — Per-user setup, Start Menu shortcut, English and Turkish installer.
- **[Portable Archive (`RollClip-win-x64.zip`)](https://github.com/wozeky/RollClip/releases/download/v1.4.0/RollClip-win-x64.zip)** — Extract to a folder and run `RollClip.exe`.

Verify download integrity against the `.sha256` file on the [v1.4.0 release page](https://github.com/wozeky/RollClip/releases/tag/v1.4.0):

```powershell
Get-FileHash .\RollClip-Setup-win-x64.exe -Algorithm SHA256
```

### Quick Start

1. Launch your game, refresh the window list from the top bar, and select the game window.
2. Choose your replay buffer length (`15–180 s`) and toggle **Record** on.
3. Press **`F8`** after a play to save a `1080p60` MP4 directly to `Videos\RollClip`.
4. Open **Library** or **Clip Editor** to trim (`I` / `O`), step frames (`←` / `→`), drop bookmarks (`B`), export **PNG** or **GIF**, and copy straight to clipboard (`Ctrl+V`).

> **Language:** RollClip starts in **English** and switches live between **English** and **Türkçe** under **Settings → Appearance & Startup → Language · Dil**.
>
> **Upgrading from ClipBridge:** Close ClipBridge from the system tray and launch RollClip to carry over existing settings, library paths, and clips automatically.

---

## Build From Source

Requires the **.NET 10 SDK**. The core library and unit tests build and run on both Windows and Linux; the desktop app targets Windows 11 x64.

```powershell
dotnet restore RollClip.slnx
dotnet build RollClip.slnx -c Release --no-restore
dotnet test tests/RollClip.Tests/RollClip.Tests.csproj -c Release --no-build
```

For live capture on Windows, install the pinned FFmpeg binary into the output `ffmpeg/` folder via `tools/Install-CaptureEngine.ps1`. Synthetic recording and archive benchmarks live in `tools/RollClip.Bench`.

### Repository Structure

| Path | Description |
| --- | --- |
| [`src/RollClip.App`](src/RollClip.App) | Native .NET 10 WPF app, WGC/GDI/DXGI capture, WASAPI process loopback, Clear Liquid Glass UI, and editor |
| [`src/RollClip.Core`](src/RollClip.Core) | Rolling replay buffer, MP4/PNG/GIF export, clip store, backup verification, spring physics, and upload queue |
| [`tests/RollClip.Tests`](tests/RollClip.Tests) | 147 unit tests covering replay timing, MP4 parsing, image/GIF export, diagnostics, and upload providers |
| [`tools/`](tools) | FFmpeg installer script, synthetic benchmark suite (`RollClip.Bench`), and backdrop generator |
| [`packaging/`](packaging) | Inno Setup per-user Windows installer script (`RollClip.iss`) |
| [`docs/`](docs) | Architecture notes, benchmarks, screenshots, release notes, and [GitHub Pages](https://wozeky.github.io/RollClip/) site |
| [`promo-video/`](promo-video) | Remotion TypeScript and Glass C++ pipelines for 60 fps vertical and landscape launch videos |

---

## Contributing & License

Pull requests, bug reports, and hardware encoder validation notes are welcome. Make sure `dotnet test` passes with zero failures and see [CONTRIBUTING.md](CONTRIBUTING.md) and [docs/release-validation.md](docs/release-validation.md) for guidelines.

RollClip is licensed under the **GNU General Public License v3.0 (GPL-3.0)**. See [LICENSE](LICENSE) for the full text. Third-party notices live in [`docs/licenses/`](docs/licenses/), and the bundled FFmpeg binary is distributed separately under LGPL terms.
