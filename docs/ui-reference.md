# Clear Liquid Glass UI Reference

## Architecture Overview

RollClip's desktop interface is a native **C# / .NET 10 WPF** application (`1120×760` workspace window with a compact layout floor) using **Clear Liquid Glass** surfaces, bundled **Outfit**, **DM Sans**, and **IBM Plex Mono** typography, and velocity-preserving spring animations (`SpringPhysics.cs`), with no WebView or Electron runtime.

### Visual System & Native Shaders

- **`ChromeGlass`** (`src/RollClip.App/ChromeGlass.cs`): Custom WPF glass container providing specular rim highlights, subtle inset reflections, `GlassStyleProfile` presets (`Crystal`, `Clear`, `Frosted`, `Lite`), and clean `Loaded`/`Unloaded` layout lifecycle tracking.
- **`LiquidGlassEffect` & Live Refraction** (`src/RollClip.App/LiquidGlassEffect.cs`, `MainWindow.DesktopGlass.cs`, `XamlTemplates.FX.Wpf`): Combines the compiled `ps_2_0` pixel shader with live desktop refraction on supported Windows 11 graphics devices, falling back cleanly when reduced transparency or `Lite` mode is enabled.
- **Window Chrome:** Native WPF `WindowChrome` with drag/resize support, keyboard-accessible minimize, maximize/restore, close-to-tray controls, and clean Windows session shutdown (`OnSessionEnding`) handling.
- **Navigation & Views:**
  - **Home:** Source window picker, live armed status and rolling buffer progress bar, replay duration selector (`15–180 s`), sculpted primary hotkey control (`F8`, customizable `F6–F12`), and quick share action.
  - **Library:** Search, game and date filters, favorites, list/grid views, delayed silent hover preview, original MP4 clipboard copy (`Ctrl+V`), quick share/channel upload, and clip recovery.
  - **Clip Editor:** Frame-accurate trimming with `-1f` / `+1f` step buttons, `0.25×` to `2×` preview speed, keyboard shortcuts (`Space`, `Left`/`Right`, `Shift+Left/Right`, `I`, `O`, `B`), timeline bookmarks, independent microphone mute/mix toggle, and target-size MP4 (`10–500 MB`), **Original quality**, **PNG**, or 12 fps **GIF** export.
  - **Settings & Archive:** Capture quality presets, WGC/DXGI/GDI capture method, primary + up to 8 custom hotkeys with conflict validation, per-game auto-capture profiles, watched external folders, Drive-synced backup with verified storage quota bar, live **English / Türkçe** language switching, glass presets, motion toggle, and UI sound controls.

## Animated Backdrop Material & Pause Lifecycle

`tools/generate_chrome.py` deterministically renders an original twisted height field illuminated by studio strips into bundled `960×720`, 30 FPS, 10-second full-range BT.709 H.264 loops (`ChromeLoop.mp4` and `ChromeLoopOverlay.mp4`) plus matching static posters (`ChromePoster.png`, `ChromePosterOverlay.png`). Normal `.NET` builds consume the committed assets and do not require Python, NumPy, Pillow, or FFmpeg.

Decorative playback and ambient indicators automatically pause when:
- the window is hidden, minimized, or inactive,
- live capture is active,
- motion is disabled in Settings,
- Windows disables client-area animations, or
- WPF runs on software rendering tier 0.

If video decoding fails or is unavailable, the static poster remains displayed and all capture, editing, and sharing workflows continue unaffected.

## Automated Verification

Every pull request and push to `main` runs automated checks across Linux and Windows CI:

- **Core & Unit Tests:** Cross-platform `dotnet build` and **147 unit tests** in `RollClip.Tests` enforcing **≥ 80% line coverage** on `RollClip.Core`.
- **WPF UI Smoke (`--smoke-test`):** Launches RollClip in an isolated temp profile, exercises navigation, settings persistence, live English/Turkish switching, gallery filtering, clipboard copy, Clip Editor, and channel sharing, and exports native WPF screenshots (`ui-screenshots` artifact).
- **Material Lifecycle Probe (`--material-smoke`):** Verifies decoded backdrop pixels animate and stop changing when paused.
- **Hosted Window Capture (`--capture-smoke`):** Performs an end-to-end native window capture on the Windows runner and verifies non-black `720p30` decoded frames with FFmpeg.

Hosted CI smoke checks verify rendering, lifecycle, and capture plumbing, but do not substitute for physical Windows 11 hardware validation (real GPU encoders, hardware refraction, multi-monitor setups, anti-cheat games, and in-game FPS/frametime impact).
