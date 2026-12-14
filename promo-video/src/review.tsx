import '@fontsource/inter/600.css';
import React from 'react';
import { Composition, registerRoot } from 'remotion';
import { GlassReview } from './GlassReview';

const ReviewRoot: React.FC = () => (
  <Composition
    id="GlassReview"
    component={GlassReview}
    durationInFrames={1320}
    fps={60}
    width={1080}
    height={1920}
    defaultProps={{ master: false, guides: true }}
  />
);

registerRoot(ReviewRoot);
