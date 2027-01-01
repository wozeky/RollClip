# Changelog

## 2.3.0

- Refined the Gargantua backdrop with four samples per pixel around the photon ring and bilinear upscaling of all three glass blur levels.
- Improved text contrast, Settings navigation and switch visibility. Library covers resize with the window and grid view fits two to five columns.
- Replaced the fixed 19 MB label with an estimate based on clip length, video bitrate and audio tracks. Actual file sizes depend on the encoder and content.
- Includes RAM replay, full-session recording, recovery, multi-cut editing and the unified Liquid Glass renderer from the 2.3 previews.

## 2.3.0-beta.2

- Unified the native D3D11/HLSL Liquid Glass optical engine (`Home.hlsl`, `GlassScene.cs`) across Home, Library, and Settings with zero idle redraws (`dispatches=0, presents=0`).
- Added continuous-corner superellipse SDF geometry, `Clear` / `Regular` / `FrostedSheet` / `Accent` material profiles, magnifying `NavLens` tab transitions, Settings audio slider crystal lens, and clipped Gooey+ SDF expansion on Library.
- Replaced the blue-purple wave backdrop with a procedural Gargantua black-hole accretion-disk shader and neutral obsidian glass backing.
- Fixed Settings `APPEARANCE & STARTUP` truncation, added keyboard focus rings on Settings navigation tabs, verified Turkish localization (`settings-tr.png`), and kept capture/replay lifecycle guards intact.

## 2.3.0-beta.1

- Keep recent gameplay in RAM or on disk. Auto mode chooses storage based on available memory. Replay capture can continue while buffered segments move to disk.
- Record full sessions, mark highlights and recover interrupted recordings. RollClip keeps the raw recording when the recovered video is too short or a required audio track is missing.
- Trim multiple sections, inspect audio waveforms and merge clips while keeping separate audio tracks. Merges with more than four audio tracks are rejected to prevent silent track loss.
- Capture screenshots, control recording with gamepad shortcuts and check recording status on the in-game HUD.

## 2.2.0

- Added **1440p**, **4K**, **Native**, and **Custom** recording profiles (`720p / 1080p / 1440p / 4K / Native`, `30 / 60 / 120 / 144 FPS`, Auto or manual `2–150 Mbps` H.264 bitrate) while preserving Light, Balanced, and High presets and keeping `1080p60` as default.
- Preserved source aspect ratios (including ultrawide) without upscaling above capture source dimensions, removed artificial GPU-model feature locks, and replaced silent quality downgrades with explicit English/Turkish errors and alternatives.
- Optimized WGC, DXGI, and QSV capture pipelines with GPU-first zero-copy surface paths (`scale_cuda` / `scale_d3d11` / `vpp_qsv`) and same-quality `hwdownload` fallbacks.
- Removed the 12 Mbps Clip Editor export cap, enabled keyframe-aligned stream copy for unmodified original-quality exports, and added hardware H.264 encoder fallback chains (`NVENC → AMF → QSV → Media Foundation → OpenH264`) for trimmed or filtered exports.
- Expanded `RollClip.Core` tests to 240 passing tests and added 4K stream-copy/GPU-fallback and bundled FFmpeg filter checks to Windows CI.

## 2.1.1

- Hardened replay recorder shutdown to wait for in-flight clip saves before removing temporary buffer directories, and fixed UI-thread shutdown deadlocks in the upload queue and auto-kill worker.
- Improved game-audio A/V sync by clearing pre-connection audio buffers, hardened WASAPI reconnects, and fixed COM pointer/vtable and window-hook leaks.
- Hardened LAN QR phone transfer with constant-time token comparison, symlink checks, and `nosniff` / `Content-Security-Policy` headers.
- Bounded HTTP response reads in Discord webhook and upload providers, added MP4 box-count and duration overflow limits, and enforced symlink ancestor guards on clip replacement, duplicate scans, and video decoding.
- Pinned all GitHub Actions workflows to commit SHAs, hardened Pages deployment credentials, upgraded promo-video Remotion dependencies (`semver` ReDoS fix), and expanded `RollClip.Core` regression tests to 214 passing tests (~90% line coverage).

## 2.1.0

- Pause decorative desktop sampling during all recording modes, startup, teardown and hidden or minimized window states.
- Add optional VALORANT Ace and Clutch clips with dynamic replay length, portrait detection and experimental HS? markers.
- Simplify the editor with separate track mute controls and collapsible export and scan options.

