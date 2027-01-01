# Motion reference
- Apple dynamics: https://developer.apple.com/videos/play/wwdc2025/219/?time=89
- Matched geometry: https://developer.apple.com/documentation/swiftui/glasseffecttransition/matchedgeometry
- Motion design corpus: https://github.com/emilkowalski/skills/tree/68bb9f8d35d914dc699e2e2e0540ab88d80f3717/skills/apple-design
- Interruption and motion: https://github.com/emilkowalski/skills/tree/68bb9f8d35d914dc699e2e2e0540ab88d80f3717/skills/improve-animations
- Performance & springs: https://motion.dev/llms.txt
- Reusable semantics: https://github.com/microsoft/XamlBehaviorsWpf ; https://github.com/XamlFlair/XamlFlair
- Gallery: https://motion-primitives.com/docs ; https://magicui.design/docs

Example independent Glass Engineering spring recipe (not Apple constants): press duration .24s / bounce .20; release .50s / .42; glow .42s / 0; morph .42s / .18. Tune based on visual evidence, not as a mandate.
A spring state can integrate x/v toward target under damping; cap/substep long dt, preserve velocity on retarget, stop when position AND velocity are small. Do not lock interaction waiting for animation. Shape SDF uses interpolated geometry rather than animating opacity only. Avoid double compositing outlines.

Review sequence: press/release, interrupted press, rapid nav switches, drag reversal, pointer leaves, keyboard action, overlay dismissed, Ctrl/F8 capture during animation, window resize, minimize/restore. Record same timeline segments and frame timestamps; score perceived responsiveness separately from rendered FPS.
