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

const F8_TRIGGER_FRAME = 108;

export const UiRevealScene: React.FC<UiRevealSceneProps> = ({ isVertical }) => {
  const frame = useCurrentFrame();
  const { fps } = useVideoConfig();
  const totalFrames = SCENE_TIMING.uiReveal.durationInFrames;

  const enter = spring({
    frame,
    fps,
    config: SPRING_PRESETS.snappy,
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

  // Continuous 3D camera sweep + smooth zoom across the home window
  const driftProgress = interpolate(frame, [0, totalFrames], [0, 1], {
    extrapolateLeft: 'clamp',
    extrapolateRight: 'clamp',
    easing: Easing.inOut(Easing.sin),
  });

  const entryRotateX = interpolate(enter, [0, 1], [16, 0]);
  const entryRotateY = interpolate(enter, [0, 1], [-12, 0]);
  const entryY = interpolate(enter, [0, 1], [74, 0]);

  const orbitRotateX = interpolate(driftProgress, [0, 1], [5.4, 1.2]);
  const orbitRotateY = interpolate(driftProgress, [0, 1], [-5.5, 4.5]);
  const smoothZoom = interpolate(driftProgress, [0, 1], [0.95, isVertical ? 1.03 : 1.06]);

  // Tactile F8 press impulse at F8_TRIGGER_FRAME
  const isSaved = frame >= F8_TRIGGER_FRAME;
  const pressScale = interpolate(
    frame,
    [F8_TRIGGER_FRAME - 4, F8_TRIGGER_FRAME + 2, F8_TRIGGER_FRAME + 12],
    [1, 0.88, 1],
    { extrapolateLeft: 'clamp', extrapolateRight: 'clamp' },
  );
  const saveFlashOpacity = interpolate(
    frame,
    [F8_TRIGGER_FRAME, F8_TRIGGER_FRAME + 6, F8_TRIGGER_FRAME + 28],
    [0, 0.22, 0],
    { extrapolateLeft: 'clamp', extrapolateRight: 'clamp' },
  );

  const exitScale = interpolate(exitProgress, [0, 1], [1, 0.93]);
  const exitY = interpolate(exitProgress, [0, 1], [0, -32]);
  const sceneOpacity =
    interpolate(enter, [0, 0.3], [0, 1], { extrapolateRight: 'clamp' }) *
    interpolate(exitProgress, [0, 1], [1, 0]);

  // Dual specular refraction sweeps synced with reveal + F8 clip capture
  const primarySweep = interpolate(frame, [26, F8_TRIGGER_FRAME - 2], [-0.35, 1.35], {
    extrapolateLeft: 'clamp',
    extrapolateRight: 'clamp',
    easing: Easing.inOut(Easing.quad),
  });
  const saveSweep = interpolate(frame, [F8_TRIGGER_FRAME, F8_TRIGGER_FRAME + 78], [-0.35, 1.35], {
    extrapolateLeft: 'clamp',
    extrapolateRight: 'clamp',
    easing: Easing.inOut(Easing.quad),
  });
  const activeSweep = frame < F8_TRIGGER_FRAME ? primarySweep : saveSweep;
  const sweepActive = activeSweep > -0.34 && activeSweep < 1.34;
  const activeSweepOpacity = sweepActive ? (frame < F8_TRIGGER_FRAME ? 0.92 : 1) : 0;
  const rimGlintX = interpolate(activeSweep, [-0.35, 1.35], [-24, 124]);

  const recPulse = 0.55 + 0.45 * Math.sin((frame / 22) * Math.PI);

  const hudEnter = spring({
    frame: Math.max(0, frame - 18),
    fps,
    config: SPRING_PRESETS.snappy,
  });
  const hudY = interpolate(hudEnter, [0, 1], [24, 0]);

  const windowWidth = isVertical ? 908 : 1000;
  const windowHeight = Math.round(windowWidth * 0.75);

  return (
    <AbsoluteFill
      style={{
        justifyContent: 'center',
        alignItems: 'center',
        opacity: sceneOpacity,
      }}
    >
      {/* Focused obsidian overhead halo */}
      <div
        style={{
          position: 'absolute',
          width: isVertical ? 900 : 1180,
          height: isVertical ? 680 : 620,
          borderRadius: '50%',
          background:
            'radial-gradient(circle, rgba(255, 255, 255, 0.09) 0%, rgba(255, 255, 255, 0.02) 45%, transparent 72%)',
          transform: `scale(${smoothZoom})`,
          pointerEvents: 'none',
        }}
      />

      <div
        style={{
          display: 'flex',
          flexDirection: 'column',
          alignItems: 'center',
          gap: isVertical ? 40 : 26,
          transform: `translate3d(0, ${exitY}px, 0) scale(${exitScale})`,
        }}
      >
        {/* Vertical top title anchor inside Reels/Shorts safe zone */}
        {isVertical && (
          <div
            style={{
              display: 'flex',
              flexDirection: 'column',
              alignItems: 'center',
              gap: 10,
              opacity: hudEnter,
              transform: `translate3d(0, ${interpolate(hudEnter, [0, 1], [-16, 0])}px, 0)`,
            }}
          >
            <div
              style={{
                display: 'flex',
                alignItems: 'baseline',
                gap: 6,
                fontFamily: THEME.fontFamily,
                fontSize: 44,
                fontWeight: 800,
                letterSpacing: '-0.04em',
                color: THEME.textPrimary,
              }}
            >
              <span>{PROMO_COPY.uiReveal.brandLabel}</span>
              <span
                style={{
                  width: 10,
                  height: 10,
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

        {/* 3D Perspective Obsidian Liquid Glass Window */}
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
                  'linear-gradient(160deg, rgba(255, 255, 255, 0.07) 0%, rgba(12, 13, 18, 0.88) 38%, rgba(8, 8, 12, 0.94) 100%)',
                boxShadow:
                  '0 45px 120px rgba(0, 0, 0, 0.85), 0 8px 30px rgba(0, 0, 0, 0.65), inset 0 1px 0 rgba(255, 255, 255, 0.24)',
              }}
            >
              <div
                style={{
                  position: 'absolute',
                  top: 0,
                  left: 0,
                  right: 0,
                  height: 2,
                  background: `linear-gradient(90deg, transparent ${rimGlintX - 22}%, rgba(255, 255, 255, 0.72) ${rimGlintX}%, transparent ${rimGlintX + 22}%)`,
                  opacity: activeSweepOpacity,
                  pointerEvents: 'none',
                  zIndex: 4,
                }}
              />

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

                {/* Subtle F8 shutter capture glint */}
                {saveFlashOpacity > 0.001 && (
                  <div
                    style={{
                      position: 'absolute',
                      inset: 0,
                      background:
                        'radial-gradient(circle at 50% 50%, rgba(255, 255, 255, 0.75) 0%, transparent 72%)',
                      opacity: saveFlashOpacity,
                      pointerEvents: 'none',
                    }}
                  />
                )}
              </div>
            </GlassSurface>
          </div>
        </div>

        {/* Interactive Tactile F8 Telemetry Pill */}
        <div
          style={{
            opacity: hudEnter,
            transform: `translate3d(0, ${hudY}px, 0)`,
          }}
        >
          <GlassSurface
            borderRadius={999}
            sweepProgress={saveSweep}
            sweepOpacity={0.85}
            active={isSaved}
            style={{
              padding: isVertical ? '16px 32px' : '12px 26px',
              display: 'flex',
              alignItems: 'center',
              gap: isVertical ? 22 : 20,
            }}
          >
            <div style={{ display: 'flex', alignItems: 'center', gap: 9 }}>
              <span
                style={{
                  width: 9,
                  height: 9,
                  borderRadius: '50%',
                  backgroundColor: THEME.accentRed,
                  opacity: isSaved ? 1 : recPulse,
                  boxShadow: `0 0 14px ${THEME.accentRed}`,
                }}
              />
              <span
                style={{
                  fontFamily: THEME.fontFamily,
                  fontSize: isVertical ? 18 : 16,
                  fontWeight: 700,
                  letterSpacing: '0.09em',
                  color: THEME.textPrimary,
                }}
              >
                {isSaved ? PROMO_COPY.uiReveal.savedBadge : PROMO_COPY.uiReveal.liveBadge}
              </span>
            </div>

            <div
              style={{
                width: 1,
                height: 18,
                backgroundColor: THEME.glassBorder,
              }}
            />

            <div style={{ display: 'flex', alignItems: 'center', gap: 12 }}>
              <span
                style={{
                  fontFamily: THEME.fontFamily,
                  fontSize: isVertical ? 18 : 16,
                  fontWeight: 800,
                  color: isSaved ? '#07080B' : THEME.textPrimary,
                  backgroundColor: isSaved ? '#FFFFFF' : 'rgba(255, 255, 255, 0.08)',
                  border: `1px solid ${isSaved ? '#FFFFFF' : THEME.glassBorderActive}`,
                  borderRadius: 9,
                  padding: '4px 12px',
                  letterSpacing: '0.02em',
                  transform: `scale(${pressScale})`,
                  display: 'inline-block',
                }}
              >
                {PROMO_COPY.uiReveal.hotkey}
              </span>
              <span
                style={{
                  fontFamily: THEME.fontFamily,
                  fontSize: isVertical ? 19 : 16,
                  fontWeight: 500,
                  color: isSaved ? THEME.textPrimary : THEME.textSecondary,
                }}
              >
                {(isSaved ? PROMO_COPY.uiReveal.savedSpecs : PROMO_COPY.uiReveal.specs).join('  ·  ')}
              </span>
            </div>
          </GlassSurface>
        </div>
      </div>
    </AbsoluteFill>
  );
};
