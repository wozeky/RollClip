# RollClip

[![Windows CI](https://github.com/wozeky/RollClip/actions/workflows/windows.yml/badge.svg?branch=main)](https://github.com/wozeky/RollClip/actions/workflows/windows.yml)
[![Linux CI](https://github.com/wozeky/RollClip/actions/workflows/linux-ci.yml/badge.svg?branch=main)](https://github.com/wozeky/RollClip/actions/workflows/linux-ci.yml)
[![GitHub Release](https://img.shields.io/github/v/release/wozeky/RollClip?include_prereleases&color=111318)](https://github.com/wozeky/RollClip/releases)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-F04444.svg)](LICENSE)
![Platform](https://img.shields.io/badge/Platform-Windows%2011%20x64-050507)
![Stack](https://img.shields.io/badge/.NET%2010-WPF%20%C2%B7%20FFmpeg-1c1f26)

**Capture the moment. Isolate game audio. Own every clip locally.**

**RollClip** is a fast, lightweight, open-source (**GNU GPLv3**) instant replay and game clipping app built natively for **Windows 11 x64** in **.NET 10 / WPF**. No accounts, no Electron RAM bloat, no OBS setup, and no paywalls — capture `1080p60` hardware-encoded gameplay with isolated per-game audio, hit **`F8`** to save the last 15–180 seconds locally, trim frame-by-frame, and share anywhere.

**[Live Website](https://wozeky.github.io/RollClip/)** · **[Download v1.1.0](https://github.com/wozeky/RollClip/releases/tag/v1.1.0)** · **[Changelog](CHANGELOG.md)** · **[Capture Architecture](docs/recording.md)** · **[Performance](docs/performance.md)** · **[Security](SECURITY.md)**

---

![RollClip Windows 11 Home Screen](docs/screenshots/home.png)

| Clip Library | Clip Editor |
| :---: | :---: |
| ![RollClip Clip Library](docs/screenshots/library.png) | ![RollClip Clip Editor](docs/screenshots/editor.png) |
| **Settings** | **Audio, Backup & Storage** |
| ![RollClip Settings](docs/screenshots/settings.png) | ![RollClip Audio and Storage Settings](docs/screenshots/archive.png) |

---

## Core Capabilities

- **GPU-Accelerated Instant Replay (`1080p60`, Zero OBS Setup)**
  Captures directly via Windows Graphics Capture (`WGC`), `GDI`, or full-display `DXGI` (`ddagrab`) using a bundled, SHA-256 verified FFmpeg engine. Automatically prioritizes **NVIDIA NVENC**, **AMD AMF**, and **Intel Quick Sync (QSV)** hardware encoders for low-overhead `1080p60` (`High`), `1080p30` (`Balanced`), or `720p30` (`Light`) capture without tanking frame rates.
- **Per-Game Audio Isolation & Separate Microphone Track**
  Uses native Windows 11 WASAPI *process loopback* to record **only the selected game's process tree** — keeping Discord voice chat, music, and browser audio out of your clips. Optionally records your microphone onto a second independent AAC track so you can mute or mix it on export.
- **Multi-Hotkey Rolling Buffer (`F8` + 8 Custom Hotkeys)**
  Maintains a rolling `15 / 30 / 60 / 120 / 180 s` replay buffer that writes to disk only when you save a moment. Bind up to 8 extra hotkeys (`F6–F12` or `Ctrl`/`Shift` + key) with independent clip durations.
- **Per-Game Auto-Capture Profiles & Folder Watch**
  Save per-executable capture profiles that automatically arm recording when your game launches. Watch external capture folders (such as ShadowPlay) to bring existing recordings into the same searchable library.
- **Built-In Clip Library, Frame-Accurate Editor & Flexible Sharing**
  Filter by game, date, favorites, or upload status with instant hover preview. Drop timeline bookmarks, trim frame-by-frame, toggle mic audio, and export at original quality or target size presets (`10–500 MB`) — copy straight to clipboard (`Ctrl+V`), post to DPAPI-encrypted channel webhooks, or generate account-free share links (**Litterbox**, **Gofile**, **Catbox**).
- **100% Local-First, Native Windows 11 & Open Source (GNU GPLv3)**
  Zero Electron runtime, zero telemetry, zero login walls, and automatic Drive-synced backup with verified quota cleanup. Ships in **English** by default with live **English / Türkçe** switching inside Settings.

---

## Installation & Quick Start

**Requirements:** Windows 11 x64 (build 22000+). Both the installer and portable package are self-contained and bundle the .NET 10 runtime and pinned FFmpeg binary.

### 1. Download

- **[Windows Installer (`RollClip-Setup-win-x64.exe`)](https://github.com/wozeky/RollClip/releases/download/v1.1.0/RollClip-Setup-win-x64.exe)** — Per-user setup, Start Menu shortcut, English/Turkish installer.
- **[Portable ZIP (`RollClip-win-x64.zip`)](https://github.com/wozeky/RollClip/releases/download/v1.1.0/RollClip-win-x64.zip)** — Extract the archive and launch `RollClip.exe`.

Verify download integrity against the `.sha256` checksum on the release page:

```powershell
Get-FileHash .\RollClip-Setup-win-x64.exe -Algorithm SHA256
```

### 2. Record Your First Clip

1. Launch your game, refresh the window list from the top bar, and select the game window.
2. Pick your replay buffer duration (`15–180 s`) and toggle **Record** on.
3. Press **`F8`** right after a clutch play — the `1080p60` MP4 is saved immediately to `Videos\RollClip`.
4. Open **Library** or the **Clip Editor** to trim, bookmark, mute/mix mic audio, and copy or share directly.

### Export a frame or a looping GIF

Open a clip in the editor. Choose a preview speed from **0.25× to 2×** to find the moment you want. Preview speed has no effect on exported files.

- Pause and press **PNG** to save a frame at the source resolution. Use the left and right arrows to step through the video. For variable frame rates the editor uses an estimated frame interval.
- Set the selection with **I** and **O**, then press **GIF**. Select 0.25–15 seconds. The silent animation loops at 12 fps and fits within 640 × 640 pixels.
- Both actions save a new file under **Share** (**Paylaşım** in Turkish) in the clips folder and copy the file to the clipboard. Use **Open last export** to inspect the result.

> **Language:** RollClip launches in **English** by default. Switch between **English** and **Türkçe** anytime under **Settings → Appearance & Startup → Language · Dil**.
>
> **Migrating from ClipBridge:** Exit ClipBridge from the system tray and launch RollClip; existing settings, library paths, and clips are preserved automatically.

---

## Build From Source

Requires the **.NET 10 SDK**. The core library and unit tests build and run on both Windows and Linux; the desktop app targets Windows 11.

```powershell
dotnet restore RollClip.slnx
dotnet build RollClip.slnx -c Release --no-restore
dotnet test RollClip.slnx -c Release --no-build
```

For live capture on Windows, bundle the pinned FFmpeg binary into the output `ffmpeg/` directory using `tools/Install-CaptureEngine.ps1`. Synthetic recording and archive benchmarks live in `tools/RollClip.Bench`.

### Repository Layout

| Path | Purpose |
| --- | --- |
| [`src/RollClip.App`](src/RollClip.App) | Native .NET 10 WPF app, WGC/GDI/DXGI capture, WASAPI audio, and `LiquidGlassEffect` shader |
| [`src/RollClip.Core`](src/RollClip.Core) | Rolling replay buffer, FFmpeg MP4 export, clip library, backup verification, and upload queue |
| [`tests/RollClip.Tests`](tests/RollClip.Tests) | Unit tests for replay timing, MP4 parsing, profiles, diagnostics, and upload providers |
| [`tools/`](tools) | FFmpeg installer script, synthetic benchmark suite (`RollClip.Bench`), and chrome backdrop generator |
| [`packaging/`](packaging) | Inno Setup per-user installer definition (`RollClip.iss`) |
| [`docs/`](docs) | Architecture notes, benchmarks, screenshots, and [GitHub Pages](https://wozeky.github.io/RollClip/) site source |
| [`promo-video/`](promo-video) | Remotion TypeScript project rendering 60 FPS 9:16 vertical & 16:9 landscape launch videos |

---

## Contributing

Bug reports, UI refinements, hardware encoder tests, and feature pull requests are always welcome!

1. Fork the repository and create a branch (`git checkout -b feat/your-feature`).
2. Make your changes and verify `dotnet test RollClip.slnx` passes with zero failures.
3. For visual or hardware-dependent changes, include Windows verification notes (see [CONTRIBUTING.md](CONTRIBUTING.md) and [release-validation.md](docs/release-validation.md)).
4. Open a pull request against `main`.

---

## License

RollClip is licensed under the **GNU General Public License v3.0 (GPL-3.0)**. See [LICENSE](LICENSE) for the complete license text.

Third-party component and font notices are preserved in [`docs/licenses/`](docs/licenses/), and the bundled FFmpeg executable is distributed separately under LGPL terms.
