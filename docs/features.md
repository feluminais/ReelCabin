# Features

## Browse and search

- Home shows what you started, the next episode of what you finished, and what was added recently. `Q` and `E`
  page through Continue watching, `A` and `D` through Recently added, `Z` and `C` through Upcoming.
- **Upcoming** on Home lists the shows in the library that have an episode coming out today or in the next 14 days. Each
  card shows the next episode and its day, or a range such as `S02E01-E03` when several come out together. Specials,
  hidden episodes and episodes you have a file of are left out. With nothing coming out, there is no row.
- A title you stopped less than 3 minutes in, or less than 5% into a video under an hour, stays off Continue watching. It
  still resumes from its own page.
- With two versions of a show, such as 1080p and 4K, the next episode is the version you were watching when that version has
  it.
- The window opens sized to show five titles in each Home row and the first two rows whole, at your UI and tile sizes, or
  fewer titles on a small screen. Once you resize or maximise it, it opens the way you left it.
- `Ctrl+F` opens one search box over your library (instant, works offline) and over TMDB, so you can read the
  description and rating of a show outside your library. Without a TMDB key it searches OMDb, or Wikidata when that is
  turned on. Type `>` for commands such as *Rescan library*. With nothing typed it lists your last 20 searches. A
  search stays in the box for 5 minutes after you close it. Movies and shows are listed with their posters, the ones in
  your library first.
- `Ctrl+F` also finds genres, actors, directors, decades ("90s"), movie series, studios, networks, countries and keywords
  among your titles and your saved ones, and picking one lists what has it. A person found online lists their movies and
  shows. Filters set on one of these pages stay on for the next one opened within 30 minutes of leaving it.
- An actor's page filters by **Voice-over** and **On camera**, and by **Main character** (one of the first three names in
  a movie's cast, or in at least a third of a show's episodes) and **Secondary character**. When a show's length isn't
  known, 10 episodes or more count as main and 1 or 2 as secondary. A part whose size can't be told shows under neither.
- **Movies**, **Shows** and **Saved** filter by name, and under **Filters** by genre, actor, director or
  creator, decade, rating, length and language. **More filters** adds country, age rating, studio or network, writer,
  producer, movie series, status and keyword. Movies and shows can also be narrowed by watched state and by a range of
  IMDb or TMDB votes.
- With a TMDB key, **Find online** under **Filters** lists TMDB's movies or shows with the same filters, up to 60 of them,
  sorted by popularity, date or rating. TMDB can't filter by movie series, writer, producer or status, or
  shows by age rating.
- A show's page has an episode graph: its seasons as a grid, coloured by TMDB rating or by how far you got. Under it,
  each episode of a season has a picture, its description and where you stopped. In your own library, an
  episode TMDB has no picture for shows a frame of its file, when Windows can play the format. **Settings > Anti-spoiler** turns the pictures off.
- The title's name and **Back** stay at the top of its page as you scroll down.
- Right-click a poster (or press the Menu key or `Shift+F10`) to play, mark watched or unwatched, reset progress,
  rename, change the poster, fix a wrong match, hide or delete a title without opening its page. A Continue watching or
  Recently added poster can also be removed from its list. On Continue watching the title returns once it is played again.
- A title's page has its description, length, genres, age rating, directors or creators, writers, producers, countries,
  studios or networks, and cast. **Settings > Title page** chooses what the page of a movie and of a show has. It can also
  list keywords, awards, box office, Rotten Tomatoes and Metacritic scores, the trailer and links to other sites.
  Clicking a name, studio, country or keyword lists its titles.
- **More like this**, at the bottom of a title's page, lists up to 20 titles from the library that share its directors,
  actors, genres or keywords. The rest of a movie series comes first. It works offline, and a title with nothing
  similar doesn't have the row.
- On a title's page, right-click the poster to see it large or save the picture to your PC.
- A new poster can be another one from TMDB or a picture from your PC. The app keeps its own copy of the picture, and
  people watching your shared library see it too.
