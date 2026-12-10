import React from 'react';
import {
  AbsoluteFill,
  Easing,
  Img,
  interpolate,
  spring,
  staticFile,
  useCurrentFrame,
  useVideoConfig,
} from 'remotion';
import { GlassSurface } from '../components/GlassSurface';
import { PROMO_COPY, SCENE_TIMING, SPRING_PRESETS, THEME } from '../config';

interface UiRevealSceneProps {
  readonly isVertical: boolean;
}

export const UiRevealScene: React.FC<UiRevealSceneProps> = ({ isVertical }) => {
  const frame = useCurrentFrame();
  const { fps } = useVideoConfig();
  const totalFrames = SCENE_TIMING.uiReveal.durationInFrames;

  const enter = spring({
    frame,
    fps,
    config: SPRING_PRESETS.cinematic,
  });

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

  // Continuous gentle 3D orbit + soft zoom across the 5-second showcase
  const driftProgress = interpolate(frame, [0, totalFrames], [0, 1], {
    extrapolateLeft: 'clamp',
    extrapolateRight: 'clamp',
    easing: Easing.inOut(Easing.sin),
  });

  const entryRotateX = interpolate(enter, [0, 1], [15, 0]);
  const entryRotateY = interpolate(enter, [0, 1], [-12, 0]);
  const entryY = interpolate(enter, [0, 1], [78, 0]);

  const orbitRotateX = interpolate(driftProgress, [0, 1], [5.2, 1.4]);
  const orbitRotateY = interpolate(driftProgress, [0, 1], [-5.5, 4.8]);
  const smoothZoom = interpolate(driftProgress, [0, 1], [0.95, 1.065]);

  const exitScale = interpolate(exitProgress, [0, 1], [1, 0.94]);
  const exitY = interpolate(exitProgress, [0, 1], [0, -28]);
  const sceneOpacity =
    interpolate(enter, [0, 0.35], [0, 1], { extrapolateRight: 'clamp' }) *
    interpolate(exitProgress, [0, 1], [1, 0]);

  // Dual specular light refraction sweeps passing over the liquid glass frame
  const primarySweep = interpolate(frame, [48, 172], [-0.35, 1.35], {
    extrapolateLeft: 'clamp',
    extrapolateRight: 'clamp',
    easing: Easing.inOut(Easing.quad),
  });
  const secondarySweep = interpolate(frame, [188, 286], [-0.35, 1.35], {
    extrapolateLeft: 'clamp',
    extrapolateRight: 'clamp',
    easing: Easing.inOut(Easing.quad),
  });
  const activeSweep = frame < 180 ? primarySweep : secondarySweep;
  const activeSweepOpacity = frame < 180 ? 1 : 0.72;

  // Travelling top-rim chrome glint synced with primary sweep
  const rimGlintX = interpolate(activeSweep, [-0.35, 1.35], [-15, 115]);

  // Calm surgical-red REC indicator pulse
  const recPulse = 0.55 + 0.45 * Math.sin((frame / 28) * Math.PI);

  // HUD strip entrance
  const hudEnter = spring({
    frame: Math.max(0, frame - 26),
    fps,
    config: SPRING_PRESETS.snappy,
  });
  const hudY = interpolate(hudEnter, [0, 1], [28, 0]);

  const windowWidth = isVertical ? 940 : 1000;
  const windowHeight = Math.round(windowWidth * 0.75);

  return (
    <AbsoluteFill
      style={{
        justifyContent: 'center',
        alignItems: 'center',
        opacity: sceneOpacity,
      }}
    >
      {/* Subtle overhead ambient glow cast behind the glass window */}
      <div
        style={{
          position: 'absolute',
          width: isVertical ? 880 : 1160,
          height: isVertical ? 680 : 620,
          borderRadius: '50%',
          background:
            'radial-gradient(circle, rgba(255, 255, 255, 0.085) 0%, rgba(255, 255, 255, 0.02) 45%, transparent 72%)',
          filter: 'blur(36px)',
          transform: `scale(${smoothZoom})`,
          pointerEvents: 'none',
        }}
      />

      <div
        style={{
          display: 'flex',
          flexDirection: 'column',
          alignItems: 'center',
          gap: isVertical ? 44 : 28,
          transform: `translate3d(0, ${exitY}px, 0) scale(${exitScale})`,
        }}
      >
        {/* Minimal vertical top anchor header */}
        {isVertical && (
          <div
            style={{
              display: 'flex',
              flexDirection: 'column',
              alignItems: 'center',
              gap: 12,
              opacity: hudEnter,
              transform: `translate3d(0, ${interpolate(hudEnter, [0, 1], [-18, 0])}px, 0)`,
            }}
          >
            <div
              style={{
                display: 'flex',
                alignItems: 'baseline',
                gap: 6,
                fontFamily: THEME.fontFamily,
                fontSize: 42,
                fontWeight: 700,
                letterSpacing: '-0.04em',
                color: THEME.textPrimary,
              }}
            >
              <span>{PROMO_COPY.uiReveal.brandLabel}</span>
              <span
                style={{
                  width: 9,
                  height: 9,
                  borderRadius: '50%',
                  backgroundColor: THEME.accentRed,
                  boxShadow: `0 0 14px ${THEME.accentRedGlow}`,
                }}
              />
            </div>
            <div
              style={{
                fontFamily: THEME.fontFamily,
                fontSize: 23,
                fontWeight: 400,
                letterSpacing: '-0.01em',
                color: THEME.textSecondary,
              }}
            >
              {PROMO_COPY.uiReveal.caption}
            </div>
          </div>
        )}

        {/* 3D Perspective Obsidian Liquid Glass Window Frame */}
        <div
          style={{
            perspective: 1800,
            perspectiveOrigin: '50% 50%',
          }}
        >
          <div
            style={{
              transform: `translate3d(0, ${entryY}px, 0) scale(${smoothZoom}) rotateX(${(
                entryRotateX + orbitRotateX
              ).toFixed(2)}deg) rotateY(${(entryRotateY + orbitRotateY).toFixed(2)}deg)`,
              transformStyle: 'preserve-3d',
            }}
          >
            <GlassSurface
              borderRadius={isVertical ? 26 : 24}
              sweepProgress={activeSweep}
              sweepOpacity={activeSweepOpacity}
              active
              style={{
                padding: isVertical ? 12 : 14,
                background:
                  'linear-gradient(160deg, rgba(255, 255, 255, 0.065) 0%, rgba(12, 13, 18, 0.88) 38%, rgba(8, 8, 12, 0.94) 100%)',
                boxShadow:
                  '0 45px 120px rgba(0, 0, 0, 0.85), 0 8px 30px rgba(0, 0, 0, 0.65), inset 0 1px 0 rgba(255, 255, 255, 0.22)',
              }}
            >
              {/* Travelling specular highlight along top bezel edge */}
              <div
                style={{
                  position: 'absolute',
                  top: 0,
                  left: 0,
                  right: 0,
                  height: 2,
                  background: `linear-gradient(90deg, transparent ${rimGlintX - 22}%, rgba(255, 255, 255, 0.65) ${rimGlintX}%, transparent ${rimGlintX + 22}%)`,
                  opacity: activeSweepOpacity,
                  pointerEvents: 'none',
                  zIndex: 4,
                }}
              />

              {/* Authentic RollClip WPF Screenshot */}
              <div
                style={{
                  position: 'relative',
                  width: windowWidth,
                  height: windowHeight,
                  borderRadius: isVertical ? 16 : 14,
                  overflow: 'hidden',
                  border: `1px solid ${THEME.glassBorder}`,
                  backgroundColor: '#040406',
                }}
              >
                <Img
                  src={staticFile(PROMO_COPY.uiReveal.screenshotPath)}
                  style={{
                    width: '100%',
                    height: '100%',
                    objectFit: 'cover',
                    display: 'block',
                  }}
                />

                {/* Optical inner refraction overlay across screenshot glass */}
                <div
                  style={{
                    position: 'absolute',
                    inset: 0,
                    background:
                      'linear-gradient(180deg, rgba(255, 255, 255, 0.04) 0%, transparent 28%, transparent 82%, rgba(5, 5, 7, 0.35) 100%)',
                    pointerEvents: 'none',
                  }}
                />
              </div>
            </GlassSurface>
          </div>
        </div>

        {/* Floating Obsidian Glass Telemetry Pill */}
        <div
          style={{
            opacity: hudEnter,
            transform: `translate3d(0, ${hudY}px, 0)`,
          }}
        >
          <GlassSurface
            borderRadius={999}
            sweepProgress={secondarySweep}
            sweepOpacity={0.55}
            style={{
              padding: isVertical ? '16px 30px' : '12px 26px',
              display: 'flex',
              alignItems: 'center',
              gap: isVertical ? 22 : 20,
            }}
          >
            {/* Surgical Red REC indicator */}
            <div
              style={{
                display: 'flex',
                alignItems: 'center',
                gap: 9,
              }}
            >
              <span
                style={{
                  width: 9,
                  height: 9,
                  borderRadius: '50%',
                  backgroundColor: THEME.accentRed,
                  opacity: recPulse,
                  boxShadow: `0 0 12px ${THEME.accentRed}`,
                }}
              />
              <span
                style={{
                  fontFamily: THEME.fontFamily,
                  fontSize: isVertical ? 18 : 16,
                  fontWeight: 700,
                  letterSpacing: '0.08em',
                  color: THEME.textPrimary,
                }}
              >
                {PROMO_COPY.uiReveal.liveBadge}
              </span>
            </div>

            <div
              style={{
                width: 1,
                height: 18,
                backgroundColor: THEME.glassBorder,
              }}
            />

            {/* Sculpted F8 Keycap */}
            <div
              style={{
                display: 'flex',
                alignItems: 'center',
                gap: 10,
              }}
            >
              <span
                style={{
                  fontFamily: THEME.fontFamily,
                  fontSize: isVertical ? 17 : 15,
                  fontWeight: 700,
                  color: THEME.textPrimary,
                  backgroundColor: 'rgba(255, 255, 255, 0.08)',
                  border: `1px solid ${THEME.glassBorderActive}`,
                  borderRadius: 8,
                  padding: '4px 11px',
                  letterSpacing: '0.02em',
                }}
              >
                {PROMO_COPY.uiReveal.hotkey}
              </span>
              <span
                style={{
                  fontFamily: THEME.fontFamily,
                  fontSize: isVertical ? 18 : 16,
                  fontWeight: 500,
                  color: THEME.textSecondary,
                }}
              >
                {PROMO_COPY.uiReveal.specs.join('  ·  ')}
              </span>
            </div>
          </GlassSurface>
        </div>
      </div>
    </AbsoluteFill>
  );
};
