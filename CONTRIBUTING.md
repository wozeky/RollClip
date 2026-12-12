# Contributing to RollClip

RollClip targets **Windows 11 x64** using the **.NET 10 SDK**. The entire solution (including the core library and unit tests) also cross-builds and runs unit tests on Linux.

## Build and Test

```powershell
dotnet restore RollClip.slnx
dotnet build RollClip.slnx -c Release --no-restore
dotnet test tests/RollClip.Tests/RollClip.Tests.csproj -c Release --no-build --collect:"XPlat Code Coverage"
```

Both Linux CI and Windows CI enforce zero NuGet vulnerabilities and at least **80% line coverage** on `RollClip.Core`.

## Capture Engine (Windows Live Capture)

For live recording locally on Windows, place the pinned FFmpeg build under `<app-output>/ffmpeg/bin/ffmpeg.exe` using PowerShell (`pwsh` or Windows PowerShell 5.1):

```powershell
./tools/Install-CaptureEngine.ps1 -Destination src/RollClip.App/bin/Release/net10.0-windows/ffmpeg
```

Windows CI builds the self-contained Windows x64 package, verifies the FFmpeg archive SHA-256 and required filters (`gfxcapture`, `ddagrab`), runs synthetic replay/export/WPF/capture smoke tests, and checks silent install/uninstall in an isolated directory.

## Promo Video Project

```bash
cd promo-video
npm ci
npx tsc --noEmit
```

When updating screenshots under `docs/screenshots/`, keep shared `home.png`, `library.png`, and `editor.png` copies in `promo-video/public/screenshots/` synchronized.

## Pull Request Guidelines

- Describe the user-facing impact, the verification commands you ran, and any hardware-dependent scenarios not tested locally.
- For visual or WPF changes, inspect the native WPF screenshots produced by the Windows CI workflow (`ui-screenshots` artifact).
- For performance changes, re-run the synthetic benchmark with the same input and profile (see [docs/performance.md](docs/performance.md)).
- Preserve the GNU GPLv3 license and all third-party notices in `docs/licenses/`.
