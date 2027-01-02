using System.Text.Json.Serialization;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Players;
using ReelCabin.Core.Remote;

namespace ReelCabin.Core.Settings;

public sealed record AppSettings
{
    public string? TmdbKey { get; init; }

    /// <summary>Which rating is shown first when both sources are at hand. With one, that one's rating is (<see cref="LeadRating"/>).</summary>
    public RatingSource RatingSource { get; init; } = RatingSource.Imdb;

    /// <summary>
    /// The OMDb API key. With a TMDB key as well it adds IMDb ratings. On its own, titles, posters and episodes come
    /// from OMDb too.
    /// </summary>
    public string? OmdbKey { get; init; }

    /// <summary>
    /// Titles may be looked up at Wikidata and Wikipedia, which need no key. Off until someone chooses to start without
    /// one: nothing is sent there before.
    /// </summary>
    public bool Wikidata { get; init; }

    [JsonIgnore]
    public bool HasTmdbKey => !string.IsNullOrWhiteSpace(TmdbKey);

    [JsonIgnore]
    public bool HasOmdbKey => !string.IsNullOrWhiteSpace(OmdbKey);

    /// <summary>
    /// IMDb's ratings file is loaded on this PC (<see cref="Metadata.Imdb.ImdbDataset"/>), so IMDb ratings come without
    /// an OMDb key and without requests.
    /// </summary>
    public bool ImdbData { get; init; }

    /// <summary>IMDb ratings can be had: through an OMDb key, from the loaded file, or both.</summary>
    [JsonIgnore]
    public bool HasImdbRatings => HasOmdbKey || ImdbData;

    /// <summary>The sources that can be asked for a title.</summary>
    [JsonIgnore]
    public TitleSource SourcesOn =>
        (HasTmdbKey ? TitleSource.Tmdb : TitleSource.None) | (HasOmdbKey ? TitleSource.Omdb : TitleSource.None)
        | (Wikidata ? TitleSource.Wikidata : TitleSource.None);

    /// <summary>The service titles are found with: TMDB or OMDb by the key that is set, else Wikidata while it is on. Null when none is.</summary>
    [JsonIgnore]
    public ApiService? TitleService =>
        HasTmdbKey ? ApiService.Tmdb : HasOmdbKey ? ApiService.Omdb : Wikidata ? ApiService.Wikimedia : null;

    [JsonIgnore]
    public bool CanFindTitles => TitleService is not null;

    /// <summary>Which ratings are shown. <see cref="VisibleRatings"/> is what applies.</summary>
    public RatingVisibility Ratings { get; init; } = new();

    /// <summary>
    /// The switches that apply: a source can be switched off only with both sources at hand (a TMDB key, and IMDb
    /// ratings by key or file), where there is another to show, and not on a viewer's PC, which shows what the owner's
    /// keys bring. With one source, only its icon can be off.
    /// </summary>
    [JsonIgnore]
    public RatingVisibility VisibleRatings
    {
        get
        {
            var viewer = Mode == AppMode.Server;
            if (!viewer && HasTmdbKey && HasImdbRatings) return Ratings;

            var sourcesOn = Ratings with { Tmdb = true, Imdb = true, CardTmdb = null, CardImdb = null };
            if (viewer || HasTmdbKey == HasImdbRatings) return sourcesOn;

            return HasTmdbKey ? sourcesOn with { ImdbIcon = true, PageImdbIcon = null } : sourcesOn with { TmdbIcon = true, PageTmdbIcon = null };
        }
    }

    /// <summary>
    /// The rating shown first on cards, which the library also sorts and filters by: with both sources the only one
    /// switched on for cards, else the chosen one. IMDb's without a TMDB key, TMDB's otherwise.
    /// </summary>
    [JsonIgnore]
    public RatingSource LeadRating => Lead(Ratings.CardsShowTmdb, Ratings.CardsShowImdb);

