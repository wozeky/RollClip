---
name: rollclip-glass-performance
description: "Profile, optimize and verify RollClip WPF/D3D11 glass rendering, interop, idle cost, fullscreen, GPU contention and recorder regressions."
---

# Real-time performance and compatibility
Read [performance](references/performance.md) for API details and protocol.

- Preserve recording/replay lifecycle fixes and same capture settings; inspect overlap with PR #69 when integrating. Do not touch unrelated experimental branches/release.
- Gate rendering on visible, dirty, active scene. No idle shader dispatch, per-frame texture readback, full-window RenderTargetBitmap, redundant desktop capture, resource churn, per-control blur or permanent CompositionTarget.Rendering subscription. Preallocate surfaces, reuse shared blur, fuse shader operations if evidence supports.
- D3DImage uses D3D9 backing, D3D11 interop via compatible shared texture; verify same adapter, formats, sync, bounded lock and dirty rects. Release/rebind front buffer safely on fullscreen/device loss. Keep fallback deterministic and capture unaffected. Do not use the debug layer during measured runs.
- Use delayed/asynchronous GPU timestamp queries, CPU timers separately, PresentMon for actual presentation cadence. WARP validates shader output, not physical GPU speed. Video encoder metadata is not FPS proof.
- Paired A/B: same game scene, driver, monitor, resolution, recording mode; at least five warmed repeats. Compare med/p95/p99 frame time, 1% lows, drops, clip save latency, CPU/GPU/VRAM/RAM. Proposed tolerance <=1% median FPS and <=2% p99 frametime increase only when repeatability supports it; goal is no measurable regression, not a guarantee. Mark hardware unknown without real hardware.
- Regressions: capture/replay and full record active, shortcuts/Alt+Tab, exclusive and borderless, monitor/DPI change, resize, lock/resume, min/restore, device loss, mixed presets, 1h capture. Stop on functional regressions. Report raw results, baseline, CI logs, and gaps, not a marketing claim.
