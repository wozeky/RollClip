# Release Validation Checklist

Release baseline: **1.4.0** (GitHub tag `v1.0.0-final`) (December 2026 · Windows 11 x64).

## Completed Automated Checks (v1.4.0 Baseline)

- [x] Release build and unit tests (147 tests with ≥ 80% `RollClip.Core` line coverage on `main`).
- [x] Direct and transitive NuGet dependency vulnerability audit (0 known advisories).
- [x] Synthetic rolling replay buffer, MP4 video/audio decoding, size-limited share export, and PNG/GIF export.
- [x] Hosted Windows WPF rendering, typography, clipboard copy, animated chrome lifecycle, motion demo, and native window capture (`--capture-smoke`).
- [x] Silent installer/uninstaller smoke test, ZIP/EXE packaging, and SHA-256 checksum generation.
- [x] [v1.4.0 release assets](https://github.com/wozeky/RollClip/releases/tag/v1.0.0-final) published and verified.
- [x] [Product website](https://wozeky.github.io/RollClip/) and release download links aligned to `v1.0.0-final`.

Use `vMAJOR.MINOR.PATCH` matching the application version for new stable releases. Older clients interpret `v1.0.0-final` as a preview of 1.0.0 and can miss the 1.4.0 update.

> **Code Signing Note:** Signing steps emit a warning and skip cleanly when `SIGN_PFX_BASE64` is not configured. Unless a certificate is configured in CI, releases must **not** be advertised as Authenticode-signed. SHA-256 checksums verify file integrity against the GitHub release asset, not publisher identity.

## Physical Windows 11 Hardware Tests (Pending)

Record the Windows build, GPU/driver version, game title, capture profile, and observed result for each item. **Never mark an item complete without running it on physical Windows 11 hardware.**

- [ ] Back-to-back `F8` replay saves: produce two playable MP4 files with expected clipboard behavior.
- [ ] Original MP4 clipboard mode preserves exact file bytes; 19 MB share export stays separate and ≤ 19,000,000 bytes.
- [ ] `Alt+Tab`, windowed/fullscreen toggles, and resolution changes: no black frames, deadlocks, or silent clips; buffer refill notifications display clearly.
- [ ] Unplugging and reconnecting headsets and microphones: reconnects the expected device or matching audio mode without silently falling back from game audio to full system audio.
- [ ] Hardware encoders (NVIDIA NVENC, AMD AMF, Intel QSV) and software fallback: verify active encoder reporting, visual quality, and audio output.
- [ ] Multi-monitor setups: window capture stays locked to the selected target window; DXGI full-display capture requires explicit user confirmation.
- [ ] Extended gameplay session: inspect A/V drift, CPU/RAM stability, temporary segment cleanup, and clean exit/tray shutdown behavior.
- [ ] Anti-cheat compatibility (e.g., Valorant / Vanguard): test normal stock client capture with zero anti-cheat hooking or bypass behavior.
- [ ] Multiple DPI scales and clean Windows 11 installs: verify UI layout, update notifications, startup toggle, and clean uninstallation (including Run-key removal).
- [ ] Authenticode verification when a valid code-signing certificate is configured: verify `Get-AuthenticodeSignature` reports `Valid` for `RollClip.exe`, `RollClip-Setup-win-x64.exe`, and `unins000.exe`.

Performance changes must be backed by repeatable measurements in [performance.md](performance.md); do not conflate synthetic archive benchmarks with real in-game FPS or frametime telemetry.
