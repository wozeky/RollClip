# RollClip

[![Windows CI](https://github.com/wozeky/RollClip/actions/workflows/windows.yml/badge.svg?branch=main)](https://github.com/wozeky/RollClip/actions/workflows/windows.yml)
[![GitHub Release](https://img.shields.io/github/v/release/wozeky/RollClip?include_prereleases&color=111318)](https://github.com/wozeky/RollClip/releases)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-F04444.svg)](LICENSE)
![Platform](https://img.shields.io/badge/Platform-Windows%2011%20x64-050507)
![Stack](https://img.shields.io/badge/.NET%2010-WPF%20%C2%B7%20FFmpeg-1c1f26)

**Capture the moment. Trim cleanly. Share in one click.**

**RollClip** is a fast, lightweight, open-source (**GNU GPLv3**) instant replay and game clipping app built natively for **Windows 11 x64** in **.NET 10 / WPF** with an **Obsidian Liquid Glass** interface. No accounts, no bloat, no paywalls, and no Electron overhead — hit **F8** to save your last gameplay moments locally as MP4, trim frame-by-frame, and paste directly to chat.

**[Live Website](https://wozeky.github.io/RollClip/)** · **[Download v0.5.0](https://github.com/wozeky/RollClip/releases/tag/v0.5.0)** · **[Changelog](CHANGELOG.md)** · **[Capture Architecture](docs/recording.md)** · **[Performance](docs/performance.md)** · **[Security](SECURITY.md)**

---

![RollClip Obsidian Liquid Glass Home Screen](docs/screenshots/home.png)

| Clip Library | Clip Editor |
| :---: | :---: |
| ![RollClip Clip Library](docs/screenshots/library.png) | ![RollClip Clip Editor](docs/screenshots/editor.png) |
| **Settings** | **Audio, Backup & Storage** |
| ![RollClip Settings](docs/screenshots/settings.png) | ![RollClip Audio and Storage Settings](docs/screenshots/archive.png) |

---

## Highlights

- **Instant Replay Buffer (`F8` + 8 Extra Shortcuts)**
  Rolling `15 / 30 / 60 / 120 / 180 s` buffer writes only the moments you actually save. Add up to 8 custom shortcuts (`F6–F12` or `Ctrl`/`Shift` + key) with independent clip lengths.
- **Hardware-Accelerated Capture Without OBS**
  Uses Windows Graphics Capture (`WGC`), `GDI`, or full-display `DXGI` (`ddagrab`) with a bundled, SHA-256 verified FFmpeg engine. Prioritizes **NVIDIA NVENC**, **AMD AMF**, and **Intel Quick Sync (QSV)**, with software Media Foundation (`720p30`) fallback. Quality presets: **High (`1080p60`)**, **Balanced (`1080p30`)**, and **Light (`720p30`)**.
- **Per-Game Process Audio & Separate Microphone Track**
  Captures only the selected game's process tree via Windows WASAPI *process loopback*, keeping voice chat out of your clips unless you choose system audio. Optionally record your microphone as a second AAC track and toggle it during export.
- **Built-In Clip Editor & Flexible Sharing**
  Timeline bookmarks, frame-accurate trim bounds, and size-target presets (**10 / 19 / 50 / 100 / 500 MB**). Copy share-ready MP4s straight to your clipboard (`Ctrl+V`), post to saved server channel webhooks protected with Windows DPAPI, or generate account-free share links via **Litterbox**, **Gofile**, or **Catbox**.
- **Native .NET 10 WPF · Obsidian Liquid Glass**
  Zero browser runtime. Features a custom optical refraction shader (`LiquidGlassEffect`), sculptural metaball controls, smart-pausing chrome motion backdrop, optional subtle UI audio cues, and **English (default) / Turkish** language switching live inside Settings.
- **Per-Game Profiles, Folder Watch & Local Backup**
  Save per-executable capture profiles with auto-start, watch external recording folders (such as ShadowPlay), and mirror new clips to a Google Drive-synced folder with verified backup-aware storage cleanup.

---

## Installation & Quick Start

**Requirements:** Windows 11 x64 (build 22000+). Both the installer and portable package are self-contained and bundle the .NET 10 runtime and pinned FFmpeg binary.

### 1. Download

- **[Windows Installer (`RollClip-Setup-win-x64.exe`)](https://github.com/wozeky/RollClip/releases/download/v0.5.0/RollClip-Setup-win-x64.exe)** — Per-user setup, Start Menu shortcut, English/Turkish installer.
- **[Portable ZIP (`RollClip-win-x64.zip`)](https://github.com/wozeky/RollClip/releases/download/v0.5.0/RollClip-win-x64.zip)** — Extract the archive and launch `RollClip.exe`.

Verify download integrity against the `.sha256` checksum on the release page:

```powershell
Get-FileHash .\RollClip-Setup-win-x64.exe -Algorithm SHA256
```

### 2. Record Your First Clip

1. Launch your game, refresh the window list from the top capsule, and select the game window.
2. Pick your replay buffer duration (`15–180 s`) and toggle **Record** on.
3. Press **`F8`** right after a clutch play — the MP4 is saved immediately to `Videos\RollClip`.
4. Open **Library** or the **Clip Editor** to trim, prepare a **19 MB** share copy, and press `Ctrl+V` in chat.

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
