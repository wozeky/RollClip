<div align="center">

<img src="docs/logo.png" alt="RollClip logo" width="88" height="88" />

<h1>RollClip</h1>

<p>
  <strong>Native Windows 11 instant replay and game clipper in .NET 10 and WPF.</strong><br />
  1080p60 GPU capture, per-game WASAPI audio isolation, and a built-in clip editor. Local files, GPLv3.
</p>

<p>
  <a href="https://github.com/wozeky/RollClip/releases/download/v2.2.0/RollClip-Setup-win-x64.exe"><img src="https://img.shields.io/badge/Download_Installer-v2.2.0-ffffff?style=for-the-badge&logo=windows11&logoColor=07080b" alt="Download Installer v2.2.0" /></a>
  <a href="https://github.com/wozeky/RollClip/releases/download/v2.2.0/RollClip-win-x64.zip"><img src="https://img.shields.io/badge/Portable_ZIP-win--x64-161b26?style=for-the-badge" alt="Portable ZIP" /></a>
  <a href="https://wozeky.github.io/RollClip/"><img src="https://img.shields.io/badge/Website-RollClip-0f1724?style=for-the-badge&color=132230&labelColor=0b0e14" alt="RollClip Website" /></a>
</p>

<p>
  <a href="https://github.com/wozeky/RollClip/actions/workflows/windows.yml"><img src="https://github.com/wozeky/RollClip/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows CI" /></a>
  <a href="https://github.com/wozeky/RollClip/actions/workflows/linux-ci.yml"><img src="https://github.com/wozeky/RollClip/actions/workflows/linux-ci.yml/badge.svg?branch=main" alt="Linux CI" /></a>
  <a href="https://github.com/wozeky/RollClip/releases/latest"><img src="https://img.shields.io/github/v/release/wozeky/RollClip?include_prereleases&color=161b24" alt="Latest Release" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-GPLv3-ef4444.svg" alt="License: GPL v3" /></a>
  <img src="https://img.shields.io/badge/.NET_10-WPF_%C2%B7_FFmpeg-1c2331" alt=".NET 10 WPF and FFmpeg" />
</p>

<p>
  <a href="#interface">Interface</a> ·
  <a href="#features">Features</a> ·
  <a href="#install">Install</a> ·
  <a href="#editor-shortcuts">Editor</a> ·
  <a href="#build-from-source">Build</a> ·
  <a href="CHANGELOG.md">Changelog</a> ·
  <a href="docs/recording.md">Architecture</a> ·
  <a href="docs/performance.md">Benchmarks</a> ·
  <a href="SECURITY.md">Security</a>
</p>

<br />

<img src="docs/screenshots/home.png" alt="RollClip Windows 11 Home Screen" width="880" />

</div>

---

## Interface

<table>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/library.png" alt="RollClip Clip Library" width="100%" /><br />
      <strong>Clip Library</strong><br />
      <sub>Search, game and date filters, favorites, silent hover preview, clip recovery, and direct MP4 clipboard copy (<code>Ctrl+V</code>).</sub>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/editor.png" alt="RollClip Clip Editor" width="100%" /><br />
      <strong>Clip Editor</strong><br />
      <sub><code>0.25×</code> to <code>2×</code> scrubbing, <code>-1f</code> / <code>+1f</code> frame stepping, timeline bookmarks, mic mute toggle, and MP4 / PNG / GIF export.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <img src="docs/screenshots/settings.png" alt="RollClip Settings" width="100%" /><br />
      <strong>Settings</strong><br />
      <sub>Quality presets, WGC / GDI / DXGI capture method, up to 8 custom hotkeys, Clear Liquid Glass styles, and live English / Türkçe switch.</sub>
    </td>
    <td width="50%" valign="top">
      <img src="docs/screenshots/archive.png" alt="RollClip Audio, Backup and Storage" width="100%" /><br />
      <strong>Audio, Backup &amp; Storage</strong><br />
      <sub>Independent game and mic gain sliders, Drive-synced backup folder, and verified storage quota cleanup.</sub>
    </td>
  </tr>
</table>

---

## Features

### Video-only kill detection (beta)

