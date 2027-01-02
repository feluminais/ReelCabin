using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.MediaControls;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>The pages of the guide.</summary>
public enum GuidePage
{
    Overview,
    Keys,
    Folders,
    Home,
    Browse,
    Collections,
    Archive,
    Watchlist,
    OtherMedia,
    Search,
    Matching,
    FixMatch,
    Ratings,
    EpisodeRatings,
    MyRatings,
    Players,
    Share,
    SharingSafety,
    Join,
    WatchTogether,
    Android,
    Settings,
    Addons,
}

/// <summary>What the guide shows for one page.</summary>
public abstract record GuideTopic(GuidePage Page);

/// <summary>The guide's first page: tiles that lead to the pages most people need, the ones setup needs first.</summary>
public sealed record GuideOverview(IReadOnlyList<GuideTileGroup> Groups) : GuideTopic(GuidePage.Overview);

public sealed record GuideTileGroup(string Heading, IReadOnlyList<GuideTile> Tiles);

public sealed record GuideTile(GuidePage Page, string Title, string Text);

/// <summary>How to get the keys, with a box for each: the Settings page's view model saves them.</summary>
public sealed record GuideKeys(SettingsViewModel Keys) : GuideTopic(GuidePage.Keys);

/// <summary>The picture of a shared library and what guards it, for the port sharing listens on.</summary>
public sealed record GuideSharingSafety(int Port) : GuideTopic(GuidePage.SharingSafety);

/// <summary>A page of text: an intro, then sections of steps or points, and a link to the app page it is about.</summary>
/// <param name="Intro">Null when the title says it all.</param>
public sealed record GuideArticle(
    GuidePage Page, string Group, string Title, string? Intro, IReadOnlyList<GuideSection> Sections, GuideLink? Link = null)
    : GuideTopic(Page);

/// <summary>A page's entry in the guide's sidebar.</summary>
public sealed partial class GuideEntry(GuidePage page, string title) : ObservableObject
{
    public GuidePage Page { get; } = page;

    public string Title { get; } = title;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>A heading in the guide's sidebar and its pages. The overview's group has no heading.</summary>
public sealed record GuideGroup(string? Name, IReadOnlyList<GuideEntry> Entries)
{
    public bool HasName => Name is not null;
}

/// <param name="Heading">Null for a section right under the intro.</param>
/// <param name="Numbered">Steps to follow in order. Otherwise points.</param>
/// <param name="Table">A table under the heading, in place of lines or above them.</param>
/// <param name="Picture">A picture under the heading, above the lines: a <see cref="GuidePicture"/>.</param>
public sealed record GuideSection(
    string? Heading, IReadOnlyList<string> Lines, bool Numbered = false, GuideTable? Table = null, GuidePicture? Picture = null)
{
    public bool HasLines => Lines.Count > 0;

    public IReadOnlyList<GuideLine> Items { get; } =
        Lines.Select((text, i) => new GuideLine(Numbered ? $"{i + 1}." : "•", text)).ToList();
}

public sealed record GuideLine(string Marker, string Text);

/// <summary>A comparison: a header row, then one row per thing compared.</summary>
/// <param name="Columns">The header, the first column's included.</param>
/// <param name="Widths">Each column's share of the width. Null for the first column half again as wide as the others.</param>
public sealed record GuideTable(IReadOnlyList<string> Columns, IReadOnlyList<GuideTableRow> Rows, IReadOnlyList<double>? Widths = null);

/// <summary>One row of a <see cref="GuideTable"/>: its name, with an icon when it is a player, and a cell per other column.</summary>
/// <param name="PlayerIds">The players the row is about: the icon is the first one found on this PC.</param>
/// <param name="FallbackIcon">The key of a drawn icon (an image) or a stroke icon (a geometry), used when no player of
/// <paramref name="PlayerIds"/> is on this PC. Null for no icon.</param>
/// <param name="IconPath">The program of the player found, filled in when the page is shown.</param>
public sealed record GuideTableRow(
    string Name, IReadOnlyList<string> Cells, IReadOnlyList<string>? PlayerIds = null, string? FallbackIcon = null, string? IconPath = null);

/// <summary>A small drawing on a page, made from the app's own parts.</summary>
public enum GuidePicture
{
    /// <summary>A few cells of an episode graph: rated ones, one blank, one with a score you entered.</summary>
    EpisodeGraph,
}

/// <param name="Target">A page key of <see cref="MainWindowViewModel"/>, or <see cref="GuideTopics.SearchTarget"/>.</param>
public sealed record GuideLink(string Label, string Target);

/// <summary>What the guide says, page by page, in sidebar order.</summary>
public static class GuideTopics
{
    /// <summary>The link target that opens the Ctrl+F search.</summary>
    public const string SearchTarget = "Search";

    /// <summary>The sidebar: the pages that are not articles, then the articles, each under its group.</summary>
    // Built on first use: the articles are set further down.
    public static IReadOnlyList<(GuidePage Page, string? Group, string Title)> Contents => s_contents ??= BuildContents();

    private static List<(GuidePage, string?, string)>? s_contents;

    private static List<(GuidePage, string?, string)> BuildContents()
    {
        var list = new List<(GuidePage, string?, string)> { (GuidePage.Overview, null, "Overview"), (GuidePage.Keys, "Getting started", "API keys") };
        foreach (var article in Articles)
        {
            list.Add((article.Page, article.Group, article.Title));
            if (article.Page == GuidePage.Share) list.Add((GuidePage.SharingSafety, "Sharing", "Sharing security"));
        }

        return list;
    }

