---
name: regression-verifier
description: Enforce RollClip's post-fix verification gate — Release build, unit tests, 80%+ RollClip.Core line coverage, zero vulnerable NuGet dependencies, asset parity, and anti-cheat test diff inspection.
---

# RollClip Regression Verifier

Mandatory verification gate to run after every security fix, bug fix, refactor, or dead-code cleanup in `wozeky/RollClip`.

## Absolute Rules

1. **Never pass verification by deleting, skipping, commenting out, or weakening tests** (no `[Fact(Skip=...)]`, `[Theory(Skip=...)]`, removed assertions, or lowered coverage thresholds).
2. **Every verified bug or security fix requires a regression test** (in `tests/RollClip.Tests/`) or, for Windows-only UI/P/Invoke code that cannot run on Linux, an explicit static check + documented Windows CI smoke requirement.
3. **Report exact command outputs** — never paraphrase a failed or skipped check as passing.
4. **Stay truthful about platform limits:** WPF/Win32/FFmpeg hardware capture runtime checks require the Windows CI runner (`.github/workflows/windows.yml`). Do not claim runtime verification on Linux for Windows-only code paths.

## Mandatory Verification Gate

### 1. Restore & zero-vulnerability NuGet audit
```bash
dotnet restore RollClip.slnx
dotnet package list --project RollClip.slnx --include-transitive --vulnerable --format json --no-restore | python3 -c '
import json, sys
data = json.load(sys.stdin)
if data.get("problems"):
    raise SystemExit(f"Dependency audit problems: {data[\"problems\"]}")
vulns = [
    (p["path"], pkg["id"], pkg["vulnerabilities"])
    for p in data.get("projects", [])
    for fw in p.get("frameworks", [])
    for pkg in fw.get("topLevelPackages", []) + fw.get("transitivePackages", [])
    if pkg.get("vulnerabilities")
]
if vulns:
    raise SystemExit(f"Vulnerable NuGet packages: {vulns}")
print("PASS: 0 NuGet vulnerabilities.")
'
```

### 2. Release build
```bash
dotnet build RollClip.slnx -c Release --no-restore
```
Must exit 0 with no new warnings or errors.

### 3. Unit tests & 80%+ `RollClip.Core` line coverage gate
```bash
RESULTS=$(mktemp -d "${TMPDIR:-/tmp}/rollclip-test-results.XXXXXX")
VSTEST_DISABLE_ARTIFACTS_DIRECTORY_VERIFICATION=1 dotnet test tests/RollClip.Tests/RollClip.Tests.csproj -c Release --no-build --verbosity minimal --results-directory "$RESULTS" --collect:"XPlat Code Coverage"
python3 - "$RESULTS" <<'PY'
import pathlib, sys, xml.etree.ElementTree as ET
reports = list(pathlib.Path(sys.argv[1]).rglob("coverage.cobertura.xml"))
if not reports:
    raise SystemExit("FAIL: Coverage report was not generated.")
root = ET.parse(reports[0]).getroot()
pkg = next((p for p in root.findall("./packages/package") if p.attrib.get("name") == "RollClip.Core"), None)
if pkg is None:
    raise SystemExit("FAIL: RollClip.Core missing from coverage report.")
line_rate = float(pkg.attrib["line-rate"]) * 100.0
branch_rate = float(pkg.attrib["branch-rate"]) * 100.0
print(f"RollClip.Core coverage: {line_rate:.1f}% line, {branch_rate:.1f}% branch")
if line_rate < 80.0:
    raise SystemExit(f"FAIL: RollClip.Core line coverage ({line_rate:.1f}%) is below 80.0%.")
print("PASS: Coverage threshold met.")
PY
rm -rf "$RESULTS"
```

### 4. Tooling, asset parity & promo-video checks
```bash
python3 -m py_compile tools/generate_chrome.py
test -s docs/favicon.ico
for name in home library editor; do
  cmp -s "docs/screenshots/${name}.png" "promo-video/public/screenshots/${name}.png" || {
    echo "FAIL: Screenshot mismatch for ${name}.png"
    exit 1
  }
done
if [ -d promo-video/node_modules ]; then
  npm --prefix promo-video exec -- tsc --noEmit
else
  echo "SKIP: promo-video/node_modules not installed (CI runs npm ci && npx tsc --noEmit)."
fi
```

### 5. Anti-cheat diff inspection (mandatory)
Inspect all changes in `git diff` (or `git diff <base>...HEAD`):
```bash
git diff --stat
git diff -- tests/ .github/workflows/ | rg -n '^\+.*(Skip\s*=|#pragma warning disable|SuppressMessage|NoWarn|threshold|80\.0|continue-on-error:\s*true)|^-\s*\[(Fact|Theory)|^-\s*Assert\.' || echo "PASS: No test-suppression or threshold-weakening patterns added."
```
Verify manually if any line matched:
- No test method deleted or skipped without an approved, documented reason.
- No assertion weakened or removed just to match buggy behavior.
- No analyzer/compiler warning suppressed (`#pragma warning disable`, `NoWarn`, `SuppressMessage`) to hide a real defect.
- No CI coverage threshold lowered or `continue-on-error: true` added to bypass gates.

## Final Verification Report Format

Include:
1. **Build**: pass/fail, warning & error counts.
2. **Tests**: total / passed / failed / skipped counts, duration.
3. **Coverage**: `RollClip.Core` line % and branch % (threshold >= 80.0% line).
4. **NuGet Audit**: vulnerability count and `problems` check.
5. **Assets & Tooling**: screenshot sync, Python compile, TS typecheck status (`PASS` / `SKIP`).
6. **Anti-Cheat Diff Check**: pass/fail + explanation of any test/suppression changes.
7. **Unverified Windows-only checks**: list any smoke tests (`--smoke-test`, `--material-smoke`, `--motion-demo`, `--capture-smoke`, `RollClip.Bench`, Inno Setup) pending Windows CI.
