<h1 align="center">ReelCabin</h1>

ReelCabin organises the movies and shows in your folders. It adds posters and ratings, remembers where you stopped,
and lets you share your library with family on Windows or Android.

<p align="center">
  <img src="docs/screenshots/overview.webp" alt="ReelCabin Home, the Stranger Things page, Movies, Collections, and search results for star" width="860">
</p>

## Why ReelCabin

- Play films in the built-in player, or keep using your usual one. ReelCabin can track supported players you open
  yourself.
- Rename titles or fix a match in ReelCabin without changing your files or interrupting torrents.
- Browse your library, watch local files and save your progress offline.

## Quick start

The beta runs on Windows 11 and is available in English. Download the installer ending in `win-x64-setup.exe` from
the [latest Windows release](https://github.com/feluminais/ReelCabin/releases). You can install it without administrator
rights or a separate .NET install. There's also a portable zip.

The installer isn't signed, so Windows SmartScreen warns once: choose **More info**, then **Run anyway**. Each release
lists its files' SHA-256 hashes in the file ending in `SHA256SUMS.txt`; compare with `Get-FileHash <file>` in PowerShell.

To watch someone else's library, choose **Join a shared library** when you open ReelCabin.
[Connection steps](docs/sharing.md)

1. For your own files, open ReelCabin and choose **Add folder**.
2. Enter a free [TMDB or OMDb key](docs/api-keys.md) in the **API keys** guide that opens, or choose **Start without a key**
   there. **Add key** on **Home** opens it again.
3. Choose **Add folder** again and select the folders that contain your movies and shows.
4. Press **Play** on a title. It opens in the built-in player, and **Settings** has the other players on your PC.

## Identify

<p align="center">
  <img src="docs/screenshots/identify.webp" alt="Needs review lists three possible matches each for Dune.mkv and Nosferatu.mkv" width="860">
</p>

ReelCabin matches your files to movies and shows automatically. If it's unsure, open **Needs review** to pick the right
title, preview the file with **Play**, or leave it unmatched.
[How matching works](docs/identification.md)

## Playback and progress

<p align="center">
  <img src="docs/screenshots/episodes.webp" alt="Episode grids for Stranger Things, coloured by watch progress on the left and by ratings on the right" width="860">
</p>

ReelCabin resumes where you stopped, in its built-in player and in nine others: MPC-HC, MPC-BE, mpv, mpv.net, VLC,
PotPlayer, Kodi, Media Player and Movies & TV. It marks a movie or episode as watched at 90%.
[Supported players and setup](docs/players.md)

Keep ReelCabin running on Windows to track progress or [share your library](#share). Use **Close to tray** to hide
the window while it runs.

Press **Ctrl+F** to find titles, people, genres or decades (`90s`) in your library, or search TMDB online.
[More ways to search](docs/features.md#browse-and-search)

## Share

<p align="center">
  <img src="docs/screenshots/sharing.webp" alt="Sharing page with two invited people, one of them watching Stranger Things now, and the sharing log" width="860">
</p>

Turn on sharing in ReelCabin and choose which folders each person can see. Viewers use ReelCabin on Windows or
[Android](#android) and keep their own watch progress and collections. They can join with a six-digit code on your home
network, a one-time invite from elsewhere, or a QR code on Android. [Sharing setup](docs/sharing.md)

### Watch together

Choose **Watch together** on a title's page on Windows or Android. Others can choose **Join** on **Home** to watch with
you. By default, playback stays in sync when someone pauses or skips ahead. [Watch together setup](docs/sharing.md#watch-together)

### Android

You can watch a shared ReelCabin library on a phone or tablet with Android 10 or later. Stream in the built-in player
or hand playback to a third-party player, or download movies and episodes to watch offline. ReelCabin syncs your
progress when you reconnect.
[Install the Android app and connect to a library](docs/sharing.md#android)

## Customise

Choose a theme to see it. **Default** follows the light or dark mode in Windows.

<details name="themes" open>
<summary><picture><img src="docs/screenshots/swatch-light.svg" alt="" width="34" height="18"></picture> <b>Light</b></summary>
<p align="center">
  <img src="docs/screenshots/theme-light.webp" alt="ReelCabin Home in the Light theme" width="860">
</p>
</details>

<details name="themes">
<summary><picture><img src="docs/screenshots/swatch-dark.svg" alt="" width="34" height="18"></picture> <b>Dark</b></summary>
<p align="center">
  <img src="docs/screenshots/theme-dark.webp" alt="ReelCabin Home in the Dark theme" width="860">
</p>
</details>

<details name="themes">
<summary><picture><img src="docs/screenshots/swatch-star-platinum.svg" alt="" width="34" height="18"></picture> <b>Star Platinum</b></summary>
<p align="center">
  <img src="docs/screenshots/theme-star-platinum.webp" alt="ReelCabin Home in the Star Platinum theme" width="860">
</p>
</details>

<details name="themes">
<summary><picture><img src="docs/screenshots/swatch-purple-haze.svg" alt="" width="34" height="18"></picture> <b>Purple Haze</b></summary>
<p align="center">
  <img src="docs/screenshots/theme-purple-haze.webp" alt="ReelCabin Home in the Purple Haze theme" width="860">
</p>
</details>

<details name="themes">
<summary><picture><img src="docs/screenshots/swatch-hierophant-green.svg" alt="" width="34" height="18"></picture> <b>Hierophant Green</b></summary>
<p align="center">
  <img src="docs/screenshots/theme-hierophant-green.webp" alt="ReelCabin Home in the Hierophant Green theme" width="860">
</p>
</details>

You can also resize text and posters, pick which ratings appear, and change posters. Group titles into collections with
custom folder colours or photos, and drag them into your own order. [Library and display features](docs/features.md)

To turn off scroll animations, use **Disable smooth scrolling** under **Settings > Performance > Low-spec mode**.
Keyboard shortcuts are listed under **Settings > Shortcuts**.

## Your data

Your library, settings, API keys and posters are stored on your PC in `%LOCALAPPDATA%\ReelCabin`.

ReelCabin tells you when an update is available. Turn off update checks in **Settings > About**.

## Help and development

- [Build from source](docs/development.md)
- [Report a bug or request a feature](https://github.com/feluminais/ReelCabin/issues)

## Licence

Copyright (C) 2026 feluminais. ReelCabin is free software under the [GNU General Public License v3.0](LICENSE). You may
use, change and share it, but a modified version you distribute must come with its source under the same licence.

## Credits

This product uses the TMDB API but is not endorsed or certified by TMDB. Metadata and images come from
[The Movie Database](https://www.themoviedb.org). IMDb ratings, and titles when there is no TMDB key, come from IMDb through
[OMDb](https://www.omdbapi.com). Without a key, titles come from [Wikidata](https://www.wikidata.org) (CC0) and
descriptions from [Wikipedia](https://www.wikipedia.org) (CC BY-SA 4.0).

The posters and title logos in the screenshots come from [Wikimedia Commons](https://commons.wikimedia.org), resized to
fit. The posters for [Big Buck Bunny](https://commons.wikimedia.org/wiki/File:Big_buck_bunny_poster_big.jpg),
[Sintel](https://commons.wikimedia.org/wiki/File:Sintel_poster.jpg) and
[Tears of Steel](https://commons.wikimedia.org/wiki/File:Tos-poster.png) are by the Blender Foundation, under
[CC BY 3.0](https://creativecommons.org/licenses/by/3.0/). Those for
[Spring](https://commons.wikimedia.org/wiki/File:Spring2019AlphaPosterBlender.jpg), by the Blender Foundation, and
[Cosmos Laundromat](https://commons.wikimedia.org/wiki/File:CosmosLaundromatPoster.jpg), by Andy Goralczyk and the
Blender Foundation, are under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Commons marks the rest as public
domain. Some of the small posters in **Needs review** and search were drawn for the screenshots. Movie and show names and
logos belong to their owners.

The Hierophant Green theme uses the colours of [Gruvbox](https://github.com/morhetz/gruvbox) by Pavel Pertsev, under the MIT
licence. The Gruvbox name belongs to that project.

The Windows release includes ffprobe from [FFmpeg](https://ffmpeg.org), under the LGPL 2.1 or later. The `ffprobe`
folder beside `ReelCabin.Desktop.exe` holds its licence, source link and build settings. It also includes libmpv from
[mpv](https://mpv.io), under the LGPL 2.1 or later, with FFmpeg under the LGPL 3 or later inside it. The `libmpv` folder
holds both licences and the source links.
