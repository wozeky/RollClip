---
name: rollclip-sound-design
description: Score or check RollClip promos with original music, UI clicks, glass accents, transition sounds, beat sync, loudness and FFmpeg audio verification.
---

# RollClip sound edit

Work from picture timing. Keep the cue list beside the score. Write down cue name, frame, duration, gain, source and usage rights. Keep supplied reference music private unless the owner has cleared its distribution. Default to original synthesis or cleared assets for shared renders.

1. Choose a fixed seed for noise and save 48 kHz stereo music and effects separately when practical. Schedule each transient at `round(frame * 48000 / fps)` samples from the start. At 60 fps this is 800 samples per frame. Trim leading silence in source sounds before positioning them.
2. Start with this cue palette and leave space between hits.

| Cue | Starting sound | Alignment |
| --- | --- | --- |
| Glass edge | Two short sine partials at 880 and 1,790 Hz with 3 ms attack and 190 ms decay | Brightest turn of the rim |
| F8 press | 12 ms filtered noise over a 55 ms low knock | Deepest key position |
| Clip saved | Short ascending pair, 660 then 990 Hz, 90 ms apart | First readable saved state |
| Panel sweep | Band-limited noise with a smooth gain envelope | Start early enough to peak just before the cut |

3. Give the music a brief 2–4 dB dip around the save cue. Leave room for the closing chord and trim the tail with a short fade. Check the mono fold-down for phase cancellation.
4. Decode the final MP4. Aim near −14 LUFS integrated and leave at least 1 dB of true-peak headroom as a working mix target. Check measurements again after AAC encoding. Adjust the relevant stem if a cue masks another sound.

```bash
ffprobe -v error -select_streams a:0 -show_entries stream=codec_name,sample_rate,channels,duration,start_time promo.mp4
ffmpeg -hide_banner -nostats -i promo.mp4 -map 0:a:0 -af ebur128=peak=true -f null -
ffmpeg -v error -i promo.mp4 -map 0:a:0 -ac 1 -ar 48000 -y mono-review.wav
```

Compare audio and picture start times, durations and the F8 transient against the cue list. Listen on a phone speaker and headphones if available. Report any checks that could only be measured, including missing audio or a shifted onset. See [source review](../../../promo-video/SKILLS-CRAFT.md).
