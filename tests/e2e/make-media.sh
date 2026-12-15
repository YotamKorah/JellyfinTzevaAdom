#!/usr/bin/env bash
# Generates the end-to-end test clips: 60 s of test pattern with brown noise and
# a synthetic two-tone wailing siren from 25 s to 35 s.
#
#   make-media.sh <media-dir>
#
# Writes <media-dir>/movies/Siren Test (2026)/Siren Test (2026).mkv  (H.264 + AAC)
#    and <media-dir>/movies/Siren Web (2026)/Siren Web (2026).webm   (VP9 + Opus,
#    which headless Chromium can play without transcoding).
set -euo pipefail

out=${1:?usage: make-media.sh <media-dir>}
mkv="$out/movies/Siren Test (2026)/Siren Test (2026).mkv"
webm="$out/movies/Siren Web (2026)/Siren Web (2026).webm"
mkdir -p "$(dirname "$mkv")" "$(dirname "$webm")"

# Phase of a tone sweeping 400-1000 Hz every 4 s, with odd harmonics for a harsh siren timbre.
ph='(700*t-300*4/(2*PI)*cos(2*PI*t/4))'
siren="0.3*(sin(2*PI*$ph)+sin(6*PI*$ph)/3+sin(10*PI*$ph)/5+sin(14*PI*$ph)/7)"

ffmpeg -loglevel error -y \
  -f lavfi -i testsrc=size=320x240:rate=10:duration=60 \
  -f lavfi -i "anoisesrc=d=25:c=brown:a=0.1:r=48000:seed=1" \
  -f lavfi -i "aevalsrc='$siren':s=48000:d=10" \
  -f lavfi -i "anoisesrc=d=25:c=brown:a=0.1:r=48000:seed=2" \
  -filter_complex "[2]aecho=0.8:0.7:60|180:0.4|0.25[s];[1][s][3]concat=n=3:v=0:a=1[a]" \
  -map 0:v -map "[a]" -c:v libx264 -preset ultrafast -c:a aac -shortest "$mkv"

ffmpeg -loglevel error -y -i "$mkv" -c:v libvpx-vp9 -deadline realtime -b:v 300k -c:a libopus "$webm"

echo "$mkv"
echo "$webm"