    public static GuideOverview Overview { get; } = new(
    [
        new("Getting started",
        [
            new(GuidePage.Keys, "API keys", "Add a TMDB or OMDb API key, or start without one."),
            new(GuidePage.Folders, "Add folders", "Choose the folders that hold your media."),
        ]),
    ]);

    /// <summary>What each player does, as docs/players.md tells it.</summary>
    public static GuideTable PlayerTable { get; } = new(
        ["Player", "Position saved", "Opened yourself", "Joined library", "Watch together"],
        [
            new("Built-in player", ["Yes", "No", "Yes", "Yes"], [PlayerDetector.BuiltInId]),
            new("MPC-HC, MPC-BE", ["Yes", "Yes (web interface on)", "Yes", "Yes"], ["mpc-hc", "mpc-be"], "PlayerIconMpc"),
            new("mpv, mpv.net", ["Yes", "Yes (after editing mpv.conf)", "Yes", "Yes"], ["mpv", PlayerDetector.MpvNetId], "PlayerIconMpv"),
            new("VLC", ["Yes", "Yes (web interface on, password set)", "Yes", "Yes"], ["vlc"], "PlayerIconVlc"),
            new("PotPlayer", ["Yes", "Yes", "Yes", "Yes"], [PlayerDetector.PotPlayerId], "PlayerIconPotPlayer"),
            new("Kodi", ["Yes", "Yes", "Yes", "Yes"], [PlayerDetector.KodiId], "PlayerIconKodi"),
            new("Media Player", ["Yes", "Yes", "No", "Sharing PC only"], [StoreApp.MediaPlayer.Id], "PlayerIconMediaPlayer"),
            new("Movies & TV", ["Yes", "Yes", "No", "Sharing PC only"], [StoreApp.MoviesAndTv.Id], "PlayerIconMoviesTv"),
            new("Other program", ["No", "No", "Yes", "No"]),
        ],
        // The setup in Opened yourself is the longest text, so that column gets the room.
        [14, 8, 16, 8, 10]);

    /// <summary>What to do when a rating doesn't show, by what is missing.</summary>
    public static GuideTable MissingRatingsTable { get; } = new(
        ["Not showing", "Fix"],
        [
            new("IMDb ratings", ["Add an OMDb key or the IMDb pack."]),
            new("TMDB ratings", ["Add a TMDB key."]),
            new("IMDb or TMDB, with both set up", ["Turn on IMDb ratings or TMDB ratings: in Settings > Ratings for title pages, search and the episode graph, in Settings > Title cards for cards."]),
            new("Ratings on Home, Movies or Shows", ["In Settings > Title cards, under Show ratings in, turn on Continue watching, Recently added, Movies or Shows."]),
            new("An episode's rating", ["See Fix episode ratings."]),
        ],
        [12, 20]);

