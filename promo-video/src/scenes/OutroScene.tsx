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
import { PROMO_COPY, SPRING_PRESETS, THEME } from '../config';

interface OutroSceneProps {
  readonly isVertical: boolean;
}

const GitHubMark: React.FC<{ readonly size: number }> = ({ size }) => (
  <svg width={size} height={size} viewBox="0 0 24 24" fill="currentColor">
    <path
      fillRule="evenodd"
      clipRule="evenodd"
      d="M12 2C6.477 2 2 6.484 2 12.017c0 4.425 2.865 8.18 6.839 9.504.5.092.682-.217.682-.483 0-.237-.008-.868-.013-1.703-2.782.605-3.369-1.343-3.369-1.343-.454-1.158-1.11-1.466-1.11-1.466-.908-.62.069-.608.069-.608 1.003.07 1.53 1.032 1.53 1.032.892 1.53 2.341 1.088 2.91.832.092-.647.35-1.088.636-1.338-2.22-.253-4.555-1.113-4.555-4.951 0-1.093.39-1.988 1.029-2.688-.103-.253-.446-1.272.098-2.65 0 0 .84-.27 2.75 1.026A9.564 9.564 0 0 1 12 6.844a9.59 9.59 0 0 1 2.504.337c1.909-1.296 2.747-1.027 2.747-1.027.546 1.379.202 2.398.1 2.651.64.7 1.028 1.595 1.028 2.688 0 3.848-2.339 4.695-4.566 4.943.359.309.678.92.678 1.855 0 1.338-.012 2.419-.012 2.747 0 .268.18.58.688.482A10.02 10.02 0 0 0 22 12.017C22 6.484 17.522 2 12 2Z"
    />
  </svg>
);

