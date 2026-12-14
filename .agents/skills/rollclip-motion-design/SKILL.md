---
name: rollclip-motion-design
description: Choreograph RollClip product animation, kinetic type, multi-window assembly, easing or a key press. Use when motion looks flat, jumpy, floaty or out of sync.
---

# RollClip choreography

Read the selected composition timeline before changing any cuts. Keep frame intervals half-open. Drive every layer from a frame index, including subframe shutter samples. Within a Remotion Sequence, account for local frame zero when aligning a sound on the parent timeline.

1. Assign each beat a foreground action, secondary response and background drift. On the save beat, compress F8, release it, then reveal the saved state. On the library beat, carry the same media from the card into the editor. Preserve the actual screen assets under `docs/screenshots/`.
2. Budget the motion around its landing frame. Example at 60 fps for a four-window reveal over 40 frames with 4-frame offsets and 10 frames of reading time, allow `40 - 3 * 4 - 10 = 18` frames per window. Stagger depth and angle as well as position. Keep shadows attached to the same anchor.
3. Pick an initial curve and compare the reference at quarter intervals. Use `Easing.bezier(x1, y1, x2, y2)` in Remotion. Clamp the input domain to [0, 1]. Preserve coordinate overshoot where requested and clamp opacity separately.

| Action | Control points | Review |
| --- | --- | --- |
| Fast arrival | 0.16, 1, 0.30, 1 | Settle before the next cut |
| Reorder visible panels | 0.65, 0, 0.35, 1 | Avoid collisions at midpoint |
| Accelerating exit | 0.70, 0, 0.84, 0 | Clear the next headline |
| Tactile release | 0.34, 1.56, 0.64, 1 | Apply to key travel only |

4. For typography, anchor each word on its baseline. Reserve the final line width before revealing its letters. Preview at 360 px width. If the sun crosses the text, change staging or contrast before adding effects.
5. Render frames around each boundary from two frames before to two frames after. Check for a one-frame gap, doubled key, late motion blur and a missing last letter. Watch once muted to confirm the action reads. Then check the impact with sound. Record which frames changed after review.

Control points adapted from iart.ai under [MIT](LICENSE.upstream). See [source pins](../../../promo-video/SKILLS-CRAFT.md).
