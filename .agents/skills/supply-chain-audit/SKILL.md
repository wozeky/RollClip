---
name: supply-chain-audit
description: Audit RollClip's NuGet, npm, Python, and pinned FFmpeg dependencies, scan for leaked secrets/credentials, and inspect GitHub Actions workflows for supply-chain and CI/CD security risks.
---

# RollClip Supply Chain & Secrets Audit

Audits every external dependency, binary download, secret surface, and CI/CD workflow in `wozeky/RollClip`.

## Operating Rules

1. Always verify advisories and findings with real tool output — never claim zero vulnerabilities without running the audit commands and checking for `problems` / errors in JSON output.
2. Never print, commit, or echo actual secret values, tokens, webhook URLs, or signing passwords in reports; redact values and report only file path, line number, rule/pattern, and commit SHA.
3. Do not upgrade or remove dependencies blindly — confirm compatibility, licensing, and `regression-verifier` gates.

## 1. NuGet Dependency & License Audit

```bash
dotnet restore RollClip.slnx
dotnet package list --project RollClip.slnx --include-transitive --vulnerable --format json --no-restore
dotnet package list --project RollClip.slnx --include-transitive --deprecated --format json --no-restore
dotnet package list --project RollClip.slnx --include-transitive --outdated --format json --no-restore
```
Verify:
- Zero `problems` and zero `vulnerabilities` across top-level and transitive packages (matches `.github/workflows/linux-ci.yml` and `windows.yml`).
- Flag prerelease/preview dependencies (e.g., `XamlTemplates.FX.Wpf` `1.0.0-preview.5` in `src/RollClip.App/RollClip.App.csproj`) for stability and upstream abandonment risk.
- Confirm every bundled dependency has a matching license notice under `docs/licenses/` and `CopyToPublishDirectory="PreserveNewest"` in `RollClip.App.csproj` (currently: `AutoKills.txt`, `DM-Sans.txt`, `FluentSystemIcons.txt`, `IBM-Plex-Mono.txt`, `NAudio.txt`, `Outfit.txt`, `QRCoder.txt`, `WKI-Clipper.txt`, plus root `LICENSE`).

## 2. npm (`promo-video/`) & Python (`promo-video/glass/`) Audit

```bash
npm --prefix promo-video audit --package-lock-only
npm --prefix promo-video ls --all --json | jq '.dependencies | keys'
```
Verify:
- Lockfile integrity: CI uses `npm ci` against `promo-video/package-lock.json`.
- Check for unexpected `preinstall`/`install`/`postinstall` lifecycle scripts in dependencies.
- Python (`promo-video/glass/requirements.txt`): verify CI uses `python -m pip install --only-binary=:all: -r requirements.txt` (prevents arbitrary `setup.py` execution at install time) and review pinned versions/hashes.
- Optional online OSV/registry check (only when network access is explicitly desired): `.agents/skills/security-audit/deps/scan-deps.cjs`.

## 3. Pinned Capture Engine (FFmpeg) Integrity

Audit `tools/Install-CaptureEngine.ps1` and `.github/workflows/windows.yml`:
- Confirm download URL uses HTTPS and points to a pinned immutable release asset.
- Confirm both the outer ZIP SHA-256 and each inner extracted file (`LICENSE.txt`, `SOURCE.txt`, `bin/ffmpeg.exe`) SHA-256 checksums are verified **before** extraction (`ExtractToFile`).
- Check zip-slip safety (explicit entry allowlist rather than blind `ExtractToDirectory`).
- Confirm required capture filters (`gfxcapture`, `ddagrab`) and H.264 encoders (`h264_nvenc`, `h264_amf`, `h264_qsv`, `h264_mf`) are verified after extraction.

## 4. Secret & Credential Leak Scanning

Use dedicated scanners when available:
```bash
command -v gitleaks >/dev/null && gitleaks detect --source . --redact --report-format json || true
command -v trufflehog >/dev/null && trufflehog git file://. --only-verified --json || true
```
Always run a deterministic fallback sweep across tracked files and git history:
```bash
rg -n -i --hidden -g '!.git' \
  '(discord(app)?\.com/api/webhooks/[0-9]+/[A-Za-z0-9_-]+|gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,}|AKIA[0-9A-Z]{16}|-----BEGIN (RSA |EC |OPENSSH |ENCRYPTED )?PRIVATE KEY-----|SIGN_PFX_BASE64\s*[:=]\s*["'\''][A-Za-z0-9+/=]{20,}|(api[_-]?key|secret|token|password)\s*[:=]\s*["'\''][^"'\''$]{12,})' .
```
Check false positives against tests (e.g., synthetic webhook strings in `tests/RollClip.Tests/DiscordWebhookTests.cs`). If a real secret is found, classify **Critical**, rotate/revoke immediately, and never paste the value into reports or commits.

## 5. GitHub Actions & Dependabot Hardening

Audit all files under `.github/workflows/` (`linux-ci.yml`, `windows.yml`, `render-promo.yml`, `pages.yml`) and `.github/dependabot.yml`:
- **Action pinning**: flag mutable major tags (e.g., `actions/checkout@v7`, `actions/setup-dotnet@v6`, `actions/setup-node@v7`, `actions/setup-python@v5`, `actions/upload-artifact@v7`, `actions/download-artifact@v8`) and recommend pinning to full 40-char commit SHAs (with `# vX` comment) managed by Dependabot.
- **Least privilege**: verify top-level `permissions: contents: read`; only elevate per-job where strictly required (e.g., `release` job in `windows.yml`, `deploy` job in `pages.yml`).
- **Credential hygiene**: verify `persist-credentials: false` on `actions/checkout` whenever pushing is not required (note: check `pages.yml`, which pushes to `gh-pages`).
- **Expression & script injection**: verify untrusted event fields (`github.event.*`, `inputs.*`) are passed via `env:` instead of directly interpolated into `run: ${{ ... }}`. Watch `render-promo.yml` (`run-name`, `inputs.format`) and `windows.yml` (`inputs.release_tag`, `inputs.release_title`, `head_commit.message`).
- **Trigger safety**: flag any `pull_request_target`, `workflow_run`, or fork-accessible secret usage. Verify `SIGN_PFX_BASE64`/`SIGN_PFX_PASSWORD` are gated behind `github.event_name != 'pull_request' && github.ref == 'refs/heads/main'`.
- **AI agent actions**: if any workflow invokes an AI coding agent action, run `.agents/skills/agentic-actions-auditor/`.
- **Automated updates**: confirm `.github/dependabot.yml` covers `nuget` (`/`), `npm` (`/promo-video`), and `github-actions` (`/`), and consider `pip` (`/promo-video/glass`) if Python deps grow.
- **CLI linters (when installed)**: run `actionlint` and `zizmor .github/workflows/`.

## Severity Rubric

| Severity | Criteria |
| --- | --- |
| **Critical** | Real leaked signing certificate/token/webhook, compromised package, or `pull_request_target` secret/code-execution exposure. |
| **High** | Known High/Critical CVE in direct or transitive dependency, unverified binary download in build/release, or command/script injection in GitHub Actions with `write` token or secrets. |
| **Medium** | Mutable action tags without SHA pinning on privileged jobs, missing `persist-credentials: false` where unnecessary, Moderate CVE, or missing lockfile/binary-only constraint. |
| **Low** | Outdated non-vulnerable dependency, Low CVE, missing license notice alignment, or Dependabot ecosystem gap. |
