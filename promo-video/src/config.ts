export type VideoOrientation = 'vertical' | 'landscape';

export interface CompositionFormat {
  readonly id: 'RollClipVertical' | 'RollClipLandscape';
  readonly width: number;
  readonly height: number;
  readonly orientation: VideoOrientation;
}

export interface FeatureItem {
  readonly id: 'gpu' | 'audio' | 'local';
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

// Fast-paced 5-beat launch cadence (900 frames / 15.0s @ 60 FPS)
export const SCENE_TIMING = {
  hook: {
    from: 0,
    durationInFrames: 146,
  },
  uiReveal: {
    from: 132,
    durationInFrames: 234,
  },
  workflow: {
    from: 352,
    durationInFrames: 204,
  },
  features: {
    from: 542,
    durationInFrames: 202,
  },
  outro: {
    from: 730,
    durationInFrames: 170,
  },
} as const;

export const THEME = {
  bg: '#050507',
  surface: 'rgba(13, 14, 19, 0.78)',
  surfaceElevated: 'rgba(19, 20, 27, 0.88)',
  glassBorder: 'rgba(255, 255, 255, 0.08)',
  glassBorderActive: 'rgba(255, 255, 255, 0.18)',
  glassTopHighlight: 'rgba(255, 255, 255, 0.16)',
  textPrimary: '#FFFFFF',
  textSecondary: 'rgba(255, 255, 255, 0.62)',
  textMuted: 'rgba(255, 255, 255, 0.38)',
  accentRed: '#FF2D2D',
  accentRedGlow: 'rgba(255, 45, 45, 0.32)',
  fontFamily:
    "'Inter', -apple-system, BlinkMacSystemFont, 'Segoe UI', system-ui, sans-serif",
} as const;

export const SPRING_PRESETS = {
  punch: {
    damping: 16,
    stiffness: 290,
    mass: 0.7,
  },
  snappy: {
    damping: 18,
    stiffness: 240,
    mass: 0.76,
  },
  cinematic: {
    damping: 22,
    stiffness: 130,
    mass: 1.0,
  },
  authoritative: {
    damping: 19,
    stiffness: 165,
    mass: 0.92,
  },
} as const;

export const PROMO_COPY = {
  hook: {
    eyebrow: 'WINDOWS 11 · NATIVE',
    lines: ['No bloat', 'No accounts', 'No paywalls'] as readonly string[],
  },
  uiReveal: {
    screenshotPath: 'screenshots/home.png',
    brandLabel: 'RollClip',
    caption: 'Native 1080p60 Instant Replay for Windows 11',
    liveBadge: 'REC',
    savedBadge: 'SAVED',
    hotkey: 'F8',
    specs: ['1080p60 GPU', '15–180s Buffer', 'Zero Electron'] as readonly string[],
    savedSpecs: ['Instant Replay Saved', 'Local MP4'] as readonly string[],
  },
  workflow: {
    libraryPath: 'screenshots/library.png',
    editorPath: 'screenshots/editor.png',
    libraryStep: '01 · CLIP LIBRARY',
    libraryHeadline: 'Search, filter & preview instantly.',
    editorStep: '02 · BUILT-IN EDITOR',
    editorHeadline: 'Trim, bookmark & share anywhere.',
    shortcutBadge: 'Ctrl+V',
    shortcutText: 'Frame-accurate trim · Instant paste',
  },
  features: {
    items: [
      {
        id: 'gpu',
        title: '1080p60 GPU Instant Replay',
        subtitle: 'NVENC, AMF & QSV · Zero OBS, zero Electron',
      },
      {
        id: 'audio',
        title: 'Per-Game Audio Isolation',
        subtitle: 'WASAPI game loopback + separate mic track',
      },
      {
        id: 'local',
        title: '100% Local & Open Source',
        subtitle: 'GNU GPLv3 · Auto-profiles & Drive backup',
      },
    ] as readonly FeatureItem[],
  },
  outro: {
    brandName: 'RollClip',
    tagline: 'Built natively for Windows 11.',
    repoUrl: 'github.com/wozeky/RollClip',
    metaFooter: 'FREE · OPEN SOURCE · GNU GPLv3',
  },
} as const;