    /// <summary>The same as <see cref="LeadRating"/>, for title pages, search and the episode graph.</summary>
    [JsonIgnore]
    public RatingSource PageLeadRating => Lead(Ratings.Tmdb, Ratings.Imdb);

    private RatingSource Lead(bool tmdb, bool imdb) => HasTmdbKey && HasImdbRatings
            ? tmdb == imdb ? RatingSource : imdb ? RatingSource.Imdb : RatingSource.Tmdb
        : HasOmdbKey || (Wikidata && ImdbData) ? RatingSource.Imdb
        : RatingSource.Tmdb;

    /// <summary>Whose ratings colour the cells of the episode graph.</summary>
    public GridRatings GridRatings { get; init; } = GridRatings.Auto;

    /// <summary>The key guide was told not to open by itself again.</summary>
    public bool KeyReminderOff { get; init; }

    /// <summary>The questions answered with "Don't ask again" ticked.</summary>
    public SkippableQuestions SkippedQuestions { get; init; }

    /// <summary>A question or reminder was told not to come back.</summary>
    [JsonIgnore]
    public bool SkipsQuestions =>
        SkippedQuestions != SkippableQuestions.None || Sharing.CloseWindow != CloseWhileSharing.Ask || (KeyReminderOff && !CanFindTitles);

    /// <summary>The same settings with every such question and reminder back.</summary>
    public AppSettings AskAgain() => this with
    {
        SkippedQuestions = SkippableQuestions.None,
        Sharing = Sharing with { CloseWindow = CloseWhileSharing.Ask },
        KeyReminderOff = false,
    };

    /// <summary>Ask GitHub once a day whether a newer release exists.</summary>
    public bool CheckForUpdates { get; init; } = true;

    public string? DefaultPlayerId { get; init; }

    public PlaybackTracks PlaybackTracks { get; init; } = new();

    public string? CustomPlayerPath { get; init; }

    /// <summary>
    /// Follow an mpv, VLC or MPC-HC the viewer started without ReelCabin, when it was set up to listen (mpv's
    /// <c>input-ipc-server</c>, the web interface of the others), and record the progress of the library files it plays.
    /// </summary>
    public bool FollowOtherPlayers { get; init; } = true;

    /// <summary>In a watch-together room, what others write and do appears over the picture for a few seconds.</summary>
    public bool ChatBubbles { get; init; } = true;

    /// <summary>What the built-in player keeps from one film to the next.</summary>
    public PlayerSettings Player { get; init; } = new();

    /// <summary>Look in the background for where the closing credits of each video start.</summary>
    public bool FindCredits { get; init; } = true;

    /// <summary>The port of the web interface of the viewer's own MPC-HC or MPC-BE (their default).</summary>
    public int MpcWebPort { get; init; } = 13579;

    /// <summary>The port of the web interface of the viewer's own VLC.</summary>
    public int VlcWebPort { get; init; } = 8080;

    /// <summary>The password of the web interface of the viewer's own VLC. VLC asks for one, and without it VLC is not followed.</summary>
    public string? VlcWebPassword { get; init; }

    /// <summary>Full path to ffprobe.exe. Null uses the ffprobe that ships with the app, else looks "ffprobe" up on PATH.</summary>
    public string? FfprobePath { get; init; }

    public string ThemeId { get; init; } = "default";

    /// <summary>The size of text and controls, in percent of the default, on top of Windows' own display scaling.</summary>
    public int UiSizePercent { get; init; } = 100;

    /// <summary>The size of the poster cards in the grids and Home rows, in percent of the default. Null is 100.</summary>
    public int? PosterSizePercent { get; init; }

    /// <summary>How the Continue watching page lays out its titles.</summary>
    public ListLook ContinueWatchingLook { get; init; } = ListLook.List;

    /// <summary>How the Recently added page lays out its titles.</summary>
    public ListLook RecentlyAddedLook { get; init; } = ListLook.List;

    /// <summary>Text and posters step up in a wide window (UiSizes in the desktop app). Off keeps the chosen sizes at every width.</summary>
    public bool GrowWithWindow { get; init; } = true;

