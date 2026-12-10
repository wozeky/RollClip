import React from 'react';
import {
  AbsoluteFill,
  Easing,
  interpolate,
  spring,
  useCurrentFrame,
  useVideoConfig,
} from 'remotion';
import { PROMO_COPY, SCENE_TIMING, SPRING_PRESETS, THEME } from '../config';

interface HookSceneProps {
  readonly isVertical: boolean;
}

const LINE_DELAYS = [8, 44, 82] as const;

export const HookScene: React.FC<HookSceneProps> = ({ isVertical }) => {
  const frame = useCurrentFrame();
  const { fps } = useVideoConfig();
  const totalFrames = SCENE_TIMING.hook.durationInFrames;

  const exitProgress = interpolate(
    frame,
    [totalFrames - 30, totalFrames],
    [0, 1],
    {
      extrapolateLeft: 'clamp',
      extrapolateRight: 'clamp',
      easing: Easing.inOut(Easing.cubic),
    },
  );

  const containerOpacity = interpolate(exitProgress, [0, 1], [1, 0]);
  const containerScale = interpolate(exitProgress, [0, 1], [1, 1.05]);
  const containerY = interpolate(exitProgress, [0, 1], [0, -24]);

  const ruleProgress = spring({
    frame: Math.max(0, frame - 108),
    fps,
    config: SPRING_PRESETS.cinematic,
  });

  const fontSize = isVertical ? 104 : 110;
  const lineGap = isVertical ? 26 : 18;
  const horizontalPadding = isVertical ? 96 : 180;

  return (
    <AbsoluteFill
      style={{
        justifyContent: 'center',
        alignItems: 'center',
        paddingLeft: horizontalPadding,
        paddingRight: horizontalPadding,
        opacity: containerOpacity,
        transform: `translate3d(0, ${containerY}px, 0) scale(${containerScale})`,
      }}
    >
      <div
        style={{
          display: 'flex',
          flexDirection: 'column',
          alignItems: isVertical ? 'flex-start' : 'center',
          gap: lineGap,
          width: '100%',
          maxWidth: isVertical ? 880 : 1280,
        }}
      >
        {PROMO_COPY.hook.lines.map((line, index) => {
          const delay = LINE_DELAYS[index] ?? index * 38;
          const enter = spring({
            frame: Math.max(0, frame - delay),
            fps,
            config: SPRING_PRESETS.snappy,
          });

          const translateY = interpolate(enter, [0, 1], [fontSize * 1.15, 0]);
          const lineOpacity = interpolate(enter, [0, 0.35, 1], [0, 0.85, 1], {
            extrapolateRight: 'clamp',
          });
          const tracking = interpolate(enter, [0, 1], [-0.01, -0.045]);

          const dotScale = spring({
            frame: Math.max(0, frame - (delay + 10)),
            fps,
            config: {
              damping: 14,
              stiffness: 280,
              mass: 0.6,
            },
          });

          return (
            <div
              key={line}
              style={{
                overflow: 'hidden',
                paddingTop: 6,
                paddingBottom: 10,
              }}
            >
              <div
                style={{
                  fontFamily: THEME.fontFamily,
                  fontSize,
                  fontWeight: 700,
                  lineHeight: 1.04,
                  letterSpacing: `${tracking}em`,
                  color: THEME.textPrimary,
                  opacity: lineOpacity,
                  transform: `translate3d(0, ${translateY}px, 0)`,
                  display: 'flex',
                  alignItems: 'baseline',
                  whiteSpace: 'nowrap',
                }}
              >
                <span>{line}</span>
                <span
                  style={{
                    color: THEME.accentRed,
                    display: 'inline-block',
                    transform: `scale(${dotScale})`,
                    transformOrigin: 'center bottom',
                    marginLeft: 2,
                  }}
                >
                  .
                </span>
              </div>
            </div>
          );
        })}

        {/* Minimal obsidian-glass hairline rule sealing the 3-beat hook */}
        <div
          style={{
            marginTop: isVertical ? 28 : 24,
            width: isVertical ? 220 : 280,
            height: 2,
            backgroundColor: 'rgba(255, 255, 255, 0.08)',
            borderRadius: 999,
            overflow: 'hidden',
            opacity: interpolate(ruleProgress, [0, 0.2], [0, 1], {
              extrapolateRight: 'clamp',
            }),
          }}
        >
          <div
            style={{
              width: `${Math.min(100, ruleProgress * 100)}%`,
              height: '100%',
              background: `linear-gradient(90deg, rgba(255, 255, 255, 0.55) 0%, ${THEME.accentRed} 100%)`,
            }}
          />
        </div>
      </div>
    </AbsoluteFill>
  );
};