    public static IReadOnlyList<GuideArticle> Articles { get; } =
    [
        new(GuidePage.Folders, "Getting started", "Add folders",
            null,
            [
                new(null,
                [
                    "In Folders, click Add folder (the folder icon at the top right).",
                    "Pick a folder with movies or shows. Subfolders are included.",
                    "With an addon for other videos, choose what the folder holds: Movies and shows or Other media.",
                    "Wait for the scan in the status bar to finish.",
                ], Numbered: true),
                new("A folder's buttons", [], Table: new(
                    ["Button", "What it does", "Progress and edits"],
                    [
                        new("Locate…", ["Points the folder to where it was moved or copied.", "Kept"]),
                        new("Disable", ["Takes the folder's titles out of the library. Enable brings them back.", "Kept"]),
                        new("Remove", ["Takes the folder's titles out of the library. A title with no other files moves to the Archive, or is deleted while Move to Archive when files are deleted is off.", "Resume positions, fixed matches and file edits deleted; watch history, title names, posters and collections kept unless the title is deleted"], FallbackIcon: "IconRemoveFromLibrary"),
                    ],
                    [8, 18, 8])),
                new("Ignored",
                [
                    "Under a folder: lists its folders with no video, its files marked Not a movie or show, its camera videos, and its trailers and extras.",
                    "Move (the folder with an arrow): asks for another folder and moves the item there.",
                    "Delete (the bin): asks, then sends the item to the Recycle Bin.",
                    "Add back (on a file): identifies it again. An extra then stays in the library.",
                ]),
                new("Notes",
                [
                    "Files are rescanned at every start and while the app is open.",
                    "Titles on an unplugged drive keep their progress and edits.",
                    "Move to Archive when files are deleted (Settings > Archive): moves a title whose files are gone to the Archive. While it is off, the title stays in the library as missing; removing its folder or choosing Delete from disk deletes it with its watch history.",
                    "How files are named decides how they are matched: see Matching rules.",
                ]),
            ],
            new("Open Folders", MainWindowViewModel.FoldersPage)),

        new(GuidePage.Home, "Your library", "Home",
            null,
            [
                new(null,
                [
                    "Continue watching: titles you stopped at least 3 minutes in, or 5% into a video under an hour, and the next episode of a show after you finish one.",
                    "Recently added: titles most recently added to the library.",
                    "Upcoming (when a show in the library has a new episode soon): the next episode of each show, up to 14 days ahead.",
                    $"{Shortcuts.ContinueBack.KeysText} and {Shortcuts.ContinueNext.KeysText} page through Continue watching, {Shortcuts.RecentBack.KeysText} and {Shortcuts.RecentNext.KeysText} through Recently added, {Shortcuts.UpcomingBack.KeysText} and {Shortcuts.UpcomingNext.KeysText} through Upcoming.",
                    "List, Tiles (icons beside the heading of a full Continue watching or Recently added list): show the list as rows or as posters. Each list keeps its choice.",
                    "Reset episode progress, Reset show progress (right-click a show's Continue watching card): the episode or the whole show becomes unwatched.",
                    "Remove from Continue watching (right-click a Continue watching card): takes the title off the list until you play it again.",
                    "Remove from Recently added (right-click a Recently added card): takes the title off the list until a new file of it is added.",
                ]),
            ],
            new("Open Home", MainWindowViewModel.HomePage)),

        new(GuidePage.Browse, "Your library", "Movies and shows",
            null,
            [
                new("Find a title",
                [
                    "Search title: narrows the page by name.",
                    "Filters: watched state, genre, actor, director or creator, decade, rating, length, language, and a vote count range (From, To) once titles have IMDb or TMDB votes.",
                    "More filters (in Filters): country, age rating, studio or network, writer, producer, movie series, a show's status and keyword, each once a title on the page has one.",
                    "Find online (in Filters): lists TMDB's movies or shows with the same filters. Needs a TMDB key.",
                    "Save as collection (in Filters, once a filter is on or a title is typed): makes a collection of the matches and adds new ones to it.",
                    "Show hidden (in Filters): adds the titles you hid to the page.",
                    "Sort menu: name, year, date added or Custom. In Custom, drag a poster to a new place.",
                ]),
                new("Change titles", ["Rename and Hide leave the files as they are.", "Delete from disk: lists the files, asks, then moves them to the Recycle Bin when Windows allows it (network, removable or oversized files may be deleted permanently)."],
                    Table: new(
                        ["Action", "Mouse", "Keyboard"],
                        [
                            new("Open a title's menu", ["Right-click its poster", Shortcuts.Menu.KeysText]),
                            new("Select several", [$"{Shortcuts.Select.KeysText}, or press and hold a poster", "None"]),
                            new("Select a range", [Shortcuts.SelectRange.KeysText, "None"]),
                            new("Select every title shown", ["None", Shortcuts.SelectAll.KeysText]),
                            new("End the selection", ["None", Shortcuts.EndSelection.KeysText]),
                            new("Go back", ["Back, or the mouse's back button", $"{Shortcuts.Leave.KeysText}, {Shortcuts.Back.KeysText}"]),
                            new("Go forward", ["The mouse's forward button", Shortcuts.Forward.KeysText]),
                        ],
                        [12, 14, 12])),
                new("A title's page",
                [
                    "Click a poster to open its title's page.",
                    "Episode graph: a show's seasons as a grid, coloured by rating or progress.",
                    "Episode list (below the graph): click an episode's picture or Play to watch it. The eye marks it watched. More actions (⋯) opens the episode's menu.",
                    "In your own library, an episode with no picture from TMDB shows a frame of its file, when Windows can play the format.",
                    "Show episode frames on a show's page (Settings > Anti-spoiler): turn it off to hide the pictures in the episode list.",
                    "Refresh: fetches the title again from its source.",
                    "Ratings: click one to open the title on IMDb or TMDB in your browser.",
                    "Genres, names, studios, networks, countries and keywords: click one to list its titles.",
                    "Movies, Shows (Settings > Title page): choose what each kind of page lists, such as writers, producers, keywords or a link to the trailer.",
                    "Show all (above the cast): lists the whole cast. A show's cast starts with the actors in the most episodes.",
                    "More like this (at the bottom, when the library has similar titles): picked by shared people, genres and keywords. The rest of a movie series comes first.",
                    "View full size, Save poster (right-click the poster): shows it large, or saves the picture to your PC.",
                    "Point at an actor's name to see their photo.",
                    "Change picture (right-click an actor's name): uses a picture from this PC for that person on every title. Only this PC shows it. Reset picture removes it.",
                ]),
                new("Posters from the files",
                [
                    "A title whose source has no poster shows the first of these: <file name>-poster.jpg or <file name>.jpg beside a movie, then poster.jpg, folder.jpg, cover.jpg, movie.jpg or show.jpg in the movie's or show's own folder, then the cover stored inside the video file. A movie's folder picture is used only when no other title is in the folder, a show's only when no other show is.",
                    ".jpeg, .png and .webp pictures work too.",
                ]),
            ],
            new("Open Movies", MainWindowViewModel.MoviesPage)),

        new(GuidePage.Collections, "Your library", "Collections",
            null,
            [
                new("From a title",
                [
                    "Right-click a title, or a selection, and choose Add to collection.",
                    "Pick a collection, or choose New collection and name it.",
                ], Numbered: true),
                new("From the Collections page",
                [
                    "Open a collection and choose Add titles.",
                    "Type a name, then click each title to add it. Click it again to take it out.",
                    "Choose Done.",
                ], Numbered: true),
                new("Auto-add",
                [
                    "Auto-add (in a collection): opens the filters Movies and Shows have. Library titles that match are in the collection, and leave it when they no longer match.",
                    "Titles you add yourself stay, whether they match or not.",
                    "A match you take out stays out. To put it back, choose Add titles and click it.",
                    "Clear (in Auto-add): turns Auto-add off and takes its matches out.",
                ]),
                new("By dragging",
                [
                    "On Movies or Shows, drag a title onto a collection's name in the strip that appears. Selected titles go together.",
                    "In the Custom sort, drag a poster to a new place.",
                ]),
                new("Folder colour and picture",
                [
                    "Right-click a collection and open Customization. Choose photo takes a picture file, and Choose drawing one of the app's own pictures. Choose poster from collection appears when a title in the collection has a poster.",
                    "Folder colour: choose the colour of this collection's tile. Choose Use default to go back to the colour under Settings > Title cards > Collection tiles.",
                ]),
                new("Notes",
                [
                    "A title can be in several collections, and stays on Movies or Shows.",
                    "A title you add goes to the end of the collection. Auto-add matches come after it, newest first, until you drag them.",
                    "Saved titles can be added too. A collection lists them under Saved until their files are in your library.",
                    "Titles that move to the Archive stay in their collections, marked Archived.",
                    "Deleting a collection keeps its titles.",
                    "Each person watching a shared library has their own collections, the same on all their devices.",
                ]),
            ],
            new("Open Collections", MainWindowViewModel.CollectionsPage)),

        new(GuidePage.Archive, "Your library", "Archive",
            "Titles that are no longer in your library, with their watch history.",
            [
                new("Moving to the Archive",
                [
                    "While Move to Archive when files are deleted (Settings > Archive) is on, a title whose files are deleted moves to the Archive. Titles on an unplugged drive stay in the library.",
                    "Move to Archive (a card's menu or a title's page): moves a title that still has its files. They stay on the disk.",
                ]),
                new("Leaving the Archive",
                [
                    "A title goes back to the library when a new file for it is found.",
                    "Back to library (a card's menu or a title's page): appears when the title still has a file.",
                    "Remove from Archive (a card's menu or a title's page): deletes the title with its watch history. It appears when the title has no files. A title in Saved or in a collection keeps its watch history.",
                ]),
                new("Notes",
                [
                    "On disk (on a card): the title's files are still there.",
                    "41 of 121 (on a show's card): the episodes watched, of those that have aired.",
                    "People watching your shared library don't see archived titles.",
                ]),
            ],
            new("Open Archive", MainWindowViewModel.ArchivePage)),

        new(GuidePage.Watchlist, "Your library", "Saved",
            null,
            [
                new(null,
                [
                    $"Press {Shortcuts.Search.KeysText} and type the title.",
                    "Open it from the online results and choose Save.",
                ], Numbered: true),
                new("Notes",
                [
                    "The list works offline.",
                    "A title is marked Downloaded once its files are in your library.",
                    "Remove from Saved (a card's menu or a title's page): takes the title off the list.",
                    "Remove movies and Remove shows (Settings > Saved): choose when a title leaves the list by itself.",
                    "When started and When watched count plays after the title was saved. A show is watched once all its episode files are.",
                ]),
            ],
            new("Open Saved", MainWindowViewModel.WatchlistPage)),

        new(GuidePage.OtherMedia, "Your library", "Other media",
            "Home videos, clips and other videos that are no movies or shows. Needs an addon for them.",
            [
                new("Add videos",
                [
                    "A folder of videos: in Folders, click Add folder, pick it and choose Other media.",
                    "A folder already in the library: in Folders, choose Other media in the list beside it. Videos you add to the folder later go there too.",
                    "Single videos, or a folder inside a library folder: choose Not a movie or show. See Fix a match.",
                    "Videos with a name only a camera or phone gives, such as IMG_0412.MOV or GOPR0042.MP4, go there by themselves.",
                ]),
                new("Groups",
                [
                    "Videos of one folder start as a group.",
                    "New group (the folder icon at the top right): makes an empty group.",
                    "Add to group, Remove from group (right-click a video, or select several): moves videos between groups. The files stay where they are.",
                    "Delete group (right-click a group): the videos stay in Other media.",
                ]),
                new("Videos",
                [
                    "Click a video to play it, or to resume it where you stopped.",
                    "Search videos: finds videos by their name or their group's.",
                    "Rename (right-click a video): changes the name in the app. Leave it empty to go back to the file's name.",
                    "Change picture (right-click a video or a group): choose a moment of the video, one of the app's pictures or a photo.",
                    "Move to Movies and shows (right-click a video or a group): identifies the videos as movies or shows.",
                ]),
            ],
            new("Open Folders", MainWindowViewModel.FoldersPage)),

        new(GuidePage.Search, "Your library", "Search",
            $"{Shortcuts.Search.KeysText} searches your library and online.",
            [
                new(null,
                [
                    "Library titles show at once, offline too.",
                    "Movies and Shows: titles in your library, always listed first.",
                    "Other sections: Online movies, Online shows, People, Genres, Decades, Movie series, Studios and networks, Countries and Keywords. The one that matches best comes first.",
                    "Show N more (under a section): lists the rest of the section.",
                    "Results tagged Library, and those under Archive, open the title's own page. Other titles open their online page.",
                    "Click a person, genre, movie series, studio, network, country, keyword or decade such as \"90s\" to list its titles.",
                    "Library (on that page): its titles in your library. Online: its other TMDB titles. Needs a TMDB key.",
                    "Filters on that page also narrow Online. With a movie series, writer, producer or show status filter, Online lists only titles you saved.",
                    "On a person's page, Voice-over marks a voice part; Director, a title they only directed.",
                    "Main character (on an actor's page): one of the first three names in a movie's cast, or in at least a third of a show's episodes. When the show's length isn't known, 10 episodes or more.",
                    "Secondary character (on an actor's page): a smaller part. A part whose size isn't known shows under neither filter.",
                    "Filters set on a person's, genre's or decade's page stay on for the next such page you open within 30 minutes of leaving it.",
                    "Type > (the greater-than sign) at the start to list commands, such as Rescan library. Words after it narrow the list.",
                    $"Search movies, Search shows, Search people (commands): list only movies, shows or people until you press {Shortcuts.ClearSearch.KeysText}, or {Shortcuts.RemoveFilter.KeysText} in an empty box.",
                    "An empty box lists your last 20 searches.",
                    "A search stays in the box for 5 minutes after you close it.",
                ]),
                new("Notes",
                [
                    "Online results need a TMDB or OMDb key, or Wikidata and Wikipedia turned on in Settings > Sources. Wikidata finds whole words only: batman, not batm.",
                ]),
            ],
            new("Open search", SearchTarget)),

        new(GuidePage.Matching, "Matching", "Matching rules",
            "Each video file is matched by the first of these it has:",
            [
                new(null,
                [
                    "An id tag in the file or folder name: [tmdbid-123] or [imdbid-tt0123456].",
                    "An nfo file with a TMDB or IMDb id: a movie's own .nfo, or movie.nfo or tvshow.nfo in its folder or up to two folders above.",
                    "A TMDB or IMDb id stored inside the video file.",
                    "The title and year in the name, searched online. A result that clearly beats the others is matched; otherwise the file waits in Needs review.",
                    "The title stored inside the file, or its show, season and episode, searched the same way when the name gives no match. A title with a website address in it is skipped.",
                ], Numbered: true),
                new("Examples", [], Table: new(
                    ["File", "Matched as"],
                    [
                        new("Dune (2021).mkv", ["Dune, the 2021 movie"]),
                        new("Dune [tmdbid-438631].mkv", ["The movie with TMDB id 438631"]),
                        new("Lost.S01E05.720p.mkv", ["Lost, season 1, episode 5"]),
                        new("Lost 1x05.mkv", ["Lost, season 1, episode 5"]),
                        new("Lost\\Season 2\\E03.mkv", ["Lost, season 2, episode 3"]),
                        new("Lost\\E03.mkv", ["Lost, season 1, episode 3"]),
                        new("Lost.S01E01-E02.mkv", ["Lost, season 1, episodes 1 and 2"]),
                    ],
                    [14, 14])),
                new("Notes",
                [
                    "Files wait until you add a TMDB or OMDb key, or turn on Wikidata and Wikipedia in Settings > Sources.",
                    "With Wikidata, an episode goes by the season and number in its file's name. A key added later brings the episode names.",
                    "With both keys, OMDb finds titles while TMDB's request limit is reached or its key is rejected.",
                    "Tags also work as tmdb-123 or imdbid=tt0123456, in (), [] or {}.",
                ]),
            ]),

        new(GuidePage.FixMatch, "Matching", "Fix a match",
            null,
            [
                new("Needs review",
                [
                    "Open Needs review, at the bottom of the sidebar. It shows while files wait.",
                    "Choose Play on a row to see what the file is. No progress is saved.",
                    "Choose Use this beside the right title. Or choose Search titles, and pick it in the Fix match window.",
                ], Numbered: true),
                new("A wrong match",
                [
                    "On the title's page, open More actions (⋯) and choose Fix match. Or right-click its poster.",
                    "In the Fix match window, search for the right title, select it and choose Use this.",
                ], Numbered: true),
                new("Leave unmatched",
                [
                    "In Needs review, Leave unmatched puts a file under Other files on its show. Choose Keep separate to remove it from the show. Files without a known title go to Movies or Shows under their file name.",
                    "Choose Keep under this show on a suggestion or in Fix match to skip episode matching. To assign an episode later, right-click the file and choose Set episode.",
                    "In the Leave unmatched dialog, tick Don't ask again for this show to give the show's other files the same answer for a while.",
                    "The file isn't identified again. To match it later, use Fix match on its page or card.",
                ]),
                new("Not a movie or show",
                [
                    "For a sample, a clip or another stray file: choose Not a movie or show in More actions (⋯), in a poster's menu, or on its row in Needs review.",
                    "For a whole folder: choose the folder in the dialog that opens. Videos you add to it later stay out too.",
                    "For many files in Needs review: choose Not movies or shows beside their folder's name, or tick the files and choose it in the bar at the bottom.",
                    "The files stay out of the library. To identify them again, choose Add back on their row under Ignored in Folders, or change the type of a folder there to Movies and shows.",
                    "With an addon for other videos, the dialog also offers Other media, a page to play them from.",
                ]),
                new("Trailers and extras",
                [
                    "Videos in a folder named Trailers, Extras, Featurettes, Behind the Scenes, Deleted Scenes or Interviews, or named like Heat-trailer.mkv, stay out of Movies and Shows.",
                    "The page of their movie or show lists them under Extras. Playing one saves no progress.",
                    "If a movie or an episode was taken for an extra, choose Add back on its row under Ignored in Folders.",
                ]),
                new("Match folder",
                [
                    "In Needs review, pick a show for an episode. The Match folder dialog lists the other files in its show folder, with the episode each would get.",
                    "A file named for another show stays in Needs review.",
                    "Untick a file to leave it in Needs review, then choose Match.",
                    "This file only: matches just the file you picked.",
                    "With every file ticked, files added to that folder later follow the pick too.",
                ]),
                new("Notes",
                [
                    "Until you review a file, only Needs review lists it. People you share with don't see it.",
                    "Fix match on a show's page or card applies to the other episodes of its show folders, including ones added later.",
                    "In the Fix match window, the search also takes a year after the title (Heat 1995). Press the Up or Down arrow key to select a title, then Enter to use it.",
                    "Match automatically, in the Fix match window: drops your pick and identifies the files again.",
                    "Fixing a match needs the internet, and a source of titles in Settings > Sources.",
                ]),
            ],
            new("Open Needs review", MainWindowViewModel.ReviewPage)),

        new(GuidePage.Ratings, "Ratings", "Rating sources",
            null,
            [
                new("Missing ratings", [], Table: MissingRatingsTable),
                new("In Settings",
                [
                    "IMDb ratings, TMDB ratings (Ratings, with both set up): which ratings title pages, search and the episode graph show. Cards have their own switches under Title cards > Ratings on cards.",
                    "Icon (Ratings, beside each source): marks that source's ratings with its logo.",
                    "Colour icons (Ratings, appears while an icon is on): draws the IMDb and TMDB logos in their brand colours, on cards too.",
                    "Show TMDB first (Ratings, appears while both ratings are on): puts TMDB's rating before IMDb's, on cards too.",
                    "Show vote counts (Ratings): adds the number of votes to ratings on title pages and in search.",
                    "Episode graph ratings (Ratings): choose a source. Auto follows the order on cards and fills gaps from the other source.",
                    "Wikidata and Wikipedia (Sources): finds titles, cast and descriptions without a key.",
                    "IMDb pack (Sources): Download to get IMDb's ratings. Update to get newer ones. Ratings saved in the library stay when you remove the pack.",
                ]),
            ],
            new("Open Settings", MainWindowViewModel.SettingsPage)),

        new(GuidePage.EpisodeRatings, "Ratings", "Fix episode ratings",
            "In Settings > Sources, under IMDb pack, click Download first.",
            [
                new("Find the episodes",
                [
                    "On the show's page, the episodes with no rating are listed above the graph.",
                    "Point at a blank cell to read why it has no rating. A pencil marks a score you entered.",
                ], Picture: GuidePicture.EpisodeGraph),
                new("Find the score",
                [
                    "In Status (click the status bar), find the show's entry.",
                    "Click IMDb episode list or TMDB episode list. The season's page opens in your browser.",
                    "Note the episode's rating out of 10.",
                ], Numbered: true),
                new("Enter the score",
                [
                    "Right-click the episode in a graph or the episode list and choose Edit rating. If the menu lists IMDb and TMDB, pick the one you looked up.",
                    "Type a score from 1 to 10 and click Save.",
                ], Numbered: true),
                new("Notes",
                [
                    "The episode is no longer counted as missing, on the show's page or in Status.",
                    "Reset rating, in the episode's menu: brings back the provider's score.",
                    "Settings > Edited ratings lists every score you entered. Reset to puts back the provider's score; Check providers asks IMDb and TMDB again.",
                ]),
            ]),

        new(GuidePage.MyRatings, "Ratings", "My ratings",
            "Your own ratings from 1 to 100. Needs an addon for them.",
            [
                new("Rate",
                [
                    "On a title's page: click the stars, or type a number beside them.",
                    "On a poster: right-click it and choose Rate.",
                    "An episode: click the star in its row, or choose Rate in its menu. Rate episodes (Settings > Ratings) turns both off.",
                ]),
                new("Find rated titles",
                [
                    "My ratings (in the sidebar): lists every title and episode you rated, also ones no longer in the library.",
                    "My rating (in Filters): shows the titles you rated, rated at least a number, or didn't rate.",
                    "My rating (in the sort menu): puts your highest ratings first.",
                    "My rating (Settings > Title cards): shows your rating on posters.",
                ]),
            ],
            new("Open Addons", MainWindowViewModel.AddonsPage)),

        new(GuidePage.Players, "Watching", "Players and progress",
            null,
            [
                new(null,
                [
                    "Open Settings.",
                    "Under Player, pick a player, or choose Other program… for any other.",
                ], Numbered: true),
                new("Player capabilities", [], Table: PlayerTable),
                new("Built-in player",
                [
                    "Close to tray (title bar of the main window): the film plays on in its own window. Quitting ReelCabin ends it.",
                    "Ends at (in the row of controls): the time the film ends without its credits. Click it to count them in.",
                    "Audio and subtitles (in the row of controls): a track you pick is kept for the movie or show. To add a subtitle file, choose Add file… or drop the file on the picture.",
                    "Show after skipping back (in Audio and subtitles, while subtitles are off): skipping back turns them on until the place you skipped from.",
                    "Next episode: appears when the credits start, or 90 seconds before the end when their start isn't known.",
                    "Quality (on a film from a shared library): shows when the sharing PC has an addon that converts video, unless the file is already small. Auto picks once, when the film starts or when you choose it.",
                    "Mini player (in the row of controls, or in More): a small window that stays on top of other programs. Double-click it to go back.",
                    "More (the three dots, or right-click the picture): audio, subtitles, chapters, picture fit, sleep timer, playback info and other players.",
                    "Credits start here (in More, on the PC with the files): sets where the credits start in this file.",
                    "Keys: see Settings > Shortcuts.",
                ]),
                new("Notes",
                [
                    "Opened yourself (table column): turn on Follow players you start yourself in Settings > Playback > Other players. That section also lists each player's setup.",
                    "Other program: ReelCabin asks whether you finished when it closes.",
                ]),
                new("Progress",
                [
                    "Play: resumes where you stopped, or starts the next episode.",
                    "A file counts as watched at 90% of its length.",
                    "Mark watched, Mark unwatched: set it by hand for an episode, a show or a selection.",
                    "Reset progress (right-click a card or an episode, or More actions on a title's page): forgets that it was watched and where you stopped.",
                    "Progress is kept offline, when a file moves and when its drive is unplugged.",
                ]),
            ],
            new("Open Settings", MainWindowViewModel.SettingsPage)),

        new(GuidePage.Share, "Sharing", "Share your library",
            "ReelCabin has to stay running on your PC while others watch. Close to tray, in the title bar, keeps it running.",
            [
                new(null,
                [
                    "In Sharing, turn sharing on. The first time, Windows asks to let ReelCabin add a firewall rule for Private networks: choose Yes.",
                    "Choose Add person and pick the folders they may see.",
                    "On your network: choose Add nearby device on their row and give them the 6-digit code. Anywhere else: choose New invite and send it.",
                ], Numbered: true),
                new("Notes",
                [
                    "An invite works once and lasts 24 hours. A code lasts 10 minutes.",
                    "For an invite used outside your home, enter your public address in Sharing > Connection and forward the port on your router.",
                    "Each person has their own progress and uses your keys.",
                ]),
            ],
            new("Open Sharing", MainWindowViewModel.SharingPage)),

        new(GuidePage.Join, "Sharing", "Join a shared library",
            "Both PCs need ReelCabin.",
            [
                new("On the same network",
                [
                    "Ask the owner to choose Add nearby device on their Sharing page. A 6-digit code appears.",
                    "In Sharing, under Join a shared library, choose Connect, then Find on this network.",
                    "Pick the library, type the code and choose a password.",
                ], Numbered: true),
                new("From anywhere else",
                [
                    "Ask the owner for an invite.",
                    "In Sharing, under Join a shared library, choose Connect and paste the invite.",
                    "Choose a password.",
                ], Numbered: true),
                new("Notes",
                [
                    "You need no key of your own.",
                    "Settings > Account: change your password or sign out.",
                    "Use this PC's library, in Settings: returns to your own library.",
                ]),
            ],
            new("Open Sharing", MainWindowViewModel.SharingPage)),

        new(GuidePage.WatchTogether, "Sharing", "Watch together",
            "Everyone connected to a shared library can watch one file at once, each in their own player.",
            [
                new(null,
                [
                    "On a title's page, choose Watch together beside Play. For an episode, right-click it and choose Watch together.",
                    "The others open the watching tag in the top bar and press Join.",
                    "When everyone is Ready, the host presses Start.",
                ], Numbered: true),
                new("Room controls", [], Table: new(
                    ["Button", "Who has it", "What it does"],
                    [
                        new("Playback controls: …", ["Host", "Switches who can play, pause and seek between Anyone and Host only."]),
                        new("Manage participant (⋯ beside a name)", ["Host", "Restricts playback controls or blocks an account from the room."]),
                        new("Continue", ["Host", "Plays on without someone whose player stalled."]),
                        new("Next episode", ["Host", "Opens the next episode for everyone, paused at its start."]),
                        new("Leave", ["Everyone", "Leaves the room. The player stays open."]),
                    ],
                    [8, 6, 18])),
                new("Notes",
                [
                    "Supported players: the Watch together column on Players and progress. A phone uses its built-in player.",
                    "Someone who joins later opens the file where the others are.",
                    "In the built-in player, a room's film plays at normal speed.",
                    "If the host leaves, the person in the room longest becomes host.",
                    "Chat: press Chat in the built-in player's row of controls. On the phone, tap the room's status at the top of the player, then Chat. Messages are deleted when the room ends.",
                    "Chat over the video (Settings > Playback): shows new messages over the film for a few seconds.",
                    "Close the library window to send it to the tray. Open Watch together from the tray menu to return to the room.",
                    "Turning sharing off ends every room.",
                ]),
            ],
            new("Open Home", MainWindowViewModel.HomePage)),

        new(GuidePage.Android, "Sharing", "Android app",
            "Phones and tablets with Android 10 or newer join a shared library with the ReelCabin app.",
            [
                new("Install",
                [
                    "On the phone, open github.com/feluminais/ReelCabin/releases and pick the newest release whose tag starts with android-v.",
                    "Download reelcabin-<version>.apk. If Android refuses to install it, use the armeabi-v7a one.",
                    "Open the file, allow the browser to install apps, then choose Install.",
                ], Numbered: true),
                new("Pair",
                [
                    "On the PC, in Sharing, choose Add person, then Add nearby device on their row.",
                    "On the phone, tap your library under Nearby, type the code and choose a password.",
                ], Numbered: true),
                new("Players on the phone", ["Settings > Player, on the phone: Built-in, Third-party player or Ask each time."], Table: new(
                    ["Player", "Where you stopped"],
                    [
                        new("Built-in", ["Saved. Needed for Watch together."]),
                        new("VLC, mpv-android, MX Player, Just Player, Next Player", ["Saved"]),
                        new("Another player", ["The app asks whether you finished."]),
                    ],
                    [16, 14])),
                new("Built-in player on the phone",
                [
                    "Ends at (above the seek bar): the time the film ends. When the start of the credits is known, tap it to leave them out or count them in.",
                    "Next episode: appears when the credits start, or 90 seconds before the end when their start isn't known.",
                    "Quality (the height in the bottom row, such as 1080p): shows when the sharing PC has an addon that converts video, unless the film is downloaded or its file is already small. Auto picks once, when the film starts or when you choose it.",
                    "Test speed (in Quality): measures the connection and marks the quality that fits it as Recommended.",
                    "Quality and connection (Settings > Playback): shows Quality in the player. Quality on the home network, Quality away from home (under it, while it's on): the quality films start at.",
                ]),
                new("Find a title",
                [
                    "Director, Year, Years (in Search): type a director, a year or two years, then tap Add. Tap Browse results to see every match on one page.",
                    "Filters (on Movies, Shows and a page of results): watched state, genre, actor, director or creator, decade, rating, length, language.",
                ]),
                new("Saved",
                [
                    "Tap a title in Search that isn't in the library, then Save. Saved titles are on Home and the Saved page.",
                    "Remove from Saved: press and hold a saved title, or open the three-dot menu on its page.",
                    "Each person has their own Saved list. The owner's phone shows the owner's list.",
                ]),
                new("Collections and progress",
                [
                    "Press and hold a poster: Add to collection, Reset progress (once the title is watched or started), Remove from Continue watching or Remove from Recently added (on that row of Home) or Remove from collection (in a collection).",
                    "Collections (bottom of Home): press and hold a collection for Rename collection, Folder colour and Delete collection. Tap the Collections heading for New collection.",
                    "Add titles (in a collection): tap a title to add it. Tap it again to take it out.",
                    "Auto-add: set it in ReelCabin on a PC. Its matches show on the phone too.",
                    "Reorder (on the Collections page and in a collection, while Sort is Custom): press and hold an item and drag it, then tap Done.",
                    "Without a connection, collections open as they were last loaded and can't be changed.",
                ]),
                new("A title's page",
                [
                    "Episode ratings (on a show): opens every episode's rating. Tap one for its votes, air date and description.",
                    "Media info (in the three-dot menu): the file's size, format and tracks. Video details and embedded tracks need ffprobe on the owner's PC.",
                    "Set audio & subtitles (in the three-dot menu): what the built-in player starts this title with. Kept on the phone.",
                ]),
                new("Notes",
                [
                    "Away from your network, send an invite instead. The phone takes it under Paste the invite.",
                    "Download (on a movie or episode): saves a copy on the phone when the person's Can download switch, in Sharing, is on. Play it offline from Downloads. Turning Can download off blocks new downloads; copies already saved stay on the phone.",
                    "Download quality (after you tap Download, when the sharing PC has an addon that converts video): choose Original or a smaller copy. The PC makes the copy before the download starts.",
                ]),
            ],
            new("Open Sharing", MainWindowViewModel.SharingPage)),

        new(GuidePage.Settings, "Settings", "Settings and updates",
            null,
            [
                new(null,
                [
                    "Theme, UI size (Display), Tile size (Title cards): set the look.",
                    "In Low-spec mode, choose No animations or shadows, Disable smooth scrolling, or Use less memory for posters. You can turn on more than one.",
                    "Don't sleep while (Performance): keeps the PC awake in the cases you turn on.",
                    "Detect when credits start (Playback): reads the MKV files of your library in the background, while nothing plays.",
                    "Close to tray (title bar): keeps the app running without a window, so sharing continues.",
                    "Ask again (Display, shown after you tick Don't ask again): brings those questions back.",
                    "Check for new versions (About): tells you in the status bar when a newer version is out. You install it yourself.",
                    "Library, settings and keys are kept in %LOCALAPPDATA%\\ReelCabin.",
                ]),
            ],
            new("Open Settings", MainWindowViewModel.SettingsPage)),

        new(GuidePage.Addons, "Settings", "Addons",
            "An addon is an .rcmod file that adds a feature.",
            [
                new(null,
                [
                    "In Addons, click Add addon (the plus at the top right).",
                    "Pick the file.",
                    "Choose Add. The addon gets full access to this PC, so only add one from someone you trust.",
                ], Numbered: true),
                new("An addon's buttons", [], Table: new(
                    ["Button", "What it does"],
                    [
                        new("Disable", ["Stops the addon. Enable starts it again."]),
                        new("Remove", ["Deletes the addon's file and its settings."], FallbackIcon: "IconRemoveFromLibrary"),
                    ],
                    [8, 26])),
                new("Notes",
                [
                    "Update an addon: add the newer file. It replaces the old one.",
                    "Open addons folder (the folder icon at the top right): shows the addon files. One you put there yourself is listed after a restart and stays disabled until you choose Enable.",
                    "Stopped working (on an addon's row): choose Enable to start it again.",
                    "Addons run on the PC that holds the library. A PC that joined one has no Addons page.",
                ]),
            ],
            new("Open Addons", MainWindowViewModel.AddonsPage)),
    ];
}
