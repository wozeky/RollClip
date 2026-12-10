import React from 'react';
import { AbsoluteFill, Sequence } from 'remotion';
import { ObsidianStage } from './components/ObsidianStage';
import { SCENE_TIMING, VideoOrientation } from './config';
import { FeaturesScene } from './scenes/FeaturesScene';
import { HookScene } from './scenes/HookScene';
import { OutroScene } from './scenes/OutroScene';
import { UiRevealScene } from './scenes/UiRevealScene';
import { WorkflowScene } from './scenes/WorkflowScene';

export type PromoVideoProps = {
  readonly orientation: VideoOrientation;
};

export const PromoVideo: React.FC<PromoVideoProps> = ({ orientation }) => {
  const isVertical = orientation === 'vertical';

  return (
    <AbsoluteFill>
      <ObsidianStage isVertical={isVertical} />

      <Sequence
        from={SCENE_TIMING.hook.from}
        durationInFrames={SCENE_TIMING.hook.durationInFrames}
        name="01-Hook"
      >
        <HookScene isVertical={isVertical} />
      </Sequence>

      <Sequence
        from={SCENE_TIMING.uiReveal.from}
        durationInFrames={SCENE_TIMING.uiReveal.durationInFrames}
        name="02-UI-Reveal-F8"
      >
        <UiRevealScene isVertical={isVertical} />
      </Sequence>

      <Sequence
        from={SCENE_TIMING.workflow.from}
        durationInFrames={SCENE_TIMING.workflow.durationInFrames}
        name="03-Library-Editor-Flow"
      >
        <WorkflowScene isVertical={isVertical} />
      </Sequence>

      <Sequence
        from={SCENE_TIMING.features.from}
        durationInFrames={SCENE_TIMING.features.durationInFrames}
        name="04-Features"
      >
        <FeaturesScene isVertical={isVertical} />
      </Sequence>

      <Sequence
        from={SCENE_TIMING.outro.from}
        durationInFrames={SCENE_TIMING.outro.durationInFrames}
        name="05-Outro"
      >
        <OutroScene isVertical={isVertical} />
      </Sequence>
    </AbsoluteFill>
  );
};
