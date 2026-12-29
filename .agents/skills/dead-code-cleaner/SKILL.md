---
name: dead-code-cleaner
description: Detect and safely remove only proven dead code, unused symbols, and orphan assets across RollClip C#, XAML, promo-video TypeScript, and Python tooling with strict false-positive guards.
---

# RollClip Dead Code Cleaner

Conservative, evidence-only dead code detection across `src/RollClip.Core`, `src/RollClip.App`, `tests/RollClip.Tests`, `tools/`, `promo-video/`, and `docs/`.

## Non-Negotiable Rules

1. **Never delete code based on unverified or heuristic findings.** Every removal requires proof that zero runtime, compile-time, reflection, XAML, CI, packaging, or cross-repo references exist.
2. **If reachability is uncertain, keep the code** and label it `needs-validation` with the reason it could not be proven dead.
3. **Never delete, skip, or disable tests** just because a test covers code you consider unused. Verify whether the production API itself is genuinely obsolete before changing tests.
4. Keep changes minimal, separate from functional/security fixes, and validate every cleanup batch with `regression-verifier`.

## Real-Tool Detection Workflow

### 1. C# / .NET Roslyn unused-symbol diagnostics
```bash
dotnet build RollClip.slnx -c Release /p:AnalysisLevel=latest-recommended /p:EnforceCodeStyleInBuild=true /p:GenerateDocumentationFile=false
```
Inspect diagnostics:
- `IDE0051` (private member unused)
- `IDE0052` (private member written but never read)
- `IDE0059` (unnecessary value assignment)
- `IDE0060` (unused parameter)
- `IDE0005` / `CS8019` (unused `using` directive)
- `CA1812` (internal class never instantiated — check reflection/DI/XAML first!)
- `CA1822` (member can be static — not dead code, style/perf only)
- `CS0162` (unreachable code), `CS0168` / `CS0219` (unused variable), `CS0414` (assigned but unused field)

### 2. TypeScript unused symbols in `promo-video/`
```bash
npm --prefix promo-video exec -- tsc --noEmit --noUnusedLocals --noUnusedParameters
```
(Requires `promo-video/node_modules` installed via `npm ci`; do not fabricate results if offline and uninstalled.)

### 3. Python syntax and unused-import checks in `tools/` and `promo-video/`
```bash
python3 -m py_compile tools/generate_chrome.py tools/train_headshot.py promo-video/check-output.py
```
If `ruff` or `vulture` is installed, run read-only checks (`ruff check --select F401,F841,F811` or `vulture --min-confidence 90`) and manually verify every candidate.

### 4. Whole-repo reference verification (mandatory before any deletion)
For every candidate symbol, file, asset, or config key:
```bash
rg -n '\b<SymbolName>\b' src/ tests/ tools/ packaging/ .github/ promo-video/ docs/
```
Check exact string matches (for reflection/XAML/CLI flags), not only C# AST references.

## Mandatory RollClip False-Positive Guards

Before removing **anything**, explicitly rule out every applicable guard:

| Guard | Where to Check |
| --- | --- |
| **XAML & WPF bindings** | `*.xaml` (`{Binding}`, `{x:Static}`, `{StaticResource}`, `{DynamicResource}`, `x:Name`, `Click=`, `Command=`, `DataType=`, `TargetType=`, `Localization/Strings.*.xaml` resource keys). |
| **Unit-test & internal visibility** | `src/RollClip.Core/RollClip.Core.csproj` sets `<InternalsVisibleTo Include="RollClip.Tests" />` — check `tests/RollClip.Tests/` before removing any `internal` member. |
| **Benchmark & tooling callers** | `tools/RollClip.Bench/` references `RollClip.Core` APIs; `tools/*.py` and `tools/*.ps1` may be run manually or from CI. |
| **COM vtable & P/Invoke layouts** | `RawAudioClient.cs`, `ProcessLoopbackCapture.cs`, `WindowsCapture.cs`, `WindowsCapture.Audio.cs`, `WindowBackdrop.cs` — struct fields, enum entries, delegate signatures, and vtable slot ordering are ABI-sensitive even when unread in C#. |
| **CI smoke & demo CLI flags** | `--smoke-test`, `--material-smoke`, `--motion-demo`, `--capture-smoke` are invoked by `.github/workflows/windows.yml` and handled across `App.xaml.cs`, `MainWindow.xaml.cs`, `MainWindow.Smoke.cs`, `MainWindow.MotionDemo.cs`, `MaterialSmoke.cs`, `MotionBackdropWindow.cs`. |
| **Shared assets & screenshot parity** | `AGENTS.md` requires `home.png`, `library.png`, and `editor.png` synchronized between `docs/screenshots/` and `promo-video/public/screenshots/`. Check `packaging/RollClip.iss`, `RollClip.App.csproj` `<Resource>`/`<Content>`/`<None>`, and `windows.yml` required distribution list before touching any asset or license file. |
| **Localization parity** | Keep `src/RollClip.App/Localization/Strings.en.xaml` and `Strings.tr.xaml` keys synchronized; check `EnglishUi.cs` and dynamic resource lookups. |
| **Serialization & external JSON contracts** | `tests/RollClip.Tests/Fixtures/cs2-round.json`, settings JSON models, GitHub Releases JSON DTOs (`ReleaseFeed.cs`), Discord webhook DTOs (`DiscordWebhook.cs`). |
| **Remotion composition IDs** | `promo-video/src/Root.tsx` IDs (`RollClipVertical`, `RollClipLandscape`, etc.) are referenced by `.github/workflows/render-promo.yml` and `promo-video/package.json`. |
| **Registry legacy cleanup** | `packaging/RollClip.iss` deletes legacy `ClipBridge` Run key on uninstall — do not treat as dead code. |

## Severity / Priority Rubric

- **High**: Unreachable security checks, dead error-handling paths that hide failures, or large unused binaries/assets bloating the installer.
- **Medium**: Confirmed unused classes/files/methods adding maintenance burden or stale API surface (especially with network/process/interop code).
- **Low**: Unused private fields, local variables, imports, or redundant assignments.

## Verification

After removing proven dead code:
1. Confirm `git diff` touches only the proven-dead targets and removes zero live tests or guard checks.
2. Run `regression-verifier` (full Release build, unit tests, `RollClip.Core` line coverage >= 80%, zero vulnerable NuGet deps, screenshot sync).
