# Upstream Provenance

- Repository: `https://github.com/cloudflare/security-audit-skill`
- Subpath: `skills/security-audit/`
- Commit: `ff8913ca900023b4b50b7d0db54fb9c321d7d29f` (2026-12-17)
- License: MIT (see `LICENSE`)
- Excluded files: `*.test.cjs`, `*.test.py`, top-level `examples/` (all runtime `.md`, `.json`, `.cjs`, `.py`, `diff-review/`, and `unit-review/` files retained)

## Script Security Audit Summary

Reviewed all 19 runtime scripts (`.cjs`, `.py`) before vendoring:
- No `eval`, `new Function`, `shell: true`, `os.system`, `execSync`, or credential/env-var exfiltration found.
- `safe-git.cjs` and `unit-review/plan-units.cjs` invoke `git` via `execFileSync` with array arguments.
- `safe-open.cjs` and `delegate/omp-source.py` enforce `O_NOFOLLOW`/path-traversal guards.
- `deps/scan-deps.cjs` queries public vulnerability/registry APIs (`api.osv.dev`, NuGet, npm, PyPI, etc.) and unpacks archives with `execFileSync` (`unzip`/`tar`) when explicitly invoked online — avoid running network lookups unless intended.
- `delegate/run-agents.cjs` spawns configured local reviewer agents and binds an ephemeral `127.0.0.1` HTTP server solely for its sandbox self-test.
