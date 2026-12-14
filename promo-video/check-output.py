"""Test rendered media against the phone preset before allowing an upload."""
import argparse
import json
import subprocess
from fractions import Fraction
from pathlib import Path

# Width, height, fps, duration in seconds, required audio
PRESETS = {
    "Glass-preview": (432, 768, 30, 22, True),
    "Glass-master": (1080, 1920, 60, 22, True),
    "RollClipVertical": (1080, 1920, 60, 15, False),
    "RollClipLandscape": (1920, 1080, 60, 15, False),
}


def check_output(path, preset):
    width, height, fps, seconds, sound = PRESETS[preset]
    streams = json.loads(subprocess.check_output([
        "ffprobe", "-v", "error", "-count_frames", "-show_streams", "-of", "json",
        str(path.resolve(strict=True)),
    ]))["streams"]
    video, = [s for s in streams if s["codec_type"] == "video"]
    if (video["codec_name"], video["pix_fmt"]) != ("h264", "yuv420p"):
        raise SystemExit(f"{path} must use H.264 / yuv420p")
    if (video["width"], video["height"]) != (width, height):
        raise SystemExit(f"{path} must be {width}×{height}")
    if (Fraction(video["avg_frame_rate"]) != fps
            or int(video["nb_read_frames"]) != fps * seconds
            or abs(float(video["duration"]) - seconds) > 1 / fps):
        raise SystemExit(f"{path} must contain {fps * seconds} frames at {fps} fps")
    if sound:
        audio = [s for s in streams if s["codec_type"] == "audio"]
        if (len(audio) != 1 or audio[0]["codec_name"] != "aac"
                or audio[0]["channels"] != 2 or audio[0]["sample_rate"] != "48000"
                or abs(float(audio[0]["duration"]) - seconds) > 0.05):
            raise SystemExit(f"{path} needs a full-length stereo AAC track at 48 kHz")
    print(f"{path.name} · {width}×{height} · {fps} fps · {seconds} s · H.264")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("preset", choices=PRESETS)
    parser.add_argument("path", type=Path)
    args = parser.parse_args()
    check_output(args.path, args.preset)
