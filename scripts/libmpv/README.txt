libmpv, the library of the mpv player (https://mpv.io). ReelCabin's built-in player plays videos with it.

This is the LGPL build made by https://github.com/zhongfly/mpv-winbuild, unchanged:
{url}
SHA-256 {sha256}

You may replace libmpv-2.dll with your own build of the same or a newer version. ReelCabin loads it when it starts.

mpv itself is under the GNU LGPL 2.1 or later (LGPL-2.1.txt). FFmpeg, which is built into it, is under the GNU LGPL 3
or later here (LGPL-3.txt, which adds to GPL-3.txt). Source code:
  mpv           https://github.com/mpv-player/mpv
  FFmpeg        https://ffmpeg.org
  Build recipe  https://github.com/zhongfly/mpv-winbuild
`mpv-version` and `ffmpeg-version`, which the library itself reports, name the exact commits.

It also contains these libraries, among others, under their own licences:
  libass                ISC          https://github.com/libass/libass
  libplacebo            LGPL 2.1+    https://code.videolan.org/videolan/libplacebo
  dav1d                 BSD 2-Clause https://code.videolan.org/videolan/dav1d
  libbluray             LGPL 2.1+    https://code.videolan.org/videolan/libbluray
  FriBidi               LGPL 2.1+    https://github.com/fribidi/fribidi
  HarfBuzz              MIT          https://github.com/harfbuzz/harfbuzz
  FreeType              FTL          https://freetype.org
  Fontconfig            MIT          https://www.freedesktop.org/wiki/Software/fontconfig
  uchardet              MPL 1.1      https://www.freedesktop.org/wiki/Software/uchardet
  Little CMS            MIT          https://www.littlecms.com
  libarchive            BSD 2-Clause https://www.libarchive.org
  LuaJIT                MIT          https://luajit.org
  MuJS                  ISC          https://mujs.com
  OpenSSL               Apache 2.0   https://www.openssl.org
  curl                  curl         https://curl.se
  shaderc, SPIRV-Cross  Apache 2.0   https://github.com/google/shaderc, https://github.com/KhronosGroup/SPIRV-Cross
  zlib                  zlib         https://zlib.net
