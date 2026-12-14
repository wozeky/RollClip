---
name: rollclip-blender
description: Build or inspect optional Blender Cycles shots for RollClip promo-video when the brief mentions bpy, glass, chrome, beveled numerals or studio lighting.
---

# RollClip product geometry

Work from the repository root. Check `blender --version` and read the active composition dimensions and frame rate. Keep Blender optional for workflows that run on CPU. A Blender MCP server is unnecessary for a reviewed local Python scene.

1. Keep an editable text object for the version number. Check the current product version in `src/RollClip.App/RollClip.App.csproj` before making its mesh copy. Use the largest image in `src/RollClip.App/Assets/RollClip.ico` for the icon. Preserve its alpha and proportions.
2. Model the transparent cover as a closed shell with outward normals and applied scale. Start with a thickness near 5% of its width and bevel below half that thickness. Keep the decal separate, just above the face, to prevent z-fighting. Inspect a grazing angle for black seams.
3. Start with these Principled BSDF settings. Socket names vary with Blender releases. Look up inputs by name at runtime. For the lettering, assign chrome to the side wall and keep the front transmissive.

| Surface | Metallic | Transmission | Other inputs |
| --- | --- | --- | --- |
| Chromium | 1 | 0 | Linear RGB 0.550, 0.556, 0.554 and roughness 0.02–0.15 |
| Clear glass | 0 | 1 | Neutral white, IOR 1.5 and roughness near zero |

4. Place one broad softbox behind the shell and a narrow vertical strip to its side. Reflect a dark flag beside the strip. Orbit until a bright and dark edge both survive against the sunset. If glass turns black, inspect normals and transmission bounces first.
5. Keep the background visible to refracted rays. For a glass pass over moving dunes, use the synchronized background as a projection in the scene or render a displacement pass for compositing. A transparent PNG by itself cannot refract a later background.
6. Render the first, midpoint and last pose plus two adjacent frames around the sharpest reflection. Compare noise, clipping, edge crawl and logo contrast on phone-size frames. Estimate the full cost from the slowest frame before launching a CPU sequence.

For a trusted shot, run from the directory containing the prepared file. This example renders frame 1 with no embedded scripts, at the dimensions saved in the scene.

```bash
mkdir -p review
blender --background --factory-startup --disable-autoexec shot.blend -E CYCLES -o //review/frame-#### -F PNG -f 1 -- --cycles-device CPU
```

The material table adapts EL4CTEO's PBR values under [MIT](LICENSE.upstream). See [source pins](../../../promo-video/SKILLS-CRAFT.md).
