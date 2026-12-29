---
name: release-security
description: Verify RollClip release integrity, version alignment, screenshot parity, Inno Setup packaging safety, Authenticode code signing, SHA-256 checksums, distribution notices, and update-check security.
---

# RollClip Release Security & Packaging Audit

Validates RollClip's end-to-end release pipeline before cutting or approving a release (`windows.yml`, `packaging/RollClip.iss`, `SECURITY.md`, `UpdateCheck.cs`, `ReleaseFeed.cs`).

## Release Checklist & Real Verification Commands

### 1. Version & release-notes alignment (`AGENTS.md` invariant)
Verify exact version parity across:
- `src/RollClip.App/RollClip.App.csproj` (`<Version>`)
- `README.md` (badges, `New in X.Y.Z`, release tag & download links)
- `CHANGELOG.md` (top release heading)
- `docs/index.html` (JSON-LD `softwareVersion`/`downloadUrl`, badge, download hrefs)
- `docs/releases/vX.Y.Z.md` (must exist — `windows.yml` fails the `release` job if missing)

```bash
VERSION=$(python3 -c "import xml.etree.ElementTree as ET; print(ET.parse('src/RollClip.App/RollClip.App.csproj').findtext('.//Version').strip())")
echo "Target version: $VERSION"
test -f "docs/releases/v${VERSION}.md" && echo "OK: docs/releases/v${VERSION}.md exists" || echo "MISSING: docs/releases/v${VERSION}.md"
rg -n "$(printf '%s' "$VERSION" | sed 's/\./\\./g')" src/RollClip.App/RollClip.App.csproj README.md CHANGELOG.md docs/index.html
```

### 2. Shared screenshot synchronization (`AGENTS.md` invariant)
```bash
for name in home library editor; do
  cmp -s "docs/screenshots/${name}.png" "promo-video/public/screenshots/${name}.png" \
    && echo "OK: ${name}.png synchronized" \
    || echo "MISMATCH: ${name}.png"
done
test -s docs/favicon.ico && echo "OK: docs/favicon.ico non-empty"
```

### 3. Inno Setup packaging (`packaging/RollClip.iss`)
Inspect for:
- `PrivilegesRequired=lowest` (per-user install under `{localappdata}\Programs\RollClip`, no unnecessary UAC elevation).
- `ArchitecturesAllowed=x64compatible` and `ArchitecturesInstallIn64BitMode=x64compatible`.
- `SignedUninstaller=yes` and `SignTool=rollclip` enabled under `#ifdef SignedBuild`.
- `AppMutex=Local\ClipBridge.Desktop` and `CloseApplications=yes` so upgrades do not leave mixed binaries.
- `[Code]` uninstall cleanup removes Run keys cleanly without touching unrelated registry keys or user clip folders.
- No hardcoded machine paths, downloaded payloads, or unquoted `[Run]` arguments.

### 4. Code signing & secret hygiene (`.github/workflows/windows.yml`)
Verify:
- Signing steps execute only when `github.event_name != 'pull_request' && github.ref == 'refs/heads/main'`.
- `SIGN_PFX_BASE64` and `SIGN_PFX_PASSWORD` are passed via `env:` and never printed to logs.
- Temporary `.pfx` and helper script (`codesign.pfx`, `codesign-installer.pfx`, `rollclip-sign.ps1`) are written to `$env:RUNNER_TEMP` and deleted inside `finally`.
- `/fd SHA256 /tr https://timestamp.digicert.com /td SHA256` flags are used for RFC 3161 SHA-256 timestamping.
- `Get-AuthenticodeSignature` enforces `Status -eq 'Valid'` on all three binaries: `RollClip.exe`, `RollClip-Setup-win-x64.exe`, and `unins000.exe`.
- Note for maintainers: when `SIGN_PFX_BASE64` is absent, CI emits a warning and ships unsigned binaries — document this truthfully in `SECURITY.md` and release notes.

### 5. Checksums, release assets & distribution contents
Verify in `.github/workflows/windows.yml`:
- Required distribution check includes `RollClip.exe`, `RollClip.dll`, `RollClip.Core.dll`, `RollClip.runtimeconfig.json`, `Assets/ChromeLoop*.mp4`, `ffmpeg/bin/ffmpeg.exe`, `ffmpeg/LICENSE.txt`, `ffmpeg/SOURCE.txt`, `LICENSE`, and all `licenses/*.txt` files.
- Release job validates `DISPATCH_TAG -cne $tag` (or commit tag `[release vX.Y.Z]` / `[release vX.Y.Z preview]`) against `FileVersionInfo` of the built `RollClip.dll`.
- SHA-256 `.sha256` files are generated for both `RollClip-win-x64.zip` and `RollClip-Setup-win-x64.exe` using lowercase hex `<hash>  <filename>` ASCII format.
- Verify `release` job uses `--target $env:GITHUB_SHA` and passes arguments as an array (`& gh @ghArgs`) without shell interpolation.
- Review `SECURITY.md` instructions (`Get-FileHash`, `Get-AuthenticodeSignature`, private advisory link) stay accurate.

### 6. Update-check security (`src/RollClip.App/UpdateCheck.cs`, `src/RollClip.Core/ReleaseFeed.cs`)
Verify:
- Queries only the official HTTPS GitHub Releases API for `wozeky/RollClip` (no plain HTTP, no arbitrary redirects, bounded timeout, safe `User-Agent`).
- Does not auto-download or execute binaries silently; validates release `html_url` scheme/host (`https://github.com/wozeky/RollClip/...`) before passing to `Process.Start`.
- Handles malformed JSON, rate limits, and prerelease tags safely.

## Severity Rubric

| Severity | Criteria |
| --- | --- |
| **Critical** | Release job exposes signing cert/token to PRs or forks, skips tag/version check allowing arbitrary tag publish, or executes untrusted downloaded update code. |
| **High** | Signing temp `.pfx` not cleaned up in `finally`, missing Authenticode check when signed, broken/missing SHA-256 checksums, or Inno Setup requests unneeded admin privileges / unsafe `[Run]` execution. |
| **Medium** | Version drift across `csproj`/`README.md`/`CHANGELOG.md`/`docs/index.html`, missing license notice in published artifacts, unvalidated update URL opening, or missing release notes file. |
| **Low** | Screenshot parity mismatch, outdated `SECURITY.md` wording, or minor metadata inconsistency. |
