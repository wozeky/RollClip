import React from 'react';
import { Composition } from 'remotion';
import { VIDEO_CONFIG } from './config';
import { PromoVideo } from './PromoVideo';

export const RemotionRoot: React.FC = () => {
  const { vertical, landscape } = VIDEO_CONFIG.formats;

  return (
    <>
      <Composition
        id={vertical.id}
        component={PromoVideo}
        durationInFrames={VIDEO_CONFIG.durationInFrames}
        fps={VIDEO_CONFIG.fps}
        width={vertical.width}
        height={vertical.height}
        defaultProps={{ orientation: vertical.orientation }}
      />
      <Composition
        id={landscape.id}
        component={PromoVideo}
        durationInFrames={VIDEO_CONFIG.durationInFrames}
        fps={VIDEO_CONFIG.fps}
        width={landscape.width}
        height={landscape.height}
        defaultProps={{ orientation: landscape.orientation }}
      />
    </>
  );
};
