# Upstream Provenance

- Repository: `https://github.com/trailofbits/skills`
- Subpath: `plugins/static-analysis/skills/codeql/`
- Commit: `c8b882174a4a67ef0ff56ea9eb1f02fd62e764e5` (2026-12-10)
- License: CC-BY-SA-4.0 (see `LICENSE`)
- Excluded files: `scripts/test_*.py`, `scripts/pyproject.toml`, `agents/`, `assets/`

## Script Security Audit Summary

Reviewed all 5 runtime scripts (`build_log.sh`, `check_db_quality.py`, `find_databases.sh`, `generate_suite.sh`, `verify_query_suite.py`):
- No network calls, `eval`, `shell=True`, or destructive host commands.
- `verify_query_suite.py` calls `subprocess.run(command, capture_output=True, text=True)` without a shell to run the local `codeql` CLI.
