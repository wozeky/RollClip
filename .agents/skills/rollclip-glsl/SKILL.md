---
name: rollclip-glsl
description: Use when developing or debugging GLSL dunes, bevel highlights, Fresnel reflections, refraction or SDF effects for a RollClip promo in WebGL.
---

# RollClip GLSL passes

Identify whether the host is Three.js WebGL ShaderMaterial or a standalone WebGL2 pass. Match the host's uniforms and shader syntax. Treat time as shot frames divided by fps. Supply actual render-target dimensions for each quality setting. Resolve any previous-frame dependency before using parallel frame workers.

## View-space rim

Adapted from CloudAI-X [under MIT](LICENSE). This pair assumes Three.js ShaderMaterial with its default GLSL dialect. Give the fragment stage a linear surface color and put output encoding at the final display pass.

```glsl
// Vertex
varying vec3 eye;
varying vec3 norm;
void main() {
  vec4 p = modelViewMatrix * vec4(position, 1.0);
  eye = -p.xyz;
  norm = normalMatrix * normal;
  gl_Position = projectionMatrix * p;
}
```

```glsl
// Fragment
varying vec3 eye;
varying vec3 norm;
uniform vec3 surface;
void main() {
  float cosine = clamp(dot(normalize(eye), normalize(norm)), 0.0, 1.0);
  float edge = 0.04 + 0.96 * pow(1.0 - cosine, 5.0);
  gl_FragColor = vec4(mix(surface, vec3(1.0, 0.93, 0.86), edge), 1.0);
  #include <tonemapping_fragment>
  #include <colorspace_fragment>
}
```

This isolates edge response. For actual refraction, sample a separate background target with a normal-dependent offset. Clamp coordinates to a half-texel inset and avoid reading from the current write target. Keep the overlay text sharp. For dunes, displace a subdivided surface and update normals using the slope of the displaced height field.

## Diagnostics

Adapted from gokayfem's shader diagnostic methods [under MIT](LICENSE-gokayfem).

1. Inspect silhouettes, normals, material masks, specular and final color separately. Compare the same frame at portrait and landscape aspect ratios. Look for stretched suns and aliasing on diagonal bevels.
2. For SDFs, cap the step count and distance. Reduce step size for warped fields. Guard zero-length vectors and negative square roots. Use ordered smoothstep edges and compute derivatives before divergent control flow.
3. Compile in the actual target context. Save screenshots at a slow turn and the fastest camera move. Record dropped effects when the CI renderer uses software rendering. Inspect frame time before increasing sample counts.

[Source versions and integration notes](../../../promo-video/SKILLS-3D.md)
