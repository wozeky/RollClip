---
name: rollclip-glass-design
description: "Design or critically review RollClip native WPF Liquid Glass UI, layout, component states and visual polish. Use for design changes and comparisons, not capture logic."
---

# RollClip Liquid Glass design
RollClip is a Windows screen/game recorder and editor, not a marketing website. Preserve existing workflows, Default/Frosted/Crystal/Lite and experimental glass preset; preserve user-requested scope. Check AGENTS.md and current branch/head before changes. Never infer a release/merge request.

1. Establish a **reference and a real-app scene** before code. Choose a specific Apple interaction from the [reference](references/design.md), not a generic glass image. Record scene/time, material, bounds, DPI, backdrop, visual intent, and existing screenshot. Compare same size and backdrop, not two unrelated renders.
2. Make glass a control layer over content rather than filling every card. Prioritize readable record/replay status, navigation, trim timeline and shortcut clarity. Pick one deliberate hierarchy, typography system and icon family. Separate keyboard focus, disabled, pressed, selected, error and recording states.
3. Describe the target through observable features: clear center, narrow curved lens edge, directional rim, background displacement, organic press/lift, adaptive light/dark contrast, occlusion, spacing, active region and motion continuity. Avoid neon outlines, opacity-only fake glass, decorative cards, repeated glows and identical easing everywhere.
4. Change one coherent interaction/component first. Retain native WPF controls, semantics and existing commands. Use semantic Brush/Thickness/CornerRadius tokens and theme dictionaries, not copied React/CSS templates or new frameworks. Make high contrast and reduced motion work; visible keyboard focus must not disappear.
5. Apply the independent critique rubric in [design.md](references/design.md); reject changes that improve still images but worsen usability or capture. Use the optics and performance skills when relevant. Provide paired app captures, a close crop and a phone-scale version. State what visibly changed and what did not.

Upstream skills in the accompanying archive are optional references; the WPF-specific one targets its own NuGet package, not RollClip's renderer. Do not add external feeds/dependencies or run scripts from upstream without reviewing scope, license, security and need.