For the least interaction with a running game, select **Settings → Capture → Editor only** and save with recording stopped. This blocks the window picker, manual recording and automatic profile capture across restarts. Leaving the mode restores existing game profiles but keeps automatic kill detection off. Live desktop glass is disabled in this mode and new imports skip automatic uploads. Existing uploads, configured folder backups and explicit sharing are unaffected. Close the game, import a saved MP4, open it in the editor and choose **Find kills → Start scan**. The scan reads just the selected recording. Select **Trim range** to scan only the current in/out selection with a little surrounding context. **Detailed** samples four times per second for short or crowded events. Results are drafts. Select a suggestion, use **Preview** to see three seconds before and two seconds after it, **Skip** false matches, then **Save markers**. **Undo** removes only the last batch during this edit. Cancelling a scan preserves existing bookmarks and the previous suggestions. The original video is unchanged.

**Optional automatic clips** are off by default, including on upgrades from the previous implementation. In **Settings → Capture**, enable video-only auto clips and save. Use Windows Graphics Capture (WGC) on a supported game window and keep it in front. GDI fallback and desktop capture do not run the detector. Choose 1+, 2+ or 3+ kills, a 3/5/7 second gap and up to 15 or 30 seconds within your replay buffer. The manual shortcut remains available.

| Recorded HUD | What to use |
| --- | --- |
| Valorant | Use a standard green/red feed. Leave the name empty for portrait detection or add your visible name for OCR. Ace and Clutch require your name. |
| Counter-Strike 2 | Enter your visible name. The scanner checks the order and colors of opposing names in the kill feed. Headshot labels are unavailable. |
| League of Legends | Keep the personal K/D/A visible at the top right. No name needed. |

**VALORANT Ace (Bela)** is a separate automatic trigger. Select Ace · VAL and enter your visible name. It checks the top-center round banner for ACE or BELA and your name below it. Team Ace, a different name or five rapid kills alone do not qualify. The first matched banner gets a gold timeline button. Detected kills within the saved replay get turquoise markers. Click a marker to seek. Same-sample kills share a count. Markers live in the local library, not in the MP4. No manual scan is needed. Clutch · VAL separately checks the literal CLUTCH banner and name. Dynamic length retains up to 180 seconds of temporary video on disk while a supported round trigger is active. It targets five seconds before the earliest confirmed kill through five seconds after the banner. Recognized BUY PHASE / SATIN ALMA EVRESİ clears prior kills. With incomplete detections it uses the last known buy phase, or at least 30 seconds before the banner if available. A missed phase can include earlier rounds. Fixed 15/30 second modes keep the existing buffer limits. Existing preferences stay fixed until changed. The banner may be missed with hidden names, other languages, stylized fonts or alternate round endings.

Both paths use local Windows OCR on the upper right of the recording. The editor defaults to two frames per second. During recording, only a keyframe of the most recent finalized video segment is sampled, about once per second. Compatible segments share one decoder. Unusual keyframe layouts or decoder stalls switch the session to independent segment reads. Audio, direct screen reads, game APIs, configuration writes and local listeners are not part of detection. No second screen capture or live kill counter. Automatic clips skip uploads, clipboard and sound alerts. Configured folder backups still apply.

VALORANT portrait recognition checks paired yellow edges and opposing team colors. HS? marks a possible headshot on confirmed automatic kills. A small local linear classifier (tools/train_headshot.py, Python and NumPy, no runtime dependencies) was trained on synthetic glyphs, not calibrated gameplay. It never triggers a save on its own.