- Review suggested kill markers before saving, preview or skip individual events and undo the latest batch. Scan a trim range at 2 or 4 fps.
- Reuse the local video decoder for compatible segments, confirm overlapping rows independently and ignore transient OCR score drops.

- Added an editor-only setting to lock capture and window discovery without deleting game profiles.
- Scan recorded MP4s for kill bookmarks in the editor. Optional auto clips now analyze only completed WGC video segments, with fresh opt-in required. Removed CS2 configuration writes and listener, League API polling, direct screen OCR and live kill counts. See the README for older CS2 setup cleanup.

- Share an edited clip over a five-minute LAN link with a QR code.
- Preview and export vertical MP4 clips with center cropping or padding, and adjust main and separate microphone levels.
- Group byte-identical local clips on demand, debounce search and skip redundant library saves.

## 2.0.0 · RollClip Final 2.0

- Show the filmstrip R icon in the custom title bar, matching the installer and tray.
- Align the application version with the stable GitHub update channel.
- Verify FFmpeg and its license and source notices individually. Isolate upload cancellation tests from storage delays.
- [Release and checksums](https://github.com/wozeky/RollClip/releases/tag/v2.0.0)

## 1.4.0 · Premium Typography

- Refreshed desktop typography across menus, headings, controls, clip editor, and sharing dialog using bundled **Outfit**, **DM Sans**, and **IBM Plex Mono** with full Turkish glyph coverage.
- Restyled the promo video pipeline with the Aurora Glass theme and synced CC0 sound effects.
- Updated GitHub Actions workflows, .NET test runner/SDK packages, and promo-video dependencies.

## 1.3.0 · Clear Liquid Glass

- Upgraded the Windows 11 desktop UI to Clear Liquid Glass (`Crystal`, `Clear`, `Frosted`, `Lite`) with live `XamlTemplates.FX.Wpf` refraction, draggable navigation, velocity-preserving spring physics, and updated audio sliders and switches.
- Restored live glass rendering reliably after leaving Lite or reduced-transparency mode.
- Expanded Windows motion demo capture and diagnostics in CI.

## 1.1.0 · PNG & GIF Export

- Added frame export as native-resolution **PNG** and selection export (0.25–15 s) as a 12 fps looping **GIF** (up to 640×640), with automatic clipboard copy.
- Added `0.25×` to `2×` preview playback speed in the Clip Editor and nominal frame-interval stepping.
- Fixed Discord export size selection, hotkey rebinding, stale backup status, and decimal input in trim controls.
- Hardened replay validation and protected local files when clearing clip history or backing up clips.

## 1.0.0 · RollClip Final

- **Interface & Localization:** Shipped the native .NET 10 WPF Obsidian Liquid Glass interface (`ChromeGlass` and compiled `LiquidGlassEffect` shader), English-first UI with live **English / Türkçe** switching, and GNU GPLv3 licensing with notices in `docs/licenses/`.
- **Clip Editor Upgrades:** Added `-1f` / `+1f` frame-step buttons, keyboard shortcuts (`Space`, `Left`/`Right`, `Shift+Left/Right`, `I`, `O`, `B`), Original quality export, and live scrubbing timecode.
- **Core Reliability & Security:** Pinned active ring-buffer segments during MP4 muxing, used unique per-save `.ffconcat` files, switched archive checks from `ReparsePoint` to `LinkTarget` for OneDrive/Google Drive compatibility, hardened `UploadQueue` disposal and retry caps, and added SemVer 2.0.0 release ordering.
- **Desktop & CI Hardening:** Fixed `ChromeGlass` layout leak, handled `OnSessionEnding` clean exits, hardened WASAPI reconnects, enabled `F6–F12` conflict validation, added automated GitHub Pages deployment, Dependabot, and ≥ 80% `RollClip.Core` coverage enforcement.

## 0.5.0 · Windows Preview

- Added original MP4 clipboard copy, 19 MB share export, and delayed silent hover preview in the library.
- Reopened active WASAPI audio tracks on default device changes and attempted capture recovery after window focus changes.
- Reused sorted library views across unchanged reads and protected originals during quota cleanup when backups are linked.
- Validated MP4 box lengths and media payloads (`mdat`) and enabled recovery of completed temporary MP4 files.

## 0.4.8

MP4 clipboard mode, grouped settings, and toggleable view transitions.

## 0.4.7

Clip library, system tray integration, clip preview, and rebindable hotkeys.

[All releases](https://github.com/wozeky/RollClip/releases)