- A title TMDB has no poster for gets one from its files: a `poster.jpg`, `folder.jpg` or `<file name>-poster.jpg`
  beside the video, as Kodi, Jellyfin, Plex, Radarr and Sonarr save them, or the cover inside the file. A picture of
  a movie's folder is used only when no other title is in it, and of a show's folder only when no other show is.
- Two ratings always show whole on a card. On small tiles they drop the star and shrink the source tags, or go one under
  the other.
- A name or episode line too long for its card scrolls slowly, resting at each end. **Settings > Title cards >
  Scroll long text** turns that off, as does switching off Windows' animation effects. The line is then cut short, and
  pointing at a name shows all of it.
- To act on several titles at once, `Ctrl+click` one or hold the mouse button on it. Further clicks add and remove
  titles, `Shift+click` takes a range, `Ctrl+A` takes everything shown and `Escape` ends the selection.
- `Escape` goes back from a title's page, an open collection or a list of results, and closes the Guide. `Backspace`,
  `Alt+Left` and the mouse's back button go back too, also between the pages the sidebar opens.
- **Settings > Shortcuts** lists the app's keys, grouped by where they work.

## Saved

**Saved** keeps movies and shows you marked for later. Find one with `Ctrl+F`, open its page and
choose **Save**. Its description, rating, poster, seasons, genres and cast are stored, so the list works offline.

A title whose files are in your library is marked **Downloaded**. A title stays until you choose **Remove from Saved**,
unless **Settings > Saved** says otherwise: **Remove movies** and **Remove shows** take a title off when it is
downloaded, started or watched. Started and watched count plays after the title was saved, and a show is watched once all
its episode files are. A title taken off this way comes back if you pick a looser choice, and saving it again
counts from then.

People watching your shared library on a phone have a Saved list of their own and see nobody else's. The removal rules
in **Settings > Saved** apply to yours only. A PC that joined a library has no Saved list.

**Refresh** on a saved movie's page fetches its data again.

## Collections

Collections group titles that belong together, such as a movie series and its spin-off show. They have their own page,
**Collections**, where each one is a folder. Make one there with **New collection**, or with **Add to collection** on a
title or a selection. A title can be in several collections and stays on **Movies** or **Shows**.

Inside a collection, **Add titles** lists your library and your saved titles: type a name and click each title to add it,
or click it again to take it out. Saved titles you don't have yet are listed under **Saved**, and move up
once their files are in your library.

**Auto-add**, inside a collection, opens the filters **Movies** and **Shows** have. Library titles that match are in the
collection, and leave it when they no longer match. The line under the collection's name lists the filters that are on. To
start from a filtered page, choose **Save as collection** in **Filters** on **Movies** or **Shows**. Titles you add yourself
stay whether they match or not, and a match you take out stays out until you add it again. **Clear** in **Auto-add** turns
it off and leaves only the titles you added.

Drag a title inside a collection to put it where you want it, and drag a collection on the **Collections** page the same
way. **Sort** switches between **Custom**, the order you made, and **Name**; sorting by name keeps the custom order for
when you switch back. Titles you never moved go newest first. A title you add goes to the end, before the matches of
**Auto-add** you haven't moved. On **Movies** and **Shows**, dragging a title, or a selection, shows your collections in a
strip at the bottom: drop it on one to add it.

**Movies** and **Shows** have a **Custom** sort too. It starts in the order the titles were added, newest first, and
dragging a title there moves it. A title added later goes to the top.

**Settings > Title cards > Collection tiles** sets the default folder colour. To change one folder, right-click it and
open **Customization > Folder colour**. In the same submenu, **Choose photo** opens an image file, **Choose drawing** lists
pictures that come with the app, and **Choose poster from collection** copies a poster from a title in the collection.

Collections live in ReelCabin's database, so no file is moved or renamed, and deleting a collection keeps its titles.
Each person watching your shared library has collections of their own, on their PCs and phones, and sees nobody else's.
If a collection was renamed or deleted on another device first, a change to it isn't saved: the app says so and shows the
collection as it is now.

