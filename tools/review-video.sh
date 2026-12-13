#!/usr/bin/env bash
# Turn the review frames into the video. Usage: bash tools/review-video.sh <frames dir>
set -euo pipefail
dir="${1:?give the frames directory}"
ffmpeg -y -framerate 2/7 -i "$dir/shot-%02d.png" \
  -vf "scale=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p" \
  -c:v libx264 -crf 20 -movflags +faststart "$dir/review.mp4"
echo "wrote $dir/review.mp4"
