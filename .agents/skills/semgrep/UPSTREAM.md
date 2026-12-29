# Upstream Provenance

- Repository: `https://github.com/trailofbits/skills`
- Subpath: `plugins/static-analysis/skills/semgrep/`
- Commit: `c8b882174a4a67ef0ff56ea9eb1f02fd62e764e5` (2026-12-10)
- License: CC-BY-SA-4.0 (see `LICENSE`)
- Excluded files: `scripts/test_*.py`, `agents/`, `assets/`

## Script Security Audit Summary

Reviewed `merge_sarif.py` and `run-scans.sh`:
- `merge_sarif.py` performs pure local JSON/SARIF parsing and merging (only references the SARIF JSON schema URI string).
- `run-scans.sh` uses `mktemp -d` with a cleanup trap, validates `third_party` ruleset entries strictly match `https://` git URLs, runs local `semgrep`, and only clears its own scoped output subdirectories (`$RAW_DIR`, `$dest`). Review any custom `--rulesets` file before running without `--dry-run`.
