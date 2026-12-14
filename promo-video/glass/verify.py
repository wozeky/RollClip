"""Decode the entire output at low resolution and reject damaged or silent masters."""

from pathlib import Path
import subprocess as sp
import sys, json
import numpy as np


def check(file):
    streams = json.loads(
        sp.check_output(
            ["ffprobe", "-v", "error", "-show_streams", "-of", "json", file]
        )
    )["streams"]
    v, a = streams
    w, fps = (432, 30) if Path(file).name == "preview.mp4" else (1080, 60)
    if (
        v["codec_name"],
        v["width"],
        v["height"],
        v["r_frame_rate"],
        a["codec_name"],
        a["channels"],
        a["sample_rate"],
    ) != ("h264", w, w * 16 // 9, f"{fps}/1", "aac", 2, "48000"):
        raise ValueError("Unexpected delivery format")

    def decode(*args):
        return sp.check_output(
            ["ffmpeg", "-v", "error", "-xerror", "-i", file, *args, "-"]
        )

    frames = np.frombuffer(
        decode("-vf", "scale=90:160", "-pix_fmt", "gray", "-f", "rawvideo"), np.uint8
    ).reshape(-1, 160, 90)
    wave = np.frombuffer(decode("-f", "f32le"), np.float32)
    if len(frames) != 22 * fps or abs(len(wave) - 44 * 48000) > 2048:
        raise ValueError("Wrong duration")
    if np.std(wave) < 0.015 or np.max(np.abs(wave)) > 1:
        raise ValueError("Audio silent or over full scale")
    if frames.mean((1, 2)).min() < 5 or np.any(
        np.all(frames[1:] == frames[:-1], (1, 2))
    ):
        raise ValueError("Black or repeated frame")
    print("QC passed", file, len(frames), "frames, peak", float(np.abs(wave).max()))


if __name__ == "__main__":
    check(sys.argv[1])