    /// <summary>The main window as it was last left. Null until it is resized or maximised: it then opens fitted to Home.</summary>
    public WindowSettings? Window { get; init; }

    /// <summary>The built-in player's window as it was last left. Null until it is resized or maximised.</summary>
    public WindowSettings? PlayerWindow { get; init; }

    /// <summary>Text too long for its card scrolls. Off, or with Windows animation effects off, it is cut short.</summary>
    public bool ScrollLongText { get; init; } = true;

    /// <summary>What a title's page shows.</summary>
    public TitlePageSettings TitlePage { get; init; } = new();

    /// <summary>The fields something uses: the title page shows them, or the library can be filtered by them.</summary>
    public TitleFields WantedFields(TitleKind kind) => TitlePage.Shown(kind) | FieldCatalog.Filters(kind);

    /// <summary>Show how many episodes of a show each actor appears in. Off hides the count to avoid spoilers.</summary>
    public bool ShowCastEpisodeCount { get; init; }

    /// <summary>Show a picture of each episode in a show's episode list.</summary>
    public bool ShowEpisodeFrames { get; init; } = true;

    /// <summary>Episodes can be rated in a show's episode list, while titles can be rated at all.</summary>
    public bool RateEpisodes { get; init; } = true;

    /// <summary>Show the total episode count on series poster tiles when it is known.</summary>
    public bool ShowSeriesEpisodeCounts { get; init; }

    /// <summary>When a title leaves Saved (the watchlist) by itself.</summary>
    public SavedRemovalSettings Saved { get; init; } = new();

    /// <summary>
    /// A title whose last file is deleted, or whose folder is removed, moves to the Archive with its watch history. Off,
    /// it stays in the library as missing when it was deleted outside the app, and is forgotten when it was deleted in it.
    /// </summary>
    public bool ArchiveDeleted { get; init; } = true;

    /// <summary>The color and blur of the collections' tiles. A collection can have its own.</summary>
    public CollectionLook CollectionTiles { get; init; } = new();

    /// <summary>Draw less, for a slow PC.</summary>
    public LowSpecSettings LowSpec { get; init; } = new();

    /// <summary>When the PC is kept from going to sleep.</summary>
    public KeepAwakeSettings KeepAwake { get; init; } = new();

    public SharingSettings Sharing { get; init; } = new();

    /// <summary>The modules on the Addons page, by their id.</summary>
    public IReadOnlyDictionary<string, AddonSettings>? Addons { get; init; }

    /// <summary>Whose library this PC shows. Unset until someone chooses. A PC that already has a library then stays local.</summary>
    public AppMode Mode { get; init; }

    /// <summary>The server this PC connects to as a viewer, or null if it has never joined one.</summary>
    public StoredConnection? Connection { get; init; }
}

/// <summary>A window's size, in device-independent pixels. Null when it was only maximised.</summary>
public sealed record WindowSettings
{
    public double? Width { get; init; }

    public double? Height { get; init; }

    public bool Maximized { get; init; }
}

/// <summary>
/// Low-spec mode and what it turns down. The parts keep their choice while the mode is off, so switching it back on
/// brings the same ones back.
/// </summary>
public sealed record LowSpecSettings
{
    public bool On { get; init; }

    /// <summary>Controls change at once, busy bars stand still, long text is cut short and surfaces cast no shadow.</summary>
    public bool StillMotion { get; init; } = true;

    public bool DisableSmoothScrolling { get; init; } = true;

    /// <summary>Posters are decoded at their size before Windows' display scaling, and fewer stay in memory.</summary>
    public bool LightPosters { get; init; } = true;

    /// <summary><see cref="StillMotion"/> applies.</summary>
    [JsonIgnore]
    public bool NoMotion => On && StillMotion;

    [JsonIgnore]
    public bool NoSmoothScrolling => On && DisableSmoothScrolling;

    /// <summary><see cref="LightPosters"/> applies.</summary>
    [JsonIgnore]
    public bool Light => On && LightPosters;
}

