---
name: dotnet-bug-hunter
description: Hunt verified security vulnerabilities, P/Invoke and COM interop leaks, IDisposable/DispatcherTimer/event-handler leaks, subprocess deadlocks, Kestrel/HTTP/DPAPI flaws, path traversal, and performance regressions in RollClip's .NET 10 / WPF / Windows 11 x64 codebase.
---

# RollClip .NET Bug Hunter

Evidence-first bug, memory leak, security, and performance auditing tailored to RollClip (`src/RollClip.Core`, `src/RollClip.App`, `tools/RollClip.Bench`).

## Operating Rules

1. **Prove every finding** with exact file path, line numbers, code path, and concrete trigger or reproduction. Never report speculative guesses as confirmed bugs.
2. **Do not delete code on unverified findings.** If unsure whether a symbol, check, or fallback protects an edge case or Windows runtime behavior, classify it as `needs-validation`.
3. **Fix root causes**, not symptoms, and pair every fix with a regression check or unit test. **Never** delete, skip, comment out, or weaken tests to obtain a green build.
4. **Understand before hunting:** for unfamiliar areas, run `audit-context-building` first; for scoped changes/PRs, pair with `differential-review`.

## High-Risk Attack & Reliability Surfaces

| Surface | Key Files | What to Verify |
| --- | --- | --- |
| P/Invoke, COM vtables & unmanaged memory | `src/RollClip.App/RawAudioClient.cs`, `ProcessLoopbackCapture.cs`, `WindowsCapture.cs`, `WindowsCapture.Audio.cs`, `WindowBackdrop.cs`, `MainWindow.MotionDemo.cs`, `MainWindow.xaml.cs` | Balanced `Marshal.Release` / `Marshal.FreeCoTaskMem` in `finally`/`Dispose`, `IDisposable` + safe cleanup on error paths, correct vtable slot offsets & calling conventions, `SetLastError` checks, `IntPtr.Zero` guards, no dangling `GCHandle` or callback lifetime bugs (`RegisterEndpointNotificationCallback`). |
| WPF & managed resource leaks | `src/RollClip.App/ClipEditor.xaml.cs`, `ClipGallery.cs`, `MotionBackdropWindow.cs`, `ChromeGlass.cs`, `PhoneWindow.xaml.cs`, `MainWindow.Motion.cs`, `MotionCraft.Behaviors.cs`, `MainWindow.xaml.cs` | Every `DispatcherTimer` stopped and unsubscribed on window close/unload; `HttpClient` reused (not instantiated per request) with bounded timeouts; `Process`, `FileStream`, `RegistryKey`, and `CancellationTokenSource` disposed; event handlers detached to prevent rooted windows/bitmaps. |
| Subprocess & FFmpeg safety | `src/RollClip.App/WindowsCapture.cs`, `KillSources.cs`, `MainWindow.Smoke.cs`, `MainWindow.MotionDemo.cs`, `ClipGallery.cs`, `src/RollClip.Core/ReplayRecorder.cs`, `ClipExport.cs` | Use `ArgumentList` (never raw interpolated command strings with user paths or titles); read stdout/stderr asynchronously to prevent pipe deadlocks; kill/dispose child processes on cancellation or timeout; avoid `UseShellExecute = true` on untrusted strings or non-`http(s)` URIs. |
| Local Kestrel HTTP server | `src/RollClip.App/PhoneTransfer.cs`, `PhoneWindow.xaml.cs` | Bind address & port exposure, unguessable token/path validation (constant-time compare if comparing secrets), path traversal rejection when serving clip files, request/connection timeouts, rate/size bounds, clean shutdown & disposal of `WebApplication`, no leaking local filesystem paths or stack traces. |
| Secrets, DPAPI & outbound HTTP | `src/RollClip.App/DiscordShareDialog.xaml.cs`, `UpdateCheck.cs`, `MainWindow.xaml.cs`, `ClipEditor.xaml.cs`, `src/RollClip.Core/DiscordWebhook.cs`, `UploadProviders.cs`, `UploadQueue.cs`, `ReleaseFeed.cs` | DPAPI (`ProtectedData.Protect`/`Unprotect` with `DataProtectionScope.CurrentUser`) never falls back to plaintext logging or unencrypted persistence; webhook URLs validated (scheme/host allowlist, `AllowAutoRedirect = false` preserved against SSRF/token forwarding); GitHub release URLs validated before `Process.Start` shell launch. |
| Path traversal, archive & atomic I/O | `src/RollClip.Core/ClipArchive.cs`, `ClipStore.cs`, `DuplicateClips.cs`, `Mp4.cs`, `Mp4FrameTiming.cs`, `src/RollClip.App/StorageMaintenance.cs` | Reject `..`, rooted paths, alternate data streams, and symlink escapes; enforce atomic temp-write + replace; guard integer overflows and malformed MP4 atom/box lengths against excessive allocations or infinite loops. |
| Registry & startup persistence | `src/RollClip.App/MainWindow.xaml.cs` (`Registry.CurrentUser`) | Quote executable path safely in Run key; handle missing/read-only keys gracefully; keep keys aligned with `packaging/RollClip.iss` uninstall cleanup. |
| Concurrency & performance | `src/RollClip.Core/ReplayRecorder.cs`, `FeedTracker.cs`, `KillSignals.cs`, `UploadQueue.cs`, `tools/RollClip.Bench/` | Race conditions, deadlocks, lock-order inversions, `async void` outside WPF event handlers, blocking `.Result`/`.Wait()` on UI thread, unbounded buffers/lists during long capture sessions, hot-loop allocations. |

