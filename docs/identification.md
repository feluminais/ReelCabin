# Identification

ReelCabin reads the whole path, folder names included, and handles release noise, fansub names and episode ranges.

1. A `[tmdbid-123]` or `[imdbid-tt123]` tag in a file or folder name, an `.nfo` file with an ID, or an IMDb or TMDB ID
   stored inside the video file is a certain match.
2. Otherwise the path is parsed: release noise (resolution, codec, source, group, language tags) is stripped, then the year,
   `S01E01`, `S01E01-E02`, `1x02` and season folders are read. A bare episode number counts when the folder is one season.
3. TMDB is searched, retrying with shorter titles and without the year when nothing fits. While TMDB's request limit is
   used up, OMDb is searched when it has a key. A file OMDb can't place waits for TMDB and doesn't go to Needs review.
   With no key, Wikidata is searched if you [chose to start without one](api-keys.md#without-a-key).
4. Candidates are scored on title similarity, year, type and popularity, and checked against the episode list, episode titles
   and the file's duration (read with the `ffprobe` that comes with ReelCabin). Wikidata has no episode lists, so there the
   season and number in the file's name decide. A file without a season counts as season 1.
5. A confident match is accepted. Anything else waits in **Needs review** with candidates and a title search. Until you review
   a file it is in no other list, and people you share with don't get it. Your choice is remembered for the other episodes of
   the same show folder.

When the name gives no match, the title stored inside the file is tried, or its show, season and episode for a file
from iTunes. That helps with ripped discs named `VTS_01_1.mkv` or `title_t00.mkv`. A title with a website address in
it is skipped.

An episode title in the name decides over the number, because releases and TMDB often count differently. One file can hold
several episodes: `S09E01.Extreme Spots-Squirrel Record.mkv` is both episodes with those titles, whatever joins the two and
whichever season TMDB lists them in.

A movie inside a show folder is identified as a movie. Folders with no video, partial downloads and sample files are
ignored, and the Folders view says why.

Extras are not identified. A video counts as one when it is:

- in a folder named `Trailers`, `Extras`, `Extra`, `Featurettes`, `Behind the Scenes`, `Deleted Scenes` or `Interviews`,
  inside a folder that has the movie or the episodes in it or in its season folders,
- named with `-trailer`, `.trailer`, `_trailer`, `-featurette`, `-behindthescenes`, `-deleted`, `-deletedscene` or
  `-interview` at the end, beside another video,
- an anime opening or ending without credits (`NCOP`, `NCED`).

The page of the movie or show it is stored with lists it under **Extras**. In a folder of several movies it goes with the
one whose file name its own name starts with. Under **Ignored** on the Folders page, **Add back** identifies an extra like
any other file, and later scans leave it in the library. A file matched by hand is never taken for an extra.

Camera videos are not identified either. A video counts as one when its name is the one a camera or a phone gives
(`IMG_0412.MOV`, `GOPR0042.MP4`, `PXL_20260704_101500123.mp4`) and nothing was added to it. A name that a release could have
too is left to identification, and so is any video in a season folder or in a folder whose name has a year in brackets or an
ID. Status says how many were found. They are on the **Other media** page when there is an [addon](features.md#addons) for it,
else under **Ignored** on the Folders page, with the same **Add back**.

New files get a title from their name while offline and are identified when the connection returns.

## When files move or change

A watched mark belongs to the episode or movie and outlives the file. The place a file was left at, a fixed match, hides
and the "not a movie or show" mark belong to the file's row in the library, so they stay as long as the scanner can tell
that a file on disk is the one it already knows.

- A file moved inside its library folder is found again by its name and size.
- A renamed file, or one moved to another library folder, is found by its size and modified time. Whole files are
  never hashed.
- Either way the file is relinked only when it is the single candidate on both sides. Two lookalikes, or a file that is
  still in its old place (a copy), get a row of their own.
- A file that is gone is marked missing. When every folder is scanned and the new files are identified, the rows of the
  files that were deleted go, and a title left with none moves to the Archive with its watch history. A file matched
  to it later brings it back.
- Files of a folder that can't be reached stay marked missing, so a drive that is unplugged loses nothing. The same goes
  for a folder whose drive letter now belongs to another drive. Such files are never matched to files elsewhere.
- With **Settings > Archive > Move to Archive when files are deleted** off, deleted files stay in the library as missing
  too.
- When a new file is identified as the same movie, or the same episodes of the same show, as a missing one, and the
  missing one's folder can be read, the new file takes over its progress, fixed match and file-level edits, and the old
  row is deleted. Two versions that are both on disk stay two files.
- The pick remembered for a show folder is stored under that folder's name: the first folder below the library folder.
  When the folder is renamed, or its files move to another show folder, the pick moves with them once no file of the
  show is left in the old place.
- A subfolder that can't be read (access denied) is skipped and named in one Status warning. Its files keep the state
  they had.

Status gets one line per scan with the number of files found again, and one per identification run with the number
of new copies that replaced missing files.

## Fixing things by hand

- **Fix match** opens a window that searches titles and shows each one's poster, year, length or number of episodes,
  genres, actors, director and description. `↑` and `↓` select, `Enter` uses the selected title.
- **Fix match** and **Not a movie or show** on a title apply to every file of it, including second versions and
  missing files.
- **Play** in Needs review opens the file from the start in the chosen player. No progress is saved and nothing is marked
  watched.
- **Leave unmatched** in Needs review puts a file in Movies or Shows under its file name and stops looking it up. An
  episode takes the other waiting episodes of its show folder along, and ones added there later. **Fix match** still works
  on the title, and its **Match automatically** looks the files up again. The title stays out of Recently added.
- **Not a movie or show** is listed per folder on the Folders page, where **Add back** sends the file back to
  identification.
- **Not a movie or show** can also be said of a whole folder, in the dialog it opens. Every video in the folder then stays out
  of Movies and Shows, and so does one added later. Files matched by hand stay in. The dialog names the matched titles that
  would leave the library. The folder is listed on the Folders page, where choosing **Movies and shows** takes it back.
- In Needs review, files are listed under their folder. **Not movies or shows** beside the folder covers all of them, and tick
  boxes pick several files at once.
- **Remove from library**, on a card or a title page, takes missing files out. The title moves to the Archive when none is
  left, or is deleted with its watch history when the Archive setting is off. The question says which. It is
  offered only while the folder itself can be read. For an unplugged or moved folder use **Locate…** on the Folders
  page, which is always available and keeps everything.
- **Show** on a title, season or episode also shows the files below it that were hidden one by one, such as files
  that carried a hide over from an unidentified title.
- A name or poster given to an unidentified title moves to the real title once all its files are identified or fixed,
  unless that title already has its own.
