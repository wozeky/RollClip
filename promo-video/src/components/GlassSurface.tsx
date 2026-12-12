import React from 'react';
import { THEME } from '../config';

interface GlassSurfaceProps {
  readonly children: React.ReactNode;
  readonly borderRadius?: number;
  readonly sweepProgress?: number;
  readonly sweepOpacity?: number;
  readonly active?: boolean;
  readonly style?: React.CSSProperties;
}

/**
 * Obsidian Liquid Glass panel with hairline border, inner top specular edge,
 * and an animated diagonal light refraction sweep controlled by `sweepProgress` (-0.4..1.4).
 */
export const GlassSurface: React.FC<GlassSurfaceProps> = ({
  children,
  borderRadius = 24,
  sweepProgress = -1,
  sweepOpacity = 1,
  active = false,
  style,
}) => {
  const sweepPercent = sweepProgress * 100;
  const showSweep = sweepProgress > -0.34 && sweepProgress < 1.34 && sweepOpacity > 0.001;

  return (
    <div
      style={{
        position: 'relative',
        borderRadius,
        backgroundColor: active ? THEME.surfaceElevated : THEME.surface,
        border: `1px solid ${active ? THEME.glassBorderActive : THEME.glassBorder}`,
        boxShadow:
          '0 28px 80px rgba(0, 0, 0, 0.72), 0 2px 12px rgba(0, 0, 0, 0.5), inset 0 1px 0 rgba(255, 255, 255, 0.12), inset 0 -1px 0 rgba(255, 255, 255, 0.03)',
        overflow: 'hidden',
        ...style,
      }}
    >
      {/* Soft top-edge glass curvature sheen */}
      <div
        style={{
          position: 'absolute',
          top: 0,
          left: 0,
          right: 0,
          height: '42%',
          background:
            'linear-gradient(180deg, rgba(255, 255, 255, 0.055) 0%, rgba(255, 255, 255, 0.012) 45%, transparent 100%)',
          pointerEvents: 'none',
        }}
      />

      {children}

      {/* Specular diagonal light refraction sweep */}
      {showSweep && (
        <div
          style={{
            position: 'absolute',
            inset: 0,
            background: `linear-gradient(114deg, transparent ${(sweepPercent - 24).toFixed(1)}%, rgba(255, 255, 255, ${(0.035 * sweepOpacity).toFixed(4)}) ${(sweepPercent - 10).toFixed(1)}%, rgba(255, 255, 255, ${(0.18 * sweepOpacity).toFixed(4)}) ${sweepPercent.toFixed(1)}%, rgba(255, 255, 255, ${(0.035 * sweepOpacity).toFixed(4)}) ${(sweepPercent + 10).toFixed(1)}%, transparent ${(sweepPercent + 24).toFixed(1)}%)`,
            pointerEvents: 'none',
          }}
        />
      )}
    </div>
  );
};