## Real-Tool Workflow

Run commands from the repo root.

### 1. Roslyn static analysis (real compiler diagnostics)
```bash
dotnet build RollClip.slnx -c Release /p:AnalysisLevel=latest-recommended /p:EnforceCodeStyleInBuild=true
```
Review security (`CA2100`, `CA2300`–`CA2362`, `CA3001`–`CA3147`, `CA5350`–`CA5405`), reliability/disposal (`CA1001`, `CA1063`, `CA2000`, `CA2007`, `CA2012`, `CA2016`, `CA2213`), and performance (`CA1806`, `CA1825`, `CA1829`, `CA1834`, `CA1845`, `CA1860`, `CA1865`) diagnostics. Remember that on Linux, `EnableWindowsTargeting=true` builds `RollClip.App`, while runtime WPF/Win32 execution requires Windows.

### 2. Targeted sink & resource sweep
```bash
rg -n 'ProcessStartInfo|Process\.Start|UseShellExecute|DllImport|LibraryImport|unsafe |Marshal\.|GCHandle|ProtectedData|Registry\.|HttpClient|AllowAutoRedirect|WebApplication|async void|\.Result\b|\.Wait\(' src/
```

### 3. Deep static analysis (when installed)
- Use `.agents/skills/semgrep/` with C# rules (`p/csharp`, `p/security-audit`) and merge results with `merge_sarif.py`.
- Use `.agents/skills/codeql/` (`csharp` query pack) when `codeql` CLI is installed.
- Parse and triage SARIF outputs with `.agents/skills/sarif-parsing/`.

### 4. Benchmark & test checks
- Run unit tests: `dotnet test tests/RollClip.Tests/RollClip.Tests.csproj -c Release --no-build`.
- When diagnosing capture, archive, or export performance on Windows (with FFmpeg available), run `tools/RollClip.Bench` (`replay-smoke`, `export-smoke`, `perf`).

## Severity Rubric

| Severity | Criteria |
| --- | --- |
| **Critical** | Remote/local code execution, arbitrary file write/overwrite, credential/webhook exfiltration over network, or untrusted command injection reachable in default configuration. |
| **High** | Auth/token bypass on `PhoneTransfer`, SSRF/redirect token leak, path traversal outside clip/archive directory, DPAPI bypass exposing secrets, deterministic crash/hang in core capture/save path, or unbounded native memory/handle leak during active recording. |
| **Medium** | Missing disposal/timer detach causing gradual leaks on window reopen, race condition under realistic timing, missing bounds/timeout on local/remote I/O, malformed MP4 DoS/allocation spike, or unvalidated non-critical input. |
| **Low** | Minor defensive hardening gap, non-exploitable code smell, low-impact allocation in cold path, or diagnostic/error-handling inaccuracy. |

## Verification & Reporting Contract

For every confirmed finding, record:
- `ID`, `Severity`, `Confidence` (`high` | `medium`), `Location` (`path:line`), `Category` (`security` | `memory-leak` | `concurrency` | `performance` | `correctness`).
- **Evidence**: exact code path and proof/reproduction (or exact static reasoning if Windows-only runtime).
- **Root Cause**: why the defect occurs.
- **Fix**: minimal targeted patch (no speculative refactoring).
- **Verification**: exact test/build/analyzer command and output — then hand off to `regression-verifier`.
