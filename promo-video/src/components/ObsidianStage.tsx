import React from 'react';
import { AbsoluteFill, interpolate, useCurrentFrame } from 'remotion';
import { THEME, VIDEO_CONFIG } from '../config';

interface ObsidianStageProps {
  readonly isVertical: boolean;
}

/**
 * Pure obsidian backdrop (#050507) with subtle, slow-moving chrome silk
 * reflections and a whisper-thin architectural frame that echoes RollClip's
 * black-chrome desktop material without distracting from foreground typography.
 */
export const ObsidianStage: React.FC<ObsidianStageProps> = ({ isVertical }) => {
  const frame = useCurrentFrame();
  const total = VIDEO_CONFIG.durationInFrames;

  const ribbonShiftX = interpolate(frame, [0, total], [-90, 90]);
  const ribbonShiftY = interpolate(frame, [0, total], [45, -45]);
  const secondaryShiftX = interpolate(frame, [0, total], [70, -70]);
  const subtlePulse = Math.sin((frame / 90) * Math.PI) * 0.025 + 0.075;

  const inset = isVertical ? 44 : 52;

  return (
    <AbsoluteFill
      style={{
        backgroundColor: THEME.bg,
        overflow: 'hidden',
      }}
    >
      {/* Primary obsidian-chrome ambient fold */}
      <div
        style={{
          position: 'absolute',
          inset: '-25%',
          background: `radial-gradient(62% 38% at 50% 42%, rgba(255, 255, 255, ${subtlePulse.toFixed(4)}) 0%, rgba(160, 175, 210, 0.025) 38%, transparent 72%)`,
          transform: `translate3d(${ribbonShiftX}px, ${ribbonShiftY}px, 0) rotate(-14deg)`,
        }}
      />

      {/* Secondary sculpted specular chrome contour */}
      <div
        style={{
          position: 'absolute',
          inset: '-30%',
          background:
            'linear-gradient(128deg, transparent 36%, rgba(255, 255, 255, 0.032) 48%, rgba(255, 255, 255, 0.068) 50%, rgba(255, 255, 255, 0.024) 52.5%, transparent 64%)',
          transform: `translate3d(${secondaryShiftX}px, ${-ribbonShiftY * 0.6}px, 0)`,
        }}
      />

      {/* Deep corner vignette to keep edges pure #050507 */}
      <div
        style={{
          position: 'absolute',
          inset: 0,
          background:
            'radial-gradient(85% 85% at 50% 50%, transparent 45%, rgba(5, 5, 7, 0.88) 100%)',
        }}
      />

      {/* Architectural hairline frame with four subtle corner ticks */}
      <div
        style={{
          position: 'absolute',
          inset,
          border: '1px solid rgba(255, 255, 255, 0.035)',
          borderRadius: isVertical ? 28 : 24,
          pointerEvents: 'none',
        }}
      />
    </AbsoluteFill>
  );
};
