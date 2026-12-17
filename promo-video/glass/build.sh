#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
case "${1:-master}" in
 preview) width=432; fps=30; samples=1; file=preview ;;
 master) width=1080; fps=60; samples=2; file=RollClip-Glass ;;
 *) echo 'Use preview or master' >&2; exit 2 ;;
esac
mkdir -p cache output
python3 test_artwork.py
python3 prepare.py
python3 score.py
g++ -std=c++17 -O3 -fopenmp -march=native -Wall -Wextra render.cpp -o cache/film.bin
size="${width}x$((width*16/9))"
cache/film.bin "$width" 0 1320 "$((60/fps))" "$samples" | ffmpeg -v error -y \
 -f rawvideo -s "$size" -pix_fmt rgb24 -r "$fps" -i - -i cache/music.wav \
 -vf "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p" -colorspace bt709 \
 -color_primaries bt709 -color_trc bt709 -c:v libx264 -threads 4 -preset veryfast -crf 15 -g "$((fps*2))" \
 -c:a aac -b:a 256k -ar 48000 -movflags +faststart -metadata title="RollClip • Aurora" "cache/$file.mp4"
python3 verify.py "cache/$file.mp4"
mv "cache/$file.mp4" "output/$file.mp4"