export const OutroScene: React.FC<OutroSceneProps> = ({ isVertical }) => {
  const frame = useCurrentFrame();
  const { fps } = useVideoConfig();

  const logoEnter = spring({
    frame: Math.max(0, frame - 6),
    fps,
    config: SPRING_PRESETS.authoritative,
  });

  const dotEnter = spring({
    frame: Math.max(0, frame - 22),
    fps,
    config: {
      damping: 13,
      stiffness: 260,
      mass: 0.65,
    },
  });

  const taglineEnter = spring({
    frame: Math.max(0, frame - 26),
    fps,
    config: SPRING_PRESETS.cinematic,
  });

  const ctaEnter = spring({
    frame: Math.max(0, frame - 40),
    fps,
    config: SPRING_PRESETS.cinematic,
  });

  // Single refined concentric ripple radiating from the surgical red dot on impact
  const rippleProgress = interpolate(frame, [24, 72], [0, 1], {
    extrapolateLeft: 'clamp',
    extrapolateRight: 'clamp',
    easing: Easing.out(Easing.cubic),
  });
  const rippleScale = interpolate(rippleProgress, [0, 1], [1, 3.6]);
  const rippleOpacity = interpolate(rippleProgress, [0, 0.15, 1], [0, 0.55, 0]);

  // Specular glint crossing the GitHub glass pill once before holding clean
  const pillSweep = interpolate(frame, [66, 134], [-0.35, 1.35], {
    extrapolateLeft: 'clamp',
    extrapolateRight: 'clamp',
    easing: Easing.inOut(Easing.quad),
  });

  const haloOpacity = interpolate(frame, [0, 48], [0, 1], {
    extrapolateRight: 'clamp',
  });

  const brandSize = isVertical ? 142 : 156;
  const dotSize = isVertical ? 24 : 26;
  const taglineSize = isVertical ? 30 : 28;
  const urlSize = isVertical ? 30 : 28;

  const logoY = interpolate(logoEnter, [0, 1], [38, 0]);
  const logoTracking = interpolate(logoEnter, [0, 1], [0.015, -0.05]);
  const ctaY = interpolate(ctaEnter, [0, 1], [28, 0]);

  return (
    <AbsoluteFill
      style={{
        justifyContent: 'center',
        alignItems: 'center',
      }}
    >
      {/* Subtle focused obsidian spotlight behind the lockup */}
      <div
        style={{
          position: 'absolute',
          width: isVertical ? 760 : 980,
          height: isVertical ? 760 : 560,
          borderRadius: '50%',
          background:
            'radial-gradient(circle, rgba(255, 255, 255, 0.07) 0%, rgba(255, 255, 255, 0.015) 45%, transparent 72%)',
          opacity: haloOpacity,
          filter: 'blur(32px)',
          pointerEvents: 'none',
        }}
      />

      <div
        style={{
          display: 'flex',
          flexDirection: 'column',
          alignItems: 'center',
          gap: isVertical ? 34 : 28,
        }}
      >
        {/* Monumental RollClip Wordmark + Surgical Red Dot */}
        <div
          style={{
            display: 'flex',
            alignItems: 'baseline',
            justifyContent: 'center',
            opacity: interpolate(logoEnter, [0, 0.35], [0, 1], {
              extrapolateRight: 'clamp',
            }),
            transform: `translate3d(0, ${logoY}px, 0)`,
          }}
        >
          <span
            style={{
              fontFamily: THEME.fontFamily,
              fontSize: brandSize,
              fontWeight: 800,
              letterSpacing: `${logoTracking}em`,
              lineHeight: 0.96,
              color: THEME.textPrimary,
            }}
          >
            {PROMO_COPY.outro.brandName}
          </span>

          <span
            style={{
              position: 'relative',
              display: 'inline-flex',
              alignItems: 'center',
              justifyContent: 'center',
              marginLeft: isVertical ? 14 : 16,
              width: dotSize,
              height: dotSize,
              transform: `scale(${dotEnter})`,
            }}
          >
            {/* Concentric precision ring */}
            <span
              style={{
                position: 'absolute',
                inset: 0,
                borderRadius: '50%',
                border: `1.5px solid ${THEME.accentRed}`,
                transform: `scale(${rippleScale})`,
                opacity: rippleOpacity,
              }}
            />
            {/* Core surgical red dot */}
            <span
              style={{
                width: dotSize,
                height: dotSize,
                borderRadius: '50%',
                backgroundColor: THEME.accentRed,
                boxShadow: `0 0 28px ${THEME.accentRedGlow}`,
              }}
            />
          </span>
        </div>

        {/* Restrained tagline */}
        <div
          style={{
            fontFamily: THEME.fontFamily,
            fontSize: taglineSize,
            fontWeight: 400,
            letterSpacing: '-0.015em',
            color: THEME.textSecondary,
            opacity: taglineEnter,
            transform: `translate3d(0, ${interpolate(taglineEnter, [0, 1], [16, 0])}px, 0)`,
          }}
        >
          {PROMO_COPY.outro.tagline}
        </div>

        {/* Obsidian Liquid Glass GitHub URL CTA Pill */}
        <div
          style={{
            marginTop: isVertical ? 14 : 8,
            opacity: ctaEnter,
            transform: `translate3d(0, ${ctaY}px, 0)`,
          }}
        >
          <GlassSurface
            borderRadius={999}
            sweepProgress={pillSweep}
            sweepOpacity={0.95}
            active
            style={{
              padding: isVertical ? '22px 44px' : '18px 40px',
              display: 'flex',
              alignItems: 'center',
              gap: 16,
            }}
          >
            <span
              style={{
                display: 'inline-flex',
                color: THEME.textSecondary,
              }}
            >
              <GitHubMark size={isVertical ? 28 : 26} />
            </span>
            <span
              style={{
                fontFamily: THEME.fontFamily,
                fontSize: urlSize,
                fontWeight: 600,
                letterSpacing: '-0.02em',
                color: THEME.textPrimary,
              }}
            >
              {PROMO_COPY.outro.repoUrl}
            </span>
          </GlassSurface>
        </div>
      </div>
    </AbsoluteFill>
  );
};
