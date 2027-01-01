# Optical technical notes (independent implementations, not Apple shader disclosure)
Primary independent open reference:
- Liquid Glass Engineering pinned spec: https://github.com/rookasrudzianskas/liquid-glass-mac-windows-ios-android/blob/4a8a352419716f851d09d054c843a26c67fb8e99/spec/OPTICS.md
- Windows docs: https://liquid-glass-engineering.vercel.app/docs/windows
- Port references, including vectors, GLSL and JS math: https://github.com/rookasrudzianskas/liquid-glass-mac-windows-ios-android/tree/4a8a352419716f851d09d054c843a26c67fb8e99/plugins/liquid-glass/skills/liquid-glass-port/references
- Glass HQ architecture: https://github.com/Glass-HQ/liquid-glass/tree/b067afea7beba149dfd812deb09cb875fec1923d/packages/liquid-glass/src
- Studio interactive parameters: https://liquid-glass.yinchao.dev/
- Meniscus reference: https://oliverrr2424.github.io/webgl-apple-liquid-glass/
- Unity HLSL port notes: https://github.com/shayann07/liquidglass/blob/main/docs/unity.md
- Public independent optical explanation: https://aave.com/design/building-glass-for-the-web
- Real macOS system analysis (no license verified; analysis only, no copying): https://github.com/SaMaili/liquid-glass-renderer

## Baseline numerical reference
Engineering implementation's independent optical model: continuous corner superellipse exponent 3.26, extent limited to min(1.528*r, half dimension); nominal bevel 20 layout units, sample displacement proportional to -normal*(1-sqrt((2-depth)*depth)); cap refraction at min(60,.75*min dimension). Regular blur sigma 7.33 with tone-dependent fill; edge lighting directional, not constant white outline. These are project-local model values, not measured Apple constants. Normalize coordinate systems and use safe clamping at size, zero gradient, texture edges and invalid DPI. Validate analytic vector comparisons with tolerance suited to precision; upstream CPU 1e-4, WARP 2e-3 was reported for its own vectors, not RollClip's results.

## Controlled tests
Create scene with checker grid, diagonal line, color gradient, high contrast text and moving high-frequency content. Compare inner center transmission, refraction displacement near each edge, edge thickness, blur width, color dispersion, directional highlights, shadow/contrast, silhouette/alpha and clipping. For close separate or merged shapes, check continuity and absence of inner rings; compare lens movement frame-by-frame. Distinguish scene color changes from fixed gradients. Test 100/150/200% DPI, very small controls and non-square aspect ratios, clipped backdrop and thin stroke.
Use captured real implementation, never substitute a mock. No Apple-perfect claim without matched renders and actual dynamic evidence.