/// <summary>The fields a title's page shows, for movies and for shows. Null until someone changes them.</summary>
public sealed record TitlePageSettings
{
    public TitleFields? Movies { get; init; }

    public TitleFields? Shows { get; init; }

    public TitleFields Shown(TitleKind kind) => (kind == TitleKind.Movie ? Movies : Shows) ?? FieldCatalog.OnPage(kind);
}

/// <summary>When a saved title leaves the list by itself, for movies and for shows.</summary>
public sealed record SavedRemovalSettings
{
    public SavedRemoval Movies { get; init; }

    public SavedRemoval Shows { get; init; }

    public SavedRemoval For(Metadata.TitleKind kind) => kind == Metadata.TitleKind.Movie ? Movies : Shows;
}

/// <summary>
/// What takes a saved title off the list. Plays count only after it was saved; files count whenever they arrived. The
/// entry is hidden, not deleted, so a looser choice brings it back.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SavedRemoval>))]
public enum SavedRemoval
{
    Never,

    /// <summary>Its files are in the library.</summary>
    Downloaded,

    /// <summary>Any of it was played.</summary>
    Started,

    /// <summary>The movie is watched, or every episode of the show on disk is.</summary>
    Watched,
}

/// <summary>The cases in which the PC is kept awake. The screen may still turn off.</summary>
public sealed record KeepAwakeSettings
{
    /// <summary>Someone streams or downloads from this PC's shared library.</summary>
    public bool Streaming { get; init; } = true;

    public bool Sharing { get; init; }

    /// <summary>A player started or followed by the app plays. A paused one doesn't count.</summary>
    public bool Playback { get; init; }

    /// <summary>The app runs, also without a window in the tray.</summary>
    public bool AppOpen { get; init; }
}

public sealed record SharingSettings
{
    /// <summary>Sharing came up the last time it was asked to, so startup brings it back.</summary>
    public bool On { get; init; }

    public int Port { get; init; } = 47880;

    /// <summary>The name people see. Null is "&lt;Windows user&gt;'s library".</summary>
    public string? ServerName { get; init; }

    /// <summary>What reaches this PC from the internet: a host name or address, with a port if the router forwards a different one.</summary>
    public string? PublicAddress { get; init; }

    /// <summary>What reaches this PC from the home network, in the same form. Invites try it first.</summary>
    public string? HomeAddress { get; init; }

    public bool StartWithWindows { get; init; }

    /// <summary>Accept connections that arrive over a network Windows calls Public.</summary>
    public bool AllowPublicNetworks { get; init; }

    /// <summary>What closing the window does while sharing is on: ask, or the answer saved with "Don't ask again".</summary>
    public CloseWhileSharing CloseWindow { get; init; }
}

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<CloseWhileSharing>))]
public enum CloseWhileSharing
{
    Ask,
    HideToTray,
    Quit,
}

/// <summary>The questions with a "Don't ask again" box.</summary>
[Flags]
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<SkippableQuestions>))]
public enum SkippableQuestions
{
    None = 0,

    /// <summary>Open a title's page on another site?</summary>
    OpenSite = 1,
}

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<AppMode>))]
public enum AppMode
{
    Unset,
    ThisPc,
    Server,
}

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<RatingSource>))]
public enum RatingSource
{
    Tmdb,
    Imdb,
}

/// <summary>
/// Whose ratings the episode graph colours its cells with. <see cref="Auto"/> takes the rating shown first and falls back
/// to the other source. The others show one source and leave the cells it has no score for empty. <see cref="Imdb"/> is
/// IMDb's scores from OMDb's API, <see cref="ImdbPack"/> the ones from IMDb's ratings file on this PC.
/// </summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<GridRatings>))]
public enum GridRatings
{
    Auto,
    Imdb,
    Tmdb,
    ImdbPack,
}

/// <summary>A page of titles as poster tiles, or as rows with the poster small beside the text.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ListLook>))]
public enum ListLook
{
    List,
    Tiles,
}
