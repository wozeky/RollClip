# Windows Capture Engine

## Design References

- [Capcove capture session](https://github.com/xacnio/capcove/blob/master/src-tauri/src/recording/capture_session.rs) captures a selected window via Windows Graphics Capture and pipes frames into the encoder; its [replay buffer](https://github.com/xacnio/capcove/blob/master/src-tauri/src/recording/replay_buffer.rs) retains keyframe-aligned segments and evicts expired ones.
- [Snag FFmpeg integration](https://github.com/focatdev/snag/blob/main/internal/ffmpeg/ffmpeg.go) handles hardware encoder fallbacks and below-normal export priority; its [WASAPI capture](https://github.com/focatdev/snag/blob/main/internal/wasapi/process_windows.go) demonstrates process-scoped audio capture.
- [Windows Graphics Capture](https://learn.microsoft.com/en-us/windows/apps/develop/media-authoring-processing/screen-capture) captures application windows natively through Windows. [FFmpeg `gfxcapture`](https://www.ffmpeg.org/doxygen/8.1/vsrc__gfxcapture_8c_source.html) exposes window handle (`HWND`), frame rate, and scaling controls. [FFmpeg segment muxer](https://github.com/FFmpeg/FFmpeg/blob/a35157abb9/libavformat/segment.c) emits completed segment CSV entries and flushes each chunk.
- [Segra](https://github.com/Segergren/Segra) separates recording quality presets and user hotkeys.
- [WKI Clipper](https://github.com/WKImods/WKI-Clipper/tree/528f370) inspired the target-size export flow and raw COM process-loopback WASAPI capture. The low-level WASAPI COM interop is adapted from that MIT-licensed source; attribution and license text are shipped in `licenses/WKI-Clipper.txt`.

RollClip's built-in clip editor, timeline bookmarks, and target-size re-encoding pipeline are implemented specifically for this repository.

## Capture & Audio Architecture

`WindowsCapture` enumerates visible, non-minimized desktop windows. When a user selects a window, the bundled FFmpeg binary receives its `HWND` through Windows Graphics Capture (`gfxcapture`), scaling while preserving aspect ratio.

For the selected quality profile, RollClip attempts hardware H.264 encoders in order:
1. **NVIDIA NVENC** (`h264_nvenc`)
2. **AMD AMF** (`h264_amf`)
3. **Intel Quick Sync** (`h264_qsv`)

Profiles target:
- **High (default):** `1080p60` at `12 Mbps`
- **Balanced:** `1080p30` at `8 Mbps`
- **Light:** `720p30` at `4 Mbps`
- **Custom:** height cap `720p`, `1080p`, `1440p`, `4K (2160p)`, or `Native`, at `30`, `60`, `120`, or `144 FPS`, with automatic pixel-area/FPS bitrate scaling or manual `2–150 Mbps`

RollClip never upscales above the captured window or display dimensions and preserves aspect ratio (including ultrawide displays such as `2560x1080`, `3440x1440`, and `5120x1440`). No GPU model allowlists artificially lock options.

For **WGC** (`gfxcapture`) and **DXGI** (`ddagrab`), RollClip attempts GPU-resident zero-copy paths first (direct `d3d11` input for NVENC/AMF, `hwmap=mode=direct:derive_device=qsv` for QSV, plus GPU scaling via `gfxcapture` / `scale_d3d11` / `scale_qsv` when downscaling). If a driver rejects zero-copy or GPU scaling, it falls back to a system-memory transfer at the **same** requested resolution, FPS, and bitrate.

Software Media Foundation (`h264_mf`) fallback is used only when it can satisfy the requested quality without silently downgrading (up to `1080p60`, preserving existing `Light`, `Balanced`, and `High` behavior). If no encoder accepts the requested format (for example, `1440p`, `4K`, `120/144 FPS`, or super-ultrawide native capture where hardware H.264 fails), RollClip reports a clear error with concrete alternatives instead of silently lowering quality. Raw video queues are bounded to 8 packets. Explicit WGC, DXGI, or GDI selections stay on that method instead of silently switching. Full-display **DXGI** (`ddagrab`) captures the primary display output and requires explicit user confirmation. SDR video remains H.264, and no code is injected into the game process.

In the clip editor, **Original quality** exports preserve source bitrate instead of capping at `12 Mbps`, use lossless stream copy for full clips or keyframe-aligned cuts without edit lists, and attempt `h264_nvenc` → `h264_amf` → `h264_qsv` → `h264_mf` when frame-accurate re-encoding, audio mixing, or **multi-cut** dead-section removal (`ClipTimeline`) is required. The editor also renders an asynchronous monochrome **audio waveform** (`AudioWaveform`) and supports universal **audio-spike highlight detection** (adaptive median + MAD energy detection across any game without OCR). In the Library, **Merge clips** (`ClipMerge`) stitches 2–12 local clips into one montage MP4 — using lossless stream copy only when resolution, video codec/config, FPS, timebase, pixel format, edit lists, audio track count, and per-track audio codec/sample rate/channels match, and otherwise falling back to normalized hardware-accelerated re-encoding while preserving all audio tracks including separate microphone channels. **Edit details** manages title, game, `#tags`, and notes (indexed in search), and managed deletion moves clips to the Windows **Recycle Bin** via fail-closed STA COM `IFileOperation` (`FOFX_RECYCLEONDELETE` + `IFileOperationProgressSink`) without permanently deleting files if the Recycle Bin fails.

`ReplayRecorder` supports replay windows up to **10 minutes** (`15`, `30`, `60`, `120`, `180`, `300`, `600 s`) and three replay buffer storage modes — **Auto** (default), **RAM**, and **Disk** — storing only **compressed** keyframe-aligned MPEG-TS segments (never raw uncompressed frames):
- **RAM mode:** FFmpeg streams compressed MPEG-TS directly over `pipe:1` into `MpegTsSegmenter` and `RamSegmentStore`, backed by fixed-size 64 KiB `PooledBlockAllocator` blocks (below the .NET LOH threshold to avoid LOH churn and Gen-2 pauses). No temporary video files or cache folders are written to disk during capture or save; pressing `F8` (or a custom shortcut) pins the selected RAM segments and pipes their chunks straight into FFmpeg `-f mpegts -i pipe:0 -c copy -movflags +faststart` while background recording continues uninterrupted. Auto-Kill and VALORANT Ace scan pinned RAM segments directly without touching disk.
- **Dynamic budget & memory-pressure guard:** `ReplayBufferPlanner` computes a dynamic RAM cap from physical memory (20% of RAM up to 4 GiB, or a user-configured manual `256–16384 MB` cap) while reserving a 10% (`1.5–3 GiB`) OS/game safety floor. Under sustained memory pressure, `ReplayRecorder` shrinks the RAM ring and transitions atomically to **Disk fallback** (flushing a pinned snapshot to disk while keeping RAM readable for concurrent F8/Auto-Kill/screenshot ops, rolling back cleanly if disk writes fail) with an explicit UI notification and without stopping capture.
- **Disk mode:** Preserves the rolling on-disk `part%08d.ts` segment ring, pinning active segments during MP4 muxing and deleting expired unpinned files. Exact save latency and clip duration depend on segment closure and keyframe alignment.
- **Full-session recording, live markers & instant PNG screenshots:** `SessionRecorder` streams continuous crash-safe fragmented MP4 (`+frag_keyframe+empty_moov+default_base_moof`) directly to disk on demand, reports live finalization progress without fixed stop timeouts, preserves recoverable fragmented recordings on remux error/cancellation/crash, and recovers interrupted sessions automatically on relaunch or via **Recover clips**. While instant replay or full-session recording is active, users can drop **live timeline markers** (`F7` by default, merged into saved `Clip.Bookmarks`), grab **instant PNG screenshots** from the latest finalized RAM or Disk segment (`F10` by default), opt in to a **capture-excluded mini status HUD** (`WDA_EXCLUDEFROMCAPTURE`, anchored to the captured monitor/DPI and refused if Windows cannot exclude it), opt in to **read-only XInput controller combos** (zero input injection), select specific displays for **multi-monitor DXGI** (`output_idx`), and opt in to offline **known-game auto-capture** (`GameCatalog`, 80+ PC titles, zero telemetry).

System audio and the optional microphone are captured via Windows WASAPI (`NAudio.Wasapi`) and streamed to FFmpeg over local named pipes. **Game audio** mode uses Windows 11 WASAPI *process loopback* to capture only the selected window's process tree, keeping voice chat and music out of clips. When both game/system audio and a microphone are enabled, the MP4 stores two independent AAC tracks so the editor and share exports can mute or mix the microphone cleanly.

## Distribution & Verification

Inno Setup (`packaging/RollClip.iss`) builds the per-user English/Turkish Windows installer from the verified self-contained publish directory and cleans up RollClip's startup Run-key entry on uninstall without touching user clips or settings. Windows CI exercises silent installation and uninstallation in an isolated temporary directory.

When code-signing credentials (`SIGN_PFX_BASE64`, `SIGN_PFX_PASSWORD`) are configured on `main`, `RollClip.exe`, `RollClip-Setup-win-x64.exe`, and `unins000.exe` (via `/DSignedBuild` and `/Srollclip=...`) are Authenticode-signed with SHA-256 and DigiCert timestamping, then verified with `Get-AuthenticodeSignature`. Unsigned CI builds emit an explicit workflow warning.

Both the installer and portable ZIP bundle a pinned, SHA-256-verified LGPL FFmpeg executable extracted by [`tools/Install-CaptureEngine.ps1`](../tools/Install-CaptureEngine.ps1), alongside its corresponding-source pointers and all third-party notices:

- `LICENSE` (GNU GPLv3)
- `ffmpeg/LICENSE.txt` and `ffmpeg/SOURCE.txt` (FFmpeg LGPL license & source pointers)
- `licenses/WKI-Clipper.txt`, `licenses/NAudio.txt`, `licenses/Outfit.txt`, `licenses/DM-Sans.txt`, `licenses/IBM-Plex-Mono.txt`, `licenses/FluentSystemIcons.txt`

Automated CI validates:
- **Linux CI:** Solution cross-build, NuGet vulnerability audit, unit tests with ≥ 80% `RollClip.Core` line coverage, Python tool syntax, promo-video TypeScript check, and screenshot sync.
- **Windows CI:** Solution build, NuGet audit, unit tests with ≥ 80% `RollClip.Core` line coverage, FFmpeg SHA-256 & encoder/filter checks (`gfxcapture`, `ddagrab`), synthetic replay/export/audio decode checks, performance benchmark artifact, native WPF UI & animated chrome smoke tests, hosted desktop window capture (`--capture-smoke`), complete distribution file verification, and silent installer/uninstaller checks.

Hardware encoders (NVENC/AMF/QSV), physical microphone/headset switching, A/V synchronization in long sessions, and real in-game FPS impact require testing on physical Windows 11 hardware (tracked in [release-validation.md](release-validation.md)).
