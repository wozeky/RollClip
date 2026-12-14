---
name: rollclip-cinematography
description: Direct a RollClip trailer, match a reference shot, design camera blocking or review framing, lens perspective and focus for portrait or landscape delivery.
---

# RollClip camera and shot matching

Measure the reference from an authorized local copy. Keep it out of public build artifacts. Read frame rates and presentation timestamps first. For variable-rate sources, match by time.

1. Log each shot's start and end time, focal subject, projected width divided by frame width, normalized center, horizon, dominant edge angle and strongest audio hit. Mark camera parameters inferred from a flat image as estimates. Convert each absolute timestamp independently with `round(time * outputFps)`.
2. Pick the movement that reveals the feature. The following starting points use a 36 mm horizontal sensor. Match the actual sensor fit when rotating a camera to portrait.

| Subject | Camera move | Focus and light |
| --- | --- | --- |
| F8 control | Detail glide along the glass at 85–100 mm | Track the key face and keep the bright strip clear of the letters |
| App mark and version | Move around the bevel near 50 mm | Keep the silhouette distinct with a soft rim against the sun |
| Editor and library | Pull back near 35 mm to uncover both windows | Deepen focus for readable UI and stage the controls in separate planes |

3. Animate camera position to produce parallax. Estimate distance with `distance = objectWidth * focalLength / (sensorWidth * projectedWidthFraction)` for a centered front-facing panel. Use consistent physical units. Check actual projected corners after tilt. For a phone preview, keep the key action inside the central 80% of width until a deliberate close-up.
4. Cut across matching details such as the F8 circle and timeline playhead. Preserve motion direction across the cut or pause before reversing. Move the focus target with the control. Shorten shutter during a fast label reveal if text smears.
5. Compare time-matched frames at entry, peak movement and settle. Run the following for a common timestamp, then watch the adjacent frames for an accidental focus jump. Measure portrait and landscape separately.

```bash
ffmpeg -v error -ss 4.2 -i reference.mp4 -ss 4.2 -i promo.mp4 \
  -filter_complex "[0:v]scale=-2:640,setsar=1[a];[1:v]scale=-2:640,setsar=1[b];[a][b]hstack" \
  -frames:v 1 -y comparison.png
```

The shot table adapts lens and camera vocabulary from fal.ai under [MIT](LICENSE.upstream). See [source pins](../../../promo-video/SKILLS-CRAFT.md).
