---
name: rollclip-ui-validation
description: "Review actual RollClip desktop screens, controls, accessibility, optical/motion comparisons and release-readiness evidence."
---

# UI validation
Use [validation](references/validation.md) for the scorecard. Inspect current head/branch and approved scope. Do not claim compiled or tested until actual evidence exists.

- Prefer real app screenshots from Windows UI, not HTML or mockups presented as implementation. For each target take before/after with fixed viewport, DPI, theme, background, interaction timestamp and identical crop. Provide phone-scale plus detail images, actual capture video and trace for temporal evidence.
- Test screen sizes, keyboard navigation, focus, screen reader UIA, contrast, dark/light, high contrast, reduced motion, localizations (including Turkish long labels), no thumbnails, error, empty and busy states. Tab order and keyboard shortcuts remain native; no phantom hitbox from transparent overlay.
- Score before/after 0–3 on optical fidelity, hierarchy, motion, typography, accessibility, interaction functionality and performance. Defects in capture/accessibility are blockers regardless of aesthetics. Record exact version, hardware or hosted WARP, unverified areas.
- No merge, stable promotion or release unless user explicitly authorizes the specific action. A green branch alone does not validate a combined head; avoid overwriting capture changes and re-run integration checks on the actual tested head.
