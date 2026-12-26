import React from 'react';
import { AbsoluteFill, OffthreadVideo, staticFile, useCurrentFrame, useVideoConfig } from 'remotion';

// Absolute 60 Hz cut marks. The quick proof and master share one timebase.
const marks = [
  [0, 'Launcher'], [48, 'Replay length'], [88, 'Preferences'], [128, 'Transport'],
  [166, 'Logo'], [248, 'Release'], [330, 'Home'], [370, 'Macro'],
  [410, 'Race'], [467, 'F8'], [490, 'Saved'], [530, 'Covers'], [596, 'Library'], [652, 'Trim'],
  [732, 'Quality'], [812, 'Encoder'], [892, 'Audio'], [974, 'Capture'],
  [1014, 'Trim'], [1054, 'Share'], [1094, 'Assembly'], [1214, 'End card'], [1306, 'Loop'],
] as const;

type ReviewProps = { master: boolean; guides: boolean };

export const GlassReview: React.FC<ReviewProps> = ({ master, guides }) => {
  const frame = useCurrentFrame();
  const { fps, durationInFrames } = useVideoConfig();
  const sourceFrame = Math.round((frame * 60) / fps);
  const [start, label] = marks.filter(([at]) => at <= sourceFrame).slice(-1)[0];
  return (
    <AbsoluteFill style={{ backgroundColor: '#131214' }}>
      <OffthreadVideo src={staticFile(master ? 'RollClip-Glass.mp4' : 'preview.mp4')} />
      {guides && (
        <AbsoluteFill style={{ font: '600 32px Inter', color: 'white' }}>
          <div style={{ position: 'absolute', inset: '10% 5%', border: '2px dashed #fffa' }} />
          <div style={{ padding: 32, background: '#14131be6', display: 'flex', justifyContent: 'space-between' }}>
            <span>{label} · +{sourceFrame - start}f</span>
            <span>{(frame / fps).toFixed(3)} s · {sourceFrame}f</span>
          </div>
          <div style={{ marginTop: 'auto', height: 10, background: '#ffffff33' }}>
            <div style={{ height: '100%', width: ((frame + 1) / durationInFrames) * 1080, background: '#76ffef' }} />
          </div>
        </AbsoluteFill>
      )}
    </AbsoluteFill>
  );
};
