# RollClip Promo Video (Remotion)

TypeScript-based Remotion project producing 15-second, 60 FPS H.264 MP4 promo videos for RollClip in an **Obsidian Liquid Glass** aesthetic.

## Compositions

| Composition ID | Resolution | Aspect | Duration | Output |
| --- | --- | --- | --- | --- |
| `RollClipVertical` | `1080×1920` | 9:16 (TikTok / Reels / Shorts) | 15s (900 frames @ 60 FPS) | `out/rollclip-vertical.mp4` |
| `RollClipLandscape` | `1920×1080` | 16:9 (X / Reddit / YouTube / README) | 15s (900 frames @ 60 FPS) | `out/rollclip-landscape.mp4` |

## Commands

```bash
npm ci
npx tsc --noEmit
npm run dev              # Open Remotion Studio preview
npm run render:vertical  # Render out/rollclip-vertical.mp4
npm run render:landscape # Render out/rollclip-landscape.mp4
npm run render:all       # Render both formats
```

## Customizing Copy & Styling

All copy strings, scene timings, colors, and spring physics presets live in `src/config.ts`.
UI screenshots are loaded from `public/screenshots/`.
