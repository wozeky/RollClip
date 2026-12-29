# Upstream Provenance

- Repository: `https://github.com/trailofbits/skills`
- Subpath: `plugins/static-analysis/skills/sarif-parsing/`
- Commit: `c8b882174a4a67ef0ff56ea9eb1f02fd62e764e5` (2026-12-10)
- License: CC-BY-SA-4.0 (see `LICENSE`)
- Excluded files: `resources/test_*.py`, `resources/fixtures/`, `agents/`, `assets/`

## Script Security Audit Summary

Reviewed `resources/sarif_helpers.py`:
- Pure local SARIF 2.1.0 parsing helper using Python stdlib (`urllib.parse.unquote` for URI decoding only). No network, subprocess, `eval`, or destructive file operations.