## Archive

**Archive** in the sidebar keeps the titles that left your library, along with what you watched. A title goes there when
its files are deleted. **Move to Archive**, on a card or a title's page, moves one that still has its files and leaves
them on the disk. The other pages stop listing it, but its collections keep it, marked **Archived**, and `Ctrl+F` finds it
under **Archive**.

An archived show's card says how many of its aired episodes you watched. You can sort the page by date archived, name or
year, and filter it like **Movies** and **Shows**.

A new file for the title brings it back by itself, with its watch history. **Back to library** does the same for a title
that still has its files. For one without files, **Remove from Archive** deletes the title and its watch history, unless
it is in **Saved** or in a collection. People watching your shared library don't see the Archive.

## Ratings and fresh data

**IMDb and TMDB ratings.** Every rating carries a small TMDB or IMDb label, and cards show it under the title. A
**Continue watching** card shows the rating of the movie or show, whichever episode it is on. With both keys, cards,
full lists, title pages and the episode hover card show both ratings, and **Show TMDB first** decides which one
leads on cards and in search. On a title's page, clicking a rating opens the title on IMDb or TMDB in your browser. Under **Episode graph ratings**, **Auto** follows that order and fills gaps from the other source.
Choose **IMDb** (via OMDb), **TMDB** or **IMDb pack** to colour the graph using one source.
Switching needs no new requests. Search results show an IMDb rating only for titles ReelCabin already has stored.

**Hiding ratings.** Cards and the rest of the app each have their own switches. **Settings > Title cards**, under
**Ratings on cards**, has **TMDB ratings** and **IMDb ratings** (with both keys), **TMDB icon** and **IMDb icon**, which
take the label off that source's ratings and leave the number, and **Show vote counts**. Under **Show ratings in** it
has a switch for the cards of **Continue watching**, **Recently added**, **Movies** and **Shows**. **Settings > Ratings**
has the same source, icon and vote count switches for title pages, search and the episode graph, plus **Show TMDB
first** and **Colour icons**, which apply to cards too. Turn one source off to see only the other, or both to see
none. The rating filter and the Saved page's rating sort keep working while ratings are hidden.

**Adding an OMDb key to a TMDB library.** Titles stored before the OMDb key have no IMDb rating yet. Saving the key asks
whether to fetch them, with the number of requests and how long that takes: one request per title and one per stored
season, in the background and within the limits below. It carries on after a restart until every title has one.

**Switching keys.** Titles and their stored data stay when keys change. A title found through OMDb or Wikidata (stored
under its IMDb id) gets TMDB's poster, cast and episode descriptions once a TMDB key is added. An OMDb key gives a title
from Wikidata its poster, rating and episodes.

**With both keys.** TMDB is asked first. OMDb is asked for a title only when TMDB left out its description,
poster, genres or cast, or when something only OMDb has is shown: Rotten Tomatoes, Metacritic and awards.

