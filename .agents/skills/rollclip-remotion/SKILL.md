---
name: rollclip-remotion
description: Use when editing, timing, rendering or diagnosing a RollClip Remotion promo composition, including short vertical previews and 60 fps release exports.
---

# RollClip Remotion editing

1. Open `promo-video/src/Root.tsx`, the selected composition and its timing source. Keep existing IDs compatible with Actions. Distinguish sequence-local frames from composition time. For an edit at time *s*, cut at `Math.round(s * fps)`. Subtract adjacent cut positions to obtain durations without drift.
2. Map the first and last readable frames of each action before adding a camera move. Give F8, the save confirmation and the edit range distinct beats. Match the actual WPF captures to the desktop build. Keep the UI labels and app icon intact. Check claims against the current release.
3. Use the composition's fps and dimensions. Render from absolute frame values, including any generated texture, noise and shutter sample. Clamping an entry makes the same frame reproducible during a seek. For a beat inside its own Sequence, the following example reaches full size in 180 ms.

```tsx
const frame = useCurrentFrame();
const {fps} = useVideoConfig();
const size = interpolate(frame, [0, Math.max(1, Math.round(0.18 * fps))], [0.76, 1], {
  easing: Easing.bezier(0.21, 0.83, 0.24, 1),
  extrapolateLeft: 'clamp',
  extrapolateRight: 'clamp',
});
```

4. Prefer local assets and bundled fonts. Use `staticFile` paths relative to `public` for Remotion assets. If using React Three Fiber inside Remotion, pass the composition dimensions into ThreeCanvas and use frame-derived transforms. If 3D is baked offline, keep the first frame and the clip's intended source fps explicit. Preserve audio sync when changing preview scale.
5. Validate in `promo-video` with the lockfile and the installed CLI. Substitute the actual target ID and a valid frame. Run on a machine with the Remotion browser available.

```bash
npm ci
npm run typecheck
npm exec --offline -- remotion still RollClipVertical out/beat.png --frame=120
```

Render just before, at and just after each cut. Compare the same frame when rendered separately and within a sequence. Inspect the export on a phone at normal speed, with audio, then muted. If only still frames were inspected, report that distinction. Check the MP4 streams for frame count, dimensions, duration and audio where expected.

See the [reviewed sources](../../../promo-video/SKILLS-3D.md).
