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

const CARD_DELAYS = [10, 38, 66] as const;
const SWEEP_WINDOWS = [
  [24, 108],
  [76, 160],
  [128, 212],
] as const;

const FeatureIcon: React.FC<{
  readonly id: FeatureItem['id'];
  readonly size: number;
  readonly accentActive: boolean;
}> = ({ id, size, accentActive }) => {
  const strokeColor = accentActive ? THEME.textPrimary : 'rgba(255, 255, 255, 0.78)';

  if (id === 'discord') {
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

  if (id === 'native') {
    return (
      <svg width={size} height={size} viewBox="0 0 24 24" fill="none">
        <rect
          x={3.5}
          y={4.5}
          width={17}
          height={15}
          rx={3.5}
          stroke={strokeColor}
          strokeWidth={1.75}
        />
        <path
          d="M3.5 9.5H20.5"
          stroke={strokeColor}
          strokeWidth={1.5}
          strokeOpacity={0.75}
        />
        <circle cx={7} cy={7} r={0.9} fill={THEME.accentRed} />
        <circle cx={10} cy={7} r={0.9} fill="rgba(255,255,255,0.45)" />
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
    [totalFrames - 30, totalFrames],
    [0, 1],
    {
      extrapolateLeft: 'clamp',
      extrapolateRight: 'clamp',
      easing: Easing.inOut(Easing.cubic),
    },
  );

  const containerOpacity = interpolate(exitProgress, [0, 1], [1, 0]);
  const containerY = interpolate(exitProgress, [0, 1], [0, -32]);

  const cardWidth = isVertical ? 900 : 1080;
  const titleFontSize = isVertical ? 42 : 44;
  const subtitleFontSize = isVertical ? 23 : 22;
  const iconBoxSize = isVertical ? 72 : 68;
  const cardGap = isVertical ? 30 : 24;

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
          const delay = CARD_DELAYS[index] ?? index * 28;
          const [sweepStart, sweepEnd] = SWEEP_WINDOWS[index] ?? [30, 110];

          const enter = spring({
            frame: Math.max(0, frame - delay),
            fps,
            config: SPRING_PRESETS.snappy,
          });

          const translateY = interpolate(enter, [0, 1], [44, 0]);
          const scale = interpolate(enter, [0, 1], [0.96, 1]);
          const cardOpacity = interpolate(enter, [0, 0.35], [0, 1], {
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

          const isHighlighted = frame >= sweepStart && frame <= sweepEnd + 24;
          const accentBarScale = interpolate(
            frame,
            [sweepStart, sweepStart + 16, sweepEnd + 16, sweepEnd + 36],
            [0.35, 1, 1, 0.55],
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
                  padding: isVertical ? '38px 40px' : '32px 42px',
                  display: 'flex',
                  alignItems: 'center',
                  gap: isVertical ? 28 : 30,
                }}
              >
                {/* Surgical Red Precision Accent Bar */}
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

                {/* Obsidian Glass Icon Well */}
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

                {/* Copy Block */}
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
