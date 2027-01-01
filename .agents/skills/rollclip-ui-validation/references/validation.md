# Validation rubric and evidence
Reference UIA: https://github.com/microsoft/winappCli/tree/35ff4521c74961e2594006de57bbf87acafc5c36/plugins/winapp/skills/winapp-ui-automation
Native WPF gallery: https://github.com/lepoco/wpfui ; accessibility examples: https://github.com/microsoft/WinUI-Gallery ; native controls source: https://github.com/dotnet/wpf

| Field | Evidence |
|---|---|
| Branch / commit / CI run | Exact links, no claim about other heads |
| Feature / changed controls | App navigation path, interaction, approved scope |
| Optics / geometry / motion | Matched full frame, enlarged crop, frame-by-frame clip |
| Accessibility | Keyboard focus, automation name/control type/state, screen reader smoke, high contrast/reduced motion |
| Functional | Replay, recording, source, shortcuts, editor, error cases |
| Performance | Host/WARP vs real adapter, GPU timings, actual present cadence, CPU/GPU and recording metrics |
| Remaining gaps | Explicit unknowns, failed tests and physical device pending |

Use A/B identical scene and viewport. Metric targets are not proof. Check resize, long Turkish labels, scaling, light/dark, disabled state, error/empty library, multi-monitor, lost device. Capture app screenshots directly on Windows and mark simulated assets as such. Ship evidence, not claims.
