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

interface WorkflowSceneProps {
  readonly isVertical: boolean;
}

const SWAP_FRAME = 96;

/**
 * Beat 3 (5.9s - 9.3s): Fast-paced 2-screen product showcase gliding from the
 * Clip Library into the built-in Clip Editor with 3D perspective depth.
 */
export const WorkflowScene: React.FC<WorkflowSceneProps> = ({ isVertical }) => {
  const frame = useCurrentFrame();
  const { fps } = useVideoConfig();
  const totalFrames = SCENE_TIMING.workflow.durationInFrames;

  const enter = spring({
    frame,
    fps,
    config: SPRING_PRESETS.snappy,
  });

  const swap = spring({
    frame: Math.max(0, frame - SWAP_FRAME),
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

  const sceneOpacity =
    interpolate(enter, [0, 0.3], [0, 1], { extrapolateRight: 'clamp' }) *
    interpolate(exitProgress, [0, 1], [1, 0]);
  const exitY = interpolate(exitProgress, [0, 1], [0, -28]);

  const showEditor = frame >= SWAP_FRAME;

  // Library card glides out left-back as Editor card snaps forward
  const libraryX = interpolate(swap, [0, 1], [0, isVertical ? -120 : -220]);
  const libraryScale = interpolate(swap, [0, 1], [1, 0.88]);
  const libraryOpacity = interpolate(swap, [0, 0.75], [1, 0], { extrapolateRight: 'clamp' });
  const libraryRotateY = interpolate(swap, [0, 1], [-3.5, -14]);

  const editorX = interpolate(swap, [0, 1], [isVertical ? 140 : 240, 0]);
  const editorScale = interpolate(swap, [0, 1], [0.9, 1.03]);
  const editorOpacity = interpolate(swap, [0, 0.45], [0, 1], { extrapolateRight: 'clamp' });
  const editorRotateY = interpolate(swap, [0, 1], [14, 3.2]);

  const sweepA = interpolate(frame, [16, 86], [-0.35, 1.35], {
    extrapolateLeft: 'clamp',
    extrapolateRight: 'clamp',
    easing: Easing.inOut(Easing.quad),
  });
  const sweepB = interpolate(frame, [SWAP_FRAME + 10, SWAP_FRAME + 88], [-0.35, 1.35], {
    extrapolateLeft: 'clamp',
    extrapolateRight: 'clamp',
    easing: Easing.inOut(Easing.quad),
  });

  const cardWidth = isVertical ? 908 : 920;
  const cardHeight = Math.round(cardWidth * 0.75);

  const libraryHeaderOpacity = interpolate(swap, [0, 0.35], [1, 0], { extrapolateRight: 'clamp' });
  const editorHeaderOpacity = interpolate(swap, [0.25, 0.75], [0, 1], {
    extrapolateLeft: 'clamp',
    extrapolateRight: 'clamp',
  });
  const headerOpacity = showEditor ? editorHeaderOpacity : libraryHeaderOpacity;
  const headerShiftY = showEditor
    ? interpolate(swap, [0.25, 0.75], [10, 0], { extrapolateLeft: 'clamp', extrapolateRight: 'clamp' })
    : interpolate(swap, [0, 0.35], [0, -10], { extrapolateLeft: 'clamp', extrapolateRight: 'clamp' });

  const stepLabel = showEditor
    ? PROMO_COPY.workflow.editorStep
    : PROMO_COPY.workflow.libraryStep;
  const headline = showEditor
    ? PROMO_COPY.workflow.editorHeadline
    : PROMO_COPY.workflow.libraryHeadline;

  return (
    <AbsoluteFill
      style={{
        justifyContent: 'center',
        alignItems: 'center',
        opacity: sceneOpacity,
      }}
    >
      <div
        style={{
          display: 'flex',
          flexDirection: 'column',
          alignItems: 'center',
          gap: isVertical ? 36 : 20,
          transform: `translate3d(0, ${exitY}px, 0)`,
        }}
      >
        {/* Dynamic Step Header */}
        <div
          style={{
            display: 'flex',
            flexDirection: 'column',
            alignItems: 'center',
            gap: 10,
            opacity: headerOpacity,
            transform: `translate3d(0, ${headerShiftY}px, 0)`,
          }}
        >
          <div
            style={{
              display: 'inline-flex',
              alignItems: 'center',
              gap: 10,
              padding: '6px 16px',
              borderRadius: 999,
              backgroundColor: 'rgba(255, 255, 255, 0.045)',
              border: `1px solid ${THEME.glassBorder}`,
            }}
          >
            <span
              style={{
                width: 7,
                height: 7,
                borderRadius: '50%',
                backgroundColor: THEME.accentRed,
              }}
            />
            <span
              style={{
                fontFamily: THEME.fontFamily,
                fontSize: isVertical ? 18 : 16,
                fontWeight: 700,
                letterSpacing: '0.12em',
                color: THEME.textPrimary,
              }}
            >
              {stepLabel}
            </span>
          </div>

          <div
            style={{
              fontFamily: THEME.fontFamily,
              fontSize: isVertical ? 48 : 40,
              fontWeight: 700,
              letterSpacing: '-0.035em',
              color: THEME.textPrimary,
              textAlign: 'center',
            }}
          >
            {headline}
          </div>
        </div>

        {/* Layered 3D Glass Stage (Library -> Editor) */}
        <div
          style={{
            position: 'relative',
            width: cardWidth + 28,
            height: cardHeight + 28,
            perspective: 1800,
            perspectiveOrigin: '50% 50%',
          }}
        >
          {/* Card 1: Clip Library */}
          {libraryOpacity > 0.01 && (
            <div
              style={{
                position: 'absolute',
                inset: 0,
                display: 'flex',
                alignItems: 'center',
                justifyContent: 'center',
                opacity: libraryOpacity,
                transform: `translate3d(${libraryX}px, ${interpolate(enter, [0, 1], [48, 0])}px, 0) scale(${libraryScale}) rotateX(3deg) rotateY(${libraryRotateY}deg)`,
              }}
            >
              <GlassSurface
                borderRadius={24}
                sweepProgress={sweepA}
                sweepOpacity={0.9}
                active
                style={{
                  padding: 12,
                  background:
                    'linear-gradient(160deg, rgba(255, 255, 255, 0.065) 0%, rgba(12, 13, 18, 0.9) 40%, rgba(8, 8, 12, 0.95) 100%)',
                }}
              >
                <div
                  style={{
                    width: cardWidth,
                    height: cardHeight,
                    borderRadius: 14,
                    overflow: 'hidden',
                    border: `1px solid ${THEME.glassBorder}`,
                    backgroundColor: '#050507',
                  }}
                >
                  <Img
                    src={staticFile(PROMO_COPY.workflow.libraryPath)}
                    style={{
                      width: '100%',
                      height: '100%',
                      objectFit: 'contain',
                      display: 'block',
                    }}
                  />
                </div>
              </GlassSurface>
            </div>
          )}

          {/* Card 2: Clip Editor */}
          {editorOpacity > 0.01 && (
            <div
              style={{
                position: 'absolute',
                inset: 0,
                display: 'flex',
                alignItems: 'center',
                justifyContent: 'center',
                opacity: editorOpacity,
                transform: `translate3d(${editorX}px, 0, 0) scale(${editorScale}) rotateX(2.4deg) rotateY(${editorRotateY}deg)`,
              }}
            >
              <GlassSurface
                borderRadius={24}
                sweepProgress={sweepB}
                sweepOpacity={0.95}
                active
                style={{
                  padding: 12,
                  background:
                    'linear-gradient(160deg, rgba(255, 255, 255, 0.075) 0%, rgba(12, 13, 18, 0.92) 40%, rgba(8, 8, 12, 0.96) 100%)',
                }}
              >
                <div
                  style={{
                    width: cardWidth,
                    height: cardHeight,
                    borderRadius: 14,
                    overflow: 'hidden',
                    border: `1px solid ${THEME.glassBorder}`,
                    backgroundColor: '#050507',
                  }}
                >
                  <Img
                    src={staticFile(PROMO_COPY.workflow.editorPath)}
                    style={{
                      width: '100%',
                      height: '100%',
                      objectFit: 'contain',
                      display: 'block',
                    }}
                  />
                </div>
              </GlassSurface>
            </div>
          )}
        </div>

        {/* Bottom Shortcut Pill on Editor Beat */}
        <div
          style={{
            opacity: interpolate(swap, [0.35, 1], [0, 1], {
              extrapolateLeft: 'clamp',
              extrapolateRight: 'clamp',
            }),
            transform: `translate3d(0, ${interpolate(swap, [0.35, 1], [16, 0], {
              extrapolateLeft: 'clamp',
              extrapolateRight: 'clamp',
            })}px, 0)`,
          }}
        >
          <GlassSurface
            borderRadius={999}
            sweepProgress={sweepB}
            sweepOpacity={0.7}
            style={{
              padding: isVertical ? '13px 28px' : '10px 24px',
              display: 'flex',
              alignItems: 'center',
              gap: 12,
            }}
          >
            <span
              style={{
                fontFamily: THEME.fontFamily,
                fontSize: isVertical ? 17 : 15,
                fontWeight: 700,
                color: '#07080B',
                backgroundColor: '#FFFFFF',
                borderRadius: 8,
                padding: '3px 10px',
              }}
            >
              {PROMO_COPY.workflow.shortcutBadge}
            </span>
            <span
              style={{
                fontFamily: THEME.fontFamily,
                fontSize: isVertical ? 19 : 16,
                fontWeight: 500,
                color: THEME.textPrimary,
              }}
            >
              {PROMO_COPY.workflow.shortcutText}
            </span>
          </GlassSurface>
        </div>
      </div>
    </AbsoluteFill>
  );
};