**Without a key.** [Wikidata and Wikipedia](api-keys.md#without-a-key) give titles, cast and descriptions once you choose
them. A description from Wikipedia links to its article.

**What is kept and when it is checked.**

- Everything fetched about a title is stored: description, poster, ratings, genres, keywords, cast, writers, producers,
  studios, countries, age rating, seasons and episodes. A library from an earlier version gets what it is missing once,
  in the background, one request per title.
- A show lists every season TMDB has, including the ones you have no files of. Those are fetched in the background after
  a scan, or as soon as you open the show. A season TMDB has announced without episodes is left out until it lists some.
- A movie or a finished show is fetched once. With a TMDB key it is fetched again in the background after five months,
  because TMDB's terms allow a copy to be kept for six.
- An ongoing show is checked when you open it, at most once a day. With a TMDB key each ongoing show in your library is
  also checked in the background about once a week, a few shows a day, so new seasons and air dates turn up by
  themselves.
- Titles you only looked at through search are kept for one day.
- Opening a show from search that is already in your library fetches it again first, so you can confirm it was not renewed.

**Refresh.** A title's page says when its data last came from the source ("Updated 3 h ago", exact time on hover) and has a
**Refresh** button. It fetches the whole show or movie again: description, ratings, episodes, and whether a show is still
airing. It works once a minute per title. A viewer on a shared library sees the time but cannot refresh.

**Request limits.** ReelCabin counts its requests and keeps them under 900 a day and 150 an hour for OMDb (its free
key allows 1,000 a day), 2,000 an hour for TMDB, and 6,000 an hour for Wikidata and Wikipedia together. The counts
survive a restart. Over a limit it shows what it has stored and says when requests are possible again. With both keys,
OMDb answers searches while TMDB's limit is used up or its key is rejected, and TMDB takes over again by itself.

When a service asks for a pause, ReelCabin sends it nothing until the pause is over. Background work also stops after
three errors in a row and goes on later.

## Library

- The library rescans on startup and skips files whose size and modified time are unchanged. A file watcher picks up new,
  changed and removed files while the app is open. While a folder keeps changing, as during a long copy, the app rescans
  it every five minutes. A file still being copied at the first of those rescans is also picked up as soon as the copy
  finishes. **Rescan library** on the status bar scans at once.
- While something plays, the scans that start by themselves wait, and so does the fetching of seasons, details, posters
  and episode pictures in the background.
- If a drive is unplugged or a file moves, the title keeps its progress and edits and recovers when the file returns. A file
  with the same name and size that turns up elsewhere in a library folder is relinked automatically.
- A title whose files were deleted moves to the Archive with its watch history, and Activity says so. It comes back when a
  file for it is found. **Settings > Archive** turns that off: the title then stays in the library, marked missing.
- Trailers, featurettes, deleted scenes and other extras stay out of Movies and Shows. On the PC with the library, the page
  of their movie or show lists them under **Extras**, and playing one saves no progress.
- Each folder on the **Folders** page lists under **Ignored** what it has that is not in the library: folders with no
  video, files marked **Not a movie or show**, videos with a name only a camera gives, and extras. Each can be moved to
  another folder or deleted there. A delete goes to the Recycle Bin or is refused. A move never overwrites, and a move
  to another drive removes the original once the copy is complete.
- **Delete from disk** is a separate, explicit action, for one title or a selection. It names the files, asks first and
  sends them to the Recycle Bin when Windows allows it (network, removable or oversized files may be deleted permanently).
  The question also says whether the title moves to the Archive or is deleted with its watch history.
- After a scan, the app looks in the background for where the closing credits of each `.mkv` file start. It reads the
  file's index, a few parts of it, and decodes no video. It waits while something plays, is streamed or is scanned, and
  doesn't wake a sleeping drive. **Settings > Playback > Detect when credits start** turns it off.
- The status bar shows what the app is doing, such as scanning, identifying, offline or key missing.
- The PC stays awake while someone streams or downloads from it. **Settings > Performance**, under **Don't sleep while**,
  turns that off, or also keeps it awake while sharing is on, something is playing, or ReelCabin is open or in the tray.
  The screen can still turn off, except while the built-in player plays.

## Addons

- **Addons** in the sidebar adds features from `.rcmod` files. An addon gets full access to the PC, so ReelCabin asks before
  it runs one for the first time. Each can be disabled or removed, and one that fails is turned off while the app goes on.
- A PC that joined someone's library has no Addons page: addons run where the files are.
- An addon that keeps ratings adds **My ratings**: rate movies, shows and episodes from 1 to 100, see the rating on posters,
  and filter and sort by it. The page lists everything you rated, in the library or not.
- An addon for other videos adds **Other media**, a page for home videos and clips. They are grouped by folder at first. Rename
  them, move them between groups and give a video or a group a picture. The files on the disk stay as they are.
- Your ratings and **Other media** stay on this PC. People you share the library with see neither.
