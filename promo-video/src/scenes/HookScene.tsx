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

const LINE_DELAYS = [8, 34, 60] as const;

export const HookScene: React.FC<HookSceneProps> = ({ isVertical }) => {
  const frame = useCurrentFrame();
  const { fps } = useVideoConfig();
  const totalFrames = SCENE_TIMING.hook.durationInFrames;

  const eyebrowEnter = spring({
    frame,
    fps,
    config: SPRING_PRESETS.punch,
  });

  const exitProgress = interpolate(
    frame,
    [totalFrames - 22, totalFrames],
    [0, 1],
    {
      extrapolateLeft: 'clamp',
      extrapolateRight: 'clamp',
      easing: Easing.inOut(Easing.cubic),
    },
  );

  const containerOpacity = interpolate(exitProgress, [0, 1], [1, 0]);
  const containerScale = interpolate(exitProgress, [0, 1], [1, 1.08]);
  const containerY = interpolate(exitProgress, [0, 1], [0, -28]);

  const ruleProgress = spring({
    frame: Math.max(0, frame - 80),
    fps,
    config: SPRING_PRESETS.snappy,
  });

  const fontSize = isVertical ? 106 : 112;
  const lineGap = isVertical ? 22 : 16;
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
        {/* Crisp Platform Eyebrow */}
        <div
          style={{
            display: 'inline-flex',
            alignItems: 'center',
            gap: 10,
            padding: '8px 18px',
            borderRadius: 999,
            backgroundColor: 'rgba(255, 255, 255, 0.04)',
            border: `1px solid ${THEME.glassBorder}`,
            marginBottom: isVertical ? 10 : 8,
            opacity: eyebrowEnter,
            transform: `translate3d(0, ${interpolate(eyebrowEnter, [0, 1], [-16, 0])}px, 0)`,
          }}
        >
          <span
            style={{
              width: 8,
              height: 8,
              borderRadius: '50%',
              backgroundColor: THEME.accentRed,
              boxShadow: `0 0 12px ${THEME.accentRedGlow}`,
            }}
          />
          <span
            style={{
              fontFamily: THEME.fontFamily,
              fontSize: isVertical ? 20 : 18,
              fontWeight: 600,
              letterSpacing: '0.14em',
              color: THEME.textSecondary,
            }}
          >
            {PROMO_COPY.hook.eyebrow}
          </span>
        </div>

        {/* Rapid-Fire 3-Beat Kinetic Stack */}
        {PROMO_COPY.hook.lines.map((line, index) => {
          const delay = LINE_DELAYS[index] ?? index * 26;
          const enter = spring({
            frame: Math.max(0, frame - delay),
            fps,
            config: SPRING_PRESETS.punch,
          });

          const translateY = interpolate(enter, [0, 1], [fontSize * 1.15, 0]);
          const lineOpacity = interpolate(enter, [0, 0.3, 1], [0, 0.9, 1], {
            extrapolateRight: 'clamp',
          });
          const tracking = interpolate(enter, [0, 1], [0.005, -0.048]);

          const dotScale = spring({
            frame: Math.max(0, frame - (delay + 7)),
            fps,
            config: {
              damping: 12,
              stiffness: 320,
              mass: 0.55,
            },
          });

          return (
            <div
              key={line}
              style={{
                overflow: 'hidden',
                paddingTop: 4,
                paddingBottom: 8,
              }}
            >
              <div
                style={{
                  fontFamily: THEME.fontFamily,
                  fontSize,
                  fontWeight: 800,
                  lineHeight: 1.02,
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

        {/* Sleek accent hairline sealing the hook */}
        <div
          style={{
            marginTop: isVertical ? 20 : 16,
            width: isVertical ? 240 : 300,
            height: 2.5,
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
              background: `linear-gradient(90deg, rgba(255, 255, 255, 0.72) 0%, ${THEME.accentRed} 100%)`,
            }}
          />
        </div>
      </div>
    </AbsoluteFill>
  );
};
