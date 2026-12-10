#!/usr/bin/env bash
# Builds a small ffprobe.exe for Windows x64 from the FFmpeg release source. Runs inside an ubuntu:24.04 container
# (scripts/Build-Ffprobe.ps1 starts it) and writes ffprobe.exe, LICENSE.txt and README.txt to /out.
#
# ReelCabin reads only a file's container, duration and track list, so the build keeps the demuxers and parsers, the
# local file protocol and a few decoders that fill in details a parser leaves blank. No encoders, filters, network,
# devices or external libraries, and no --enable-gpl: the result is LGPL 2.1 or later.
set -euo pipefail

version="$1"
sha256="$2"

apt-get update -qq
DEBIAN_FRONTEND=noninteractive apt-get install -y -qq --no-install-recommends \
    ca-certificates curl xz-utils make nasm pkg-config gcc libc6-dev gcc-mingw-w64-x86-64 binutils-mingw-w64-x86-64 >/dev/null

cd /tmp
curl -fsSL -o ffmpeg.tar.xz "https://ffmpeg.org/releases/ffmpeg-$version.tar.xz"
echo "$sha256  ffmpeg.tar.xz" | sha256sum -c -
tar -xf ffmpeg.tar.xz
cd "ffmpeg-$version"

decoders=h264,hevc,av1,vp9,mpeg2video,mpeg4,aac,ac3,eac3,dca,truehd,flac,opus,vorbis,mp3

configure_flags=(
    --target-os=mingw32 --arch=x86_64 --cross-prefix=x86_64-w64-mingw32-
    --enable-static --disable-shared --disable-autodetect --enable-w32threads
    --disable-everything --disable-programs --enable-ffprobe
    --disable-doc --disable-network --disable-debug --enable-small
    --disable-avdevice --disable-avfilter --disable-swscale --disable-swresample
    --enable-protocol=file --enable-demuxers --enable-parsers --enable-decoder="$decoders"
    --extra-ldflags=-static
)
./configure "${configure_flags[@]}" >/dev/null || { tail -n 40 ffbuild/config.log; exit 1; }
make -j"$(nproc)" ffprobe.exe >/dev/null
x86_64-w64-mingw32-strip ffprobe.exe

cp ffprobe.exe /out/ffprobe.exe
cp COPYING.LGPLv2.1 /out/LICENSE.txt
cat >/out/README.txt <<EOF
ffprobe from FFmpeg $version (https://ffmpeg.org), licensed under the GNU LGPL 2.1 or later (LICENSE.txt).
ReelCabin uses it to read a video's length and its audio and subtitle tracks.

Source: https://ffmpeg.org/releases/ffmpeg-$version.tar.xz (SHA-256 $sha256), unchanged.
Built with scripts/ffprobe/build.sh in the ReelCabin repository (https://github.com/feluminais/ReelCabin), using:
./configure ${configure_flags[*]}
EOF
