---
name: rollclip-glass-optics
description: "Implement or diagnose native Liquid Glass refraction, SDF geometry, highlights, blurs and material optics in RollClip HLSL/D3D11."
---

# Optical fidelity
Start with current PR and shader pass graph. Inspect actual implementation and don't assume an old Skia/HLSL prototype matches current head. Read [optics](references/optics.md) for testable model and provenance.

- Render an owned backdrop surface (no capture pipeline duplication); map WPF layout pixels/DPI into texture space consistently. Work in linear light where required, handle sRGB conversion once; premultiplied-alpha compositing must not introduce dark halos.
- SDF smooth masks and normals must remain coherent under shape deformation and metaball unions; compute signed distance in one space. Shape union first, then optical field; render no internal outline where pills join.
- Generate a smooth inward edge gradient and sample offset along the local normal. Center should transmit a true sample, not an opaque tint. Use bloom/glare, Fresnel-like rim and dispersion only as evidenced; don't distort labels. Use one shared backdrop blur pyramid and select mip/levels based on material/geometry rather than per-control full-window blur.
- Implement clear/frosted material modes, directional reflection, dark edges, adaptive contrast and reduced-transparency fallback with actual scene sampling. Do not claim independent models or fitted constants are Apple's private implementation.
- Instrument each pass and sample orientation using analytic/easy backgrounds; compare diagonal checker and moving text, white/black/high contrast and union transition. Validate outside shader on the real app, visual and timing. Do not present encoded video FPS as live rendering cadence.
- No hidden private Apple APIs or unlicensed source copied. Use permissive reference code only after checking per-file license; unknown-license repos are study only. Preserve attribution. Prefer custom HLSL over adding a competing renderer unless user requests a migration.
