# Changelog

## Unreleased

### Highlights
- **Obsidian Liquid Glass UI & Native Shader:** Redesigned the Windows 11 WPF interface with `ChromeGlass` panels, a compiled `ps_2_0` `LiquidGlassEffect` pixel shader, and a `1120×760` workspace layout.
- **English-First Localization & Live Switcher:** Set English as the default UI language with instant live **English / Türkçe** switching across main controls, dialogs, tooltips, library filters, and status messages without restarting.
- **License:** Switched repository license to **GNU General Public License v3.0 (GPL-3.0)** while preserving third-party component notices in `docs/licenses/`.
- **Clip Editor Upgrades:** Added `-1f` / `+1f` frame-step buttons, keyboard shortcuts (`Space`, `Left`/`Right`, `Shift+Left/Right`, `I`, `O`, `B`), an **Original quality** export preset, live scrubbing timecode, and reliable delayed initialization for channel sharing.
- **Promo Video Pipeline:** Added the Remotion TypeScript project (`promo-video/`) and GitHub Actions workflow (`render-promo.yml`) for 60 FPS 9:16 vertical and 16:9 landscape launch videos.

### Reliability, Audio & Security Hardening
- **Replay Recorder (`RollClip.Core`):** Pinned active segments during MP4 muxing so ring-buffer eviction cannot delete segments mid-save, used unique per-save `.ffconcat` files, validated durations, tightened process cleanup timeouts, and ensured idempotent async disposal.
- **Clip Store, Archive & Export:** Replaced blanket `ReparsePoint` checks with true symlink detection (`LinkTarget`) so OneDrive/Google Drive cloud placeholders work reliably; handled cross-volume file replacement, corrupt library recovery, muted video bitrate allocation, even-width scaling up to 2160p, and proportional duration verification.
- **Upload Queue & Providers:** Added proper `IDisposable` cleanup, prevented retry backoff overflow, blocked renewing locally deleted clips, guarded against concurrent worker loops, capped response reads, hardened link validation, and added SemVer 2.0.0 prerelease ordering in `ReleaseFeed`.
- **Desktop App (`RollClip.App`):** Fixed `ChromeGlass` `LayoutUpdated` leak, handled Windows session shutdown (`OnSessionEnding`) for clean exits and Inno Setup upgrades, hardened WASAPI audio reconnect and post-sleep silence bursts, wired real storage quota bar & live buffer progress, locked buffer length while armed, prevented archive/watch folder overlap loops, enabled `F6–F12` with conflict validation, and eliminated `WFO0003` high-DPI build warnings.
- **Testing, CI & Packaging:** Expanded `RollClip.Tests` to 98 unit tests with 80%+ `RollClip.Core` line coverage enforced in both Windows and Linux CI, added automated GitHub Pages deployment, Dependabot updates, Authenticode signature verification, and Inno Setup metadata/uninstall Run-key cleanup.

## 0.5.0 · Windows Preview

- Added original MP4 clipboard copy, 19 MB share export, and delayed silent hover preview in the library.
- Persisted auto-upload and clipboard toggles immediately and consistently.
- Reopened the active WASAPI audio track when the default device changes and retried the selected microphone with the same device ID.
- Attempted recovery with the selected capture profile when the video stream stalls after returning focus to the game window (refilling the live buffer).
- Reused the sorted library view across unchanged reads and protected originals during quota cleanup when backups are linked.
- Validated MP4 box lengths and media payloads (`mdat`) and enabled folder recovery for completed temporary MP4 files from prior sessions.
- Updated the pinned FFmpeg source and SHA-256 verification; published synthetic performance reports and native WPF screenshots in Actions artifacts. [Release](https://github.com/wozeky/RollClip/releases/tag/v0.5.0)

## 0.4.8

MP4 clipboard mode, grouped settings, and toggleable view transitions. [Release](https://github.com/wozeky/RollClip/releases/tag/v0.4.8)

## 0.4.7

Clip library, system tray integration, clip preview, and rebindable hotkeys. [Release](https://github.com/wozeky/RollClip/releases/tag/v0.4.7)

[All releases](https://github.com/wozeky/RollClip/releases)
