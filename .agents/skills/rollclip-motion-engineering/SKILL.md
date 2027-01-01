---
name: rollclip-motion-engineering
description: "Design and implement interruptible morphs, press, slider, navigation and control animations in RollClip WPF/D3D11 UI."
---

# Motion
Observe the Apple scene and define start/end/intermediate states, what physically moves and which elements are static. Read [motion](references/motion.md) for tuning and acceptance.

- Model state by stable element IDs, normalized progress/position and velocity; preserve velocity when retargeted. Avoid stacked Storyboards or animations restarting from default values. Follow actual pointer travel and release; no final snap or visual discontinuity.
- Prefer transform or shader parameter animations that do not remeasure whole WPF layouts, and never animate idle for ambience. Coalesce one invalidation per frame, stop scheduling when converged, respect loaded/unloaded and visibility changes.
- Navigation/tab transitions: move lens to selected destination, observe material change, keep icons/text mechanically readable; not a generic crossfade. Action triad: smooth union/separation with one optical field, no internal seams. Slider: lensed thumb tracks value, accessible value remains native.
- Press reacts promptly, then returns with controlled overshoot; feedback not blocking operation. Test rapid repeated clicks, pointer exit/cancel, route changes mid-animation, keyboard, reduced-motion, DPI and resizing.
- Compare frame time-matched captures and presentation timestamps against reference; tune perceptually before claiming fidelity. Keep motion separate from capture state and do not disrupt existing controls/shortcuts.
