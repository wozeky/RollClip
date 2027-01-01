# Agent Guidelines

RollClip is a native Windows 11 x64 instant replay and game clipping application written in C# (.NET 10 / WPF).

## Build and Verification

- Build and test the solution with `dotnet build RollClip.slnx -c Release` and `dotnet test tests/RollClip.Tests/RollClip.Tests.csproj -c Release --no-build`.
- Keep `RollClip.Core` line coverage at or above 80% with zero vulnerable NuGet dependencies.
- Keep shared `home.png`, `library.png`, and `editor.png` screenshots synchronized between `docs/screenshots/` and `promo-video/public/screenshots/`.
- Keep release version references aligned across `src/RollClip.App/RollClip.App.csproj`, `README.md`, `CHANGELOG.md`, and `docs/index.html`.
- Promo-video production guides live under `.agents/skills/rollclip-*`.
- Security and code quality skills live under `.agents/skills/` (upstream: `security-audit`, `codeql`, `semgrep`, `sarif-parsing`, `audit-context-building`, `differential-review`, `agentic-actions-auditor`; RollClip-specific: `dotnet-bug-hunter`, `dead-code-cleaner`, `supply-chain-audit`, `release-security`, `regression-verifier`).
- Liquid Glass UI skills live under `.agents/skills/` (`rollclip-glass-design`, `rollclip-glass-optics`, `rollclip-motion-engineering`, `rollclip-glass-performance`, `rollclip-ui-validation`).
