export type VideoOrientation = 'vertical' | 'landscape';

export interface CompositionFormat {
  readonly id: 'RollClipVertical' | 'RollClipLandscape';
  readonly width: number;
  readonly height: number;
  readonly orientation: VideoOrientation;
}

export interface FeatureItem {
  readonly id: 'discord' | 'native' | 'local';
  readonly title: string;
  readonly subtitle: string;
}

export const VIDEO_CONFIG = {
  fps: 60,
  durationInFrames: 900,
  formats: {
    vertical: {
      id: 'RollClipVertical',
      width: 1080,
      height: 1920,
      orientation: 'vertical',
    },
    landscape: {
      id: 'RollClipLandscape',
      width: 1920,
      height: 1080,
      orientation: 'landscape',
    },
  },
} as const satisfies {
  readonly fps: number;
  readonly durationInFrames: number;
  readonly formats: Record<VideoOrientation, CompositionFormat>;
};

export const SCENE_TIMING = {
  hook: {
    from: 0,
    durationInFrames: 192,
  },
  uiReveal: {
    from: 174,
    durationInFrames: 318,
  },
  features: {
    from: 474,
    durationInFrames: 258,
  },
  outro: {
    from: 714,
    durationInFrames: 186,
  },
} as const;

export const THEME = {
  bg: '#050507',
  surface: 'rgba(13, 14, 19, 0.76)',
  surfaceElevated: 'rgba(19, 20, 27, 0.86)',
  glassBorder: 'rgba(255, 255, 255, 0.08)',
  glassBorderActive: 'rgba(255, 255, 255, 0.16)',
  glassTopHighlight: 'rgba(255, 255, 255, 0.14)',
  textPrimary: '#FFFFFF',
  textSecondary: 'rgba(255, 255, 255, 0.60)',
  textMuted: 'rgba(255, 255, 255, 0.36)',
  accentRed: '#FF2D2D',
  accentRedGlow: 'rgba(255, 45, 45, 0.28)',
  fontFamily:
    "'Inter', -apple-system, BlinkMacSystemFont, 'Segoe UI', system-ui, sans-serif",
} as const;

export const SPRING_PRESETS = {
  snappy: {
    damping: 18,
    stiffness: 220,
    mass: 0.78,
  },
  cinematic: {
    damping: 22,
    stiffness: 115,
    mass: 1.05,
  },
  authoritative: {
    damping: 20,
    stiffness: 145,
    mass: 0.95,
  },
} as const;

export const PROMO_COPY = {
  hook: {
    lines: ['No bloat', 'No accounts', 'No paywalls'] as readonly string[],
  },
  uiReveal: {
    screenshotPath: 'screenshots/home.png',
    brandLabel: 'RollClip',
    liveBadge: 'REC',
    hotkey: 'F8',
    caption: 'Instant Replay for Windows 11',
    specs: ['1080p60', '60s Buffer', '< 19 MB'] as readonly string[],
  },
  features: {
    items: [
      {
        id: 'discord',
        title: '1-Click < 19 MB Discord',
        subtitle: 'Auto-sized MP4 straight to clipboard',
      },
      {
        id: 'native',
        title: 'Native WPF · Liquid Glass',
        subtitle: 'Hardware NVENC, AMF & QSV — zero Electron',
      },
      {
        id: 'local',
        title: '100% Local & Open Source',
        subtitle: 'GPL-3.0 licensed · Your clips stay on disk',
      },
    ] as readonly FeatureItem[],
  },
  outro: {
    brandName: 'RollClip',
    tagline: 'Clip. Trim. Paste to Discord.',
    repoUrl: 'github.com/wozeky/RollClip',
  },
} as const;
