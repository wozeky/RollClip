---
name: rollclip-threejs
description: Use for Three.js lighting, camera, glass or chrome look development on RollClip 3D shots. Apply to scenes with real geometry or when matching a prerendered plate.
---

# RollClip glass and camera

## Block the shot

- Place an opaque dune mesh and sun behind the hero object, with foreground details at a separate depth. Use a beveled, closed mesh for the tile and extruded contours for the release number. Mark the app icon as sRGB on a separate plane, offset slightly to prevent z-fighting.
- Pick the angle and apparent size before choosing the track. Given a vertical field of view in radians, an untilted object of height H filling fraction p of the frame fits at distance `H / (2 * p * tan(fov / 2))`. Project all corners to check the tilted extremes. Preserve the hero size as the camera moves and let parallax reveal the depth.
- With an animation mixer, set the shot time explicitly for each sample. For scripted transforms use an absolute function of frame. Confirm a random seek matches a sequential render.

## Material study

The WebGL example below adapts CloudAI-X's material and area light guides under [MIT](LICENSE). The numbers are starting points for a tile roughly one world unit wide.

```ts
import * as THREE from 'three';
import {RectAreaLightUniformsLib} from 'three/addons/lights/RectAreaLightUniformsLib.js';

RectAreaLightUniformsLib.init();
const glass = new THREE.MeshPhysicalMaterial({
  color: 0xffffff, metalness: 0, roughness: 0.065,
  transmission: 1, thickness: 0.07, ior: 1.48,
});
const chrome = new THREE.MeshStandardMaterial({
  color: 0xf5f3ee, metalness: 1, roughness: 0.14,
});
const strip = new THREE.RectAreaLight(0xffecd8, 8, 0.28, 3.1);
strip.position.set(-1.2, 1.1, 1.5);
strip.lookAt(0, 0, 0);
```

Add the light to the scene once. Give chrome a bright studio environment and a dark stripe to reflect. Match thickness to mesh scale. WebGL transmission samples opaque surfaces and the backdrop. For nested glazing, preview a separate background pass before adding another glass layer. Keep the UI above refracting surfaces so text remains readable.

Inspect the widest and closest angles against both day and night backgrounds. Check for doubled contours, missing letters, clipped highlights, unexpected transparency or z-fighting. Compare a small headless render to the interactive view before paying for a long render. If the target lacks WebGL, use the existing offline render path or precomputed plates.

[Source versions and integration notes](../../../promo-video/SKILLS-3D.md)
