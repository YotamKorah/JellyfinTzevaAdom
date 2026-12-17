#!/usr/bin/env bash
# Generates the end-to-end test clips: 60 s of test pattern with brown noise and
# a synthetic air-raid siren from 25 s to 35 s.
#
#   make-media.sh <media-dir>
#
# Writes <media-dir>/movies/Siren Test (2026)/Siren Test (2026).mkv  (H.264 + AAC)
#    and <media-dir>/movies/Siren Web (2026)/Siren Web (2026).webm   (VP9 + Opus,
#    which headless Chromium can play without transcoding),
#    each with a plain poster.jpg for the poster badge checks.
set -euo pipefail

out=${1:?usage: make-media.sh <media-dir>}
mkv="$out/movies/Siren Test (2026)/Siren Test (2026).mkv"
webm="$out/movies/Siren Web (2026)/Siren Web (2026).webm"
mkdir -p "$(dirname "$mkv")" "$(dirname "$webm")"

# The plugin listens for YAMNet's "Civil defense siren" class only, which a plain
# electronic wail doesn't trigger. This imitates a distant mechanical air-raid siren:
# two rotors a minor third apart (ratio 1.2), each a sawtooth-like tone of 8 harmonics,
# wailing 400-700 Hz every 6 s and starting at the top of the wail; then low-passed
# and given long echoes, as if heard across a town.
ph='(550*t-150*6/(2*PI)*cos(2*PI*t/6+PI/2))'
saw() { echo "(sin(2*PI*$1)+sin(4*PI*$1)/2+sin(6*PI*$1)/3+sin(8*PI*$1)/4+sin(10*PI*$1)/5+sin(12*PI*$1)/6+sin(14*PI*$1)/7+sin(16*PI*$1)/8)"; }
siren="0.12*($(saw "$ph")+$(saw "(1.2*$ph)"))"

ffmpeg -loglevel error -y \
  -f lavfi -i testsrc=size=320x240:rate=10:duration=60 \
  -f lavfi -i "anoisesrc=d=25:c=brown:a=0.1:r=48000:seed=1" \
  -f lavfi -i "aevalsrc='$siren':s=48000:d=10" \
  -f lavfi -i "anoisesrc=d=25:c=brown:a=0.1:r=48000:seed=2" \
  -filter_complex "[2]lowpass=f=1500,aecho=0.8:0.9:500|1100|1700|2300:0.6|0.45|0.3|0.2[s];[1][s][3]concat=n=3:v=0:a=1[a]" \
  -map 0:v -map "[a]" -c:v libx264 -preset ultrafast -c:a aac -shortest "$mkv"

ffmpeg -loglevel error -y -i "$mkv" -c:v libvpx-vp9 -deadline realtime -b:v 300k -c:a libopus "$webm"

for d in "$(dirname "$mkv")" "$(dirname "$webm")"; do
  ffmpeg -loglevel error -y -f lavfi -i color=c=steelblue:s=300x450 -frames:v 1 "$d/poster.jpg"
done

echo "$mkv"
echo "$webm"