This is experimental. A Windows OCR language is required for text recognition. A visible baseline and repeated detections are needed. Hidden names, unusual HUDs, spectators, cuts and short events can produce misses or false positives. Markers and streak timing are approximate. No anti-cheat approval or guarantee is implied. Check applicable game and tournament rules. Riot requires product registration even without API access. See the [Valorant](https://developer.riotgames.com/docs/valorant) and [League](https://developer.riotgames.com/docs/lol) policies before distribution. [Source credits](docs/licenses/AutoKills.txt).

**Earlier CS2 setup** — If you used the former setup button, close CS2 and remove only the RollClip-generated `game/csgo/cfg/gamestate_integration_rollclip.cfg` before restarting. The new build does not access the game directory. The old local `cs2-gsi.token` is unused.

### New in 2.1.0

- Live desktop glass pauses during recording, while capture starts or stops, and when the window is hidden or minimized. The selected recording source keeps working.

- **Phone · QR** in the editor prepares the selected range using the current MP4 preset. On a trusted Wi-Fi network, scan the code with your phone. Choose the PC's LAN address if it has multiple adapters. Windows may ask to allow the application on private networks. The transfer sends only the selected file over unencrypted HTTP. Anyone with the private link on the network can download it for five minutes. Closing the window stops active transfers. No cloud upload or phone app is needed.
- **9:16 · Crop** fills the frame from the center. **9:16 · Fit** keeps the whole view with black padding. MP4 exports support separate main and microphone levels when the recording has a separate mic track. The preview volume is independent of the export mix. PNG and GIF retain the source framing.
- **Library → Sort → Copies** compares local files of equal recorded size by SHA-256 on demand. Identical files are grouped together. Missing and unreadable files are skipped. Nothing is deleted.


<table>
  <tr>
    <td width="50%" valign="top">
      <h3>GPU Instant Replay</h3>
      Keeps a rolling <code>15 / 30 / 60 / 120 / 180 s</code> replay buffer and supports up to 8 extra hotkeys (<code>F6–F12</code> or <code>Ctrl</code>/<code>Shift</code> + key). Uses <strong>NVENC</strong>, <strong>AMF</strong>, or <strong>QSV</strong> via a bundled, SHA-256 verified FFmpeg binary and muxes saved clips without re-encoding.
    </td>
    <td width="50%" valign="top">
      <h3>Per-Game WASAPI Audio</h3>
      Uses Windows 11 <em>process loopback</em> to record only the selected game window and its child processes, keeping Discord voice chat and music out of clips. Records your microphone on a second AAC track for clean muting or mixing in the editor.
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>Editor &amp; Fast Sharing</h3>
      Trim with <code>I</code> and <code>O</code>, step individual frames, drop timeline bookmarks, and export original-quality MP4, target-size MP4 (<code>10–500 MB</code>), source-resolution <strong>PNG</strong>, or 12 fps looping <strong>GIF</strong> (<code>640×640</code>). Copy directly to clipboard, post to DPAPI-encrypted Discord webhooks, or create links via <strong>Litterbox</strong>, <strong>Gofile</strong>, or <strong>Catbox</strong>.
    </td>
    <td width="50%" valign="top">
      <h3>Native Windows 11 &amp; Local-First</h3>
      Built in C# (.NET 10 / WPF) with Clear Liquid Glass presets (<code>Crystal</code>, <code>Clear</code>, <code>Frosted</code>, <code>Lite</code>), bundled <strong>Outfit</strong>, <strong>DM Sans</strong>, and <strong>IBM Plex Mono</strong> fonts, per-game auto-capture profiles, external folder watch, and verified Drive backups. No accounts and no Electron runtime.
    </td>
  </tr>
</table>

### Capture Profiles

| Preset | Output | Bitrate | Encoder Priority |
| --- | --- | --- | --- |
| **High** *(default)* | `1080p` · `60 fps` | `12 Mbps` H.264 | `NVENC` → `AMF` → `QSV` → `Media Foundation` → `OpenH264` |
| **Balanced** | `1080p` · `30 fps` | `8 Mbps` H.264 | `NVENC` → `AMF` → `QSV` → `Media Foundation` → `OpenH264` |
| **Light** | `720p` · `30 fps` | `4 Mbps` H.264 | `NVENC` → `AMF` → `QSV` → `Media Foundation` → `OpenH264` |
| **Custom** | `720p / 1080p / 1440p / 4K / Native` · `30 / 60 / 120 / 144 fps` | Auto or `2–150 Mbps` H.264 | `NVENC` → `AMF` → `QSV` → `Media Foundation` → `OpenH264` (no silent downgrade) |

---

## Install

**RollClip 2.2.0** is the stable download. [Try 2.3.0-beta.2](https://github.com/wozeky/RollClip/releases/tag/v2.3.0-beta.2) for unified Liquid Glass UI, RAM replay, session recovery and multi-cut editing.

Requires **Windows 11 x64 (build 22000 or newer)**. Both downloads are self-contained and bundle the .NET 10 runtime and pinned FFmpeg binary.

| Package | Link | Notes |
| --- | --- | --- |
| **Windows Installer** | [`RollClip-Setup-win-x64.exe`](https://github.com/wozeky/RollClip/releases/download/v2.2.0/RollClip-Setup-win-x64.exe) | Per-user install, Start Menu shortcut, English &amp; Turkish wizard |
| **Portable ZIP** | [`RollClip-win-x64.zip`](https://github.com/wozeky/RollClip/releases/download/v2.2.0/RollClip-win-x64.zip) | Extract to any folder and launch `RollClip.exe` |
| **Checksums** | [`v2.2.0 Release`](https://github.com/wozeky/RollClip/releases/tag/v2.2.0) | `.sha256` files for verifying download integrity |

```powershell
Get-FileHash .\RollClip-Setup-win-x64.exe -Algorithm SHA256
```

1. Launch your game, refresh the window list from the top bar, and pick the game window.
2. Select your replay buffer duration (`15–180 s`) and turn **Record** on.
3. Press **`F8`** after a play to save a `1080p60` MP4 straight to `Videos\RollClip`.
4. Open **Library** or **Clip Editor** to trim, export PNG/GIF, or copy to clipboard (`Ctrl+V`).

> [!TIP]
> RollClip opens in **English** by default and switches live between **English** and **Türkçe** under **Settings → Appearance &amp; Startup → Language · Dil**.

> [!NOTE]
> **Upgrading from ClipBridge:** Exit ClipBridge from the system tray and launch RollClip. Existing settings, library paths, and clips are kept automatically.

---

## Editor Shortcuts

<details>
<summary><strong>View Clip Editor controls and PNG / GIF export limits</strong></summary>

<br />

| Control | Action |
| --- | --- |
| `Space` | Play / pause clip preview |
| `←` / `→` | Step backward or forward one frame (`-1f` / `+1f`) |
| `Shift+←` / `Shift+→` | Jump by larger interval |
| `I` / `O` | Set trim start (In) and end (Out) |
| `B` | Add timeline bookmark at playhead |
| `0.25×` – `2×` | Change preview playback speed (does not alter exported video speed) |
| **PNG** | Export current frame at source resolution to `Share` and copy to clipboard |
| **GIF** | Export `0.25–15 s` selection as silent 12 fps looping GIF (max `640×640`) and copy to clipboard |

</details>

---

## Build From Source

Requires the **.NET 10 SDK**. The core library and unit tests build and pass on both Windows and Linux; the desktop app targets Windows 11 x64.

```powershell
dotnet restore RollClip.slnx
dotnet build RollClip.slnx -c Release --no-restore
dotnet test tests/RollClip.Tests/RollClip.Tests.csproj -c Release --no-build
```

For live capture on Windows, bundle the pinned FFmpeg binary into the output `ffmpeg/` folder using `tools/Install-CaptureEngine.ps1`. Synthetic benchmarks live in `tools/RollClip.Bench`.

<details>
<summary><strong>Repository structure</strong></summary>

<br />

| Path | Description |
| --- | --- |
| [`src/RollClip.App`](src/RollClip.App) | Native .NET 10 WPF app, WGC/GDI/DXGI capture, WASAPI process loopback, Clear Liquid Glass UI, and editor |
| [`src/RollClip.Core`](src/RollClip.Core) | Rolling replay buffer, MP4/PNG/GIF export, clip store, backup verification, spring physics, and upload queue |
| [`tests/RollClip.Tests`](tests/RollClip.Tests) | Unit tests enforcing ≥ 80% `RollClip.Core` line coverage |
| [`tools/`](tools) | FFmpeg installer script (`Install-CaptureEngine.ps1`), benchmark suite (`RollClip.Bench`), and backdrop generator |
| [`packaging/`](packaging) | Inno Setup per-user Windows installer (`RollClip.iss`) |
| [`docs/`](docs) | Architecture notes, benchmarks, screenshots, release notes, and [GitHub Pages](https://wozeky.github.io/RollClip/) site |
| [`promo-video/`](promo-video) | Remotion TypeScript and Glass C++ pipelines for 60 fps vertical and landscape videos |

</details>

---

## Contributing &amp; License

Bug reports, hardware encoder validation notes, and pull requests are welcome. Check [CONTRIBUTING.md](CONTRIBUTING.md) and [docs/release-validation.md](docs/release-validation.md) before opening a PR.

RollClip is licensed under the **GNU General Public License v3.0 (GPL-3.0)**. See [LICENSE](LICENSE) for details. Third-party notices live in [`docs/licenses/`](docs/licenses/), and the bundled FFmpeg executable is distributed separately under LGPL terms.
