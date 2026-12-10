import React from 'react';
import {
  AbsoluteFill,
  Easing,
  interpolate,
  spring,
  useCurrentFrame,
  useVideoConfig,
} from 'remotion';
import { GlassSurface } from '../components/GlassSurface';
import {
  FeatureItem,
  PROMO_COPY,
  SCENE_TIMING,
  SPRING_PRESETS,
  THEME,
} from '../config';

interface FeaturesSceneProps {
  readonly isVertical: boolean;
}

const CARD_DELAYS = [6, 26, 46] as const;
const SWEEP_WINDOWS = [
  [16, 86],
  [54, 124],
  [92, 166],
] as const;

const FeatureIcon: React.FC<{
  readonly id: FeatureItem['id'];
  readonly size: number;
  readonly accentActive: boolean;
}> = ({ id, size, accentActive }) => {
  const strokeColor = accentActive ? THEME.textPrimary : 'rgba(255, 255, 255, 0.78)';

  if (id === 'gpu') {
    return (
      <svg width={size} height={size} viewBox="0 0 24 24" fill="none">
        <path
          d="M13 2L4.5 13.5H11.5L10.5 22L19.5 10.5H12.5L13 2Z"
          stroke={strokeColor}
          strokeWidth={1.75}
          strokeLinecap="round"
          strokeLinejoin="round"
        />
      </svg>
    );
  }

  if (id === 'editor') {
    return (
      <svg width={size} height={size} viewBox="0 0 24 24" fill="none">
        <circle
          cx={6.5}
          cy={6.5}
          r={2.5}
          stroke={strokeColor}
          strokeWidth={1.75}
        />
        <circle
          cx={6.5}
          cy={17.5}
          r={2.5}
          stroke={strokeColor}
          strokeWidth={1.75}
        />
        <path
          d="M8.27 8.27L19.5 19.5M19.5 4.5L8.27 15.73"
          stroke={strokeColor}
          strokeWidth={1.75}
          strokeLinecap="round"
          strokeLinejoin="round"
        />
        <circle
          cx={12}
          cy={12}
          r={1.2}
          fill={accentActive ? THEME.accentRed : strokeColor}
        />
      </svg>
    );
  }

  return (
    <svg width={size} height={size} viewBox="0 0 24 24" fill="none">
      <path
        d="M12 3L5 6V11.5C5 16.2 7.95 19.95 12 21C16.05 19.95 19 16.2 19 11.5V6L12 3Z"
        stroke={strokeColor}
        strokeWidth={1.75}
        strokeLinecap="round"
        strokeLinejoin="round"
      />
      <path
        d="M9.2 12.2L11.1 14.1L15 10.2"
        stroke={accentActive ? THEME.accentRed : strokeColor}
        strokeWidth={1.9}
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </svg>
  );
};

export const FeaturesScene: React.FC<FeaturesSceneProps> = ({ isVertical }) => {
  const frame = useCurrentFrame();
  const { fps } = useVideoConfig();
  const totalFrames = SCENE_TIMING.features.durationInFrames;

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
  const containerY = interpolate(exitProgress, [0, 1], [0, -28]);

  const cardWidth = isVertical ? 908 : 1080;
  const titleFontSize = isVertical ? 43 : 44;
  const subtitleFontSize = isVertical ? 23 : 22;
  const iconBoxSize = isVertical ? 72 : 68;
  const cardGap = isVertical ? 28 : 22;

  return (
    <AbsoluteFill
      style={{
        justifyContent: 'center',
        alignItems: 'center',
        opacity: containerOpacity,
        transform: `translate3d(0, ${containerY}px, 0)`,
      }}
    >
      <div
        style={{
          display: 'flex',
          flexDirection: 'column',
          gap: cardGap,
          width: cardWidth,
        }}
      >
        {PROMO_COPY.features.items.map((item, index) => {
          const delay = CARD_DELAYS[index] ?? index * 20;
          const [sweepStart, sweepEnd] = SWEEP_WINDOWS[index] ?? [20, 90];

          const enter = spring({
            frame: Math.max(0, frame - delay),
            fps,
            config: SPRING_PRESETS.punch,
          });

          const translateY = interpolate(enter, [0, 1], [40, 0]);
          const scale = interpolate(enter, [0, 1], [0.95, 1]);
          const cardOpacity = interpolate(enter, [0, 0.3], [0, 1], {
            extrapolateRight: 'clamp',
          });

          const sweepProgress = interpolate(
            frame,
            [sweepStart, sweepEnd],
            [-0.35, 1.35],
            {
              extrapolateLeft: 'clamp',
              extrapolateRight: 'clamp',
              easing: Easing.inOut(Easing.quad),
            },
          );

          const isHighlighted = frame >= sweepStart && frame <= sweepEnd + 20;
          const accentBarScale = interpolate(
            frame,
            [sweepStart, sweepStart + 14, sweepEnd + 14, sweepEnd + 30],
            [0.35, 1, 1, 0.58],
            {
              extrapolateLeft: 'clamp',
              extrapolateRight: 'clamp',
            },
          );

          return (
            <div
              key={item.id}
              style={{
                opacity: cardOpacity,
                transform: `translate3d(0, ${translateY}px, 0) scale(${scale})`,
              }}
            >
              <GlassSurface
                borderRadius={24}
                sweepProgress={sweepProgress}
                sweepOpacity={0.95}
                active={isHighlighted}
                style={{
                  padding: isVertical ? '36px 40px' : '30px 42px',
                  display: 'flex',
                  alignItems: 'center',
                  gap: isVertical ? 28 : 30,
                }}
              >
                <div
                  style={{
                    width: 4,
                    height: isVertical ? 58 : 52,
                    borderRadius: 999,
                    backgroundColor: THEME.accentRed,
                    transform: `scaleY(${accentBarScale})`,
                    boxShadow: isHighlighted
                      ? `0 0 18px ${THEME.accentRedGlow}`
                      : 'none',
                    flexShrink: 0,
                  }}
                />

                <div
                  style={{
                    width: iconBoxSize,
                    height: iconBoxSize,
                    borderRadius: 18,
                    backgroundColor: 'rgba(255, 255, 255, 0.035)',
                    border: `1px solid ${
                      isHighlighted ? THEME.glassBorderActive : THEME.glassBorder
                    }`,
                    display: 'flex',
                    alignItems: 'center',
                    justifyContent: 'center',
                    flexShrink: 0,
                  }}
                >
                  <FeatureIcon
                    id={item.id}
                    size={isVertical ? 32 : 30}
                    accentActive={isHighlighted}
                  />
                </div>

                <div
                  style={{
                    display: 'flex',
                    flexDirection: 'column',
                    gap: 8,
                    minWidth: 0,
                  }}
                >
                  <div
                    style={{
                      fontFamily: THEME.fontFamily,
                      fontSize: titleFontSize,
                      fontWeight: 700,
                      letterSpacing: '-0.03em',
                      lineHeight: 1.12,
                      color: THEME.textPrimary,
                    }}
                  >
                    {item.title}
                  </div>
                  <div
                    style={{
                      fontFamily: THEME.fontFamily,
                      fontSize: subtitleFontSize,
                      fontWeight: 400,
                      letterSpacing: '-0.01em',
                      lineHeight: 1.35,
                      color: THEME.textSecondary,
                    }}
                  >
                    {item.subtitle}
                  </div>
                </div>
              </GlassSurface>
            </div>
          );
        })}
      </div>
    </AbsoluteFill>
  );
};
