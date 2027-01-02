using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Addons;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Players;
using ReelCabin.Core.Probing;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Desktop.Controls;

namespace ReelCabin.Desktop.ViewModels;

public sealed record UnmatchedChoice(bool All, bool Remember);

/// <summary>What a title page and a card's menu need from the rest of the app. Every dialog and every call into the shell is a seam, so a test needs no window.</summary>
/// <param name="PlayerName">The player the Play button names, or null when none is installed or chosen. Slow and it logs: a page asks once.</param>
/// <param name="ConfirmDelete">Shows the files that would go to the Recycle Bin. True when the viewer confirmed.</param>
/// <param name="IdentifyPending">Starts identification of what is pending (after a fix). Returns at once. The task ends with the queue.</param>
public sealed record TitleServices(
    ILibrary Library,
    ISearchService Search,
    ActivityHub Hub,
    PosterLoader Posters,
    PlaybackLauncher Launcher,
    Func<string?> PlayerName,
    Func<DeletePreview, Task<bool>> ConfirmDelete,
    Func<Task> IdentifyPending)
{
    public Func<ReviewItem, int, Task<UnmatchedChoice?>> ConfirmUnmatched { get; init; } = (_, _) => Task.FromResult<UnmatchedChoice?>(null);

    internal Dictionary<int, (bool All, long Since)> UnmatchedChoices { get; } = [];

    /// <summary>
    /// Shows what a show chosen for one waiting file would do to the files around it. Answers with what the viewer
    /// chose to apply, or null for nothing. With no window to ask in, nothing is confirmed.
    /// </summary>
    public Func<FolderMatchProposal, Task<FolderMatchProposal?>> ConfirmFolderMatch { get; init; } = _ => Task.FromResult<FolderMatchProposal?>(null);

    /// <summary>
    /// Shows what "Check episodes" found on a show. Answers with the model, its rows ticked as the viewer chose, or
    /// null for nothing. With no window to ask in, nothing is confirmed.
    /// </summary>
    public Func<ConfirmEpisodeRepairViewModel, Task<ConfirmEpisodeRepairViewModel?>> ConfirmEpisodeRepair { get; init; } =
        _ => Task.FromResult<ConfirmEpisodeRepairViewModel?>(null);

    /// <summary>Every player a file can be opened in, for "Play in". Slow, like <see cref="PlayerName"/>.</summary>
    public Func<IReadOnlyList<PlayerChoice>> Players { get; init; } = () => [];

    /// <summary>What this run of the app can do, which decides the edits a page offers.</summary>
    public AppCapabilities Capabilities { get; init; } = AppCapabilities.Local;

    /// <summary>This PC's own library, the same one as <see cref="Library"/>, which takes the edits. Null for a viewer, whose pages offer none.</summary>
    public IOwnerLibrary? Owner { get; init; }

    /// <summary>Where this account's collections are: the owner's library, or a viewer's on the server. Null offers none.</summary>
    public ICollectionLibrary? Collections
    {
        get => field ?? Owner;
        init;
    }

    /// <summary>
    /// Stores the regular seasons a library show (title id, TMDB id) has no episodes of yet. True when any was stored.
    /// Null for a viewer.
    /// </summary>
    public Func<int, int, Task<bool>>? FillSeasons { get; init; }

    /// <summary>The window's message with an Undo, which every page shares.</summary>
    public UndoNoticeViewModel Notice { get; init; } = new();

    /// <summary>The owner's watchlist. Null for a viewer, whose pages offer none.</summary>
    public IWatchlist? Watchlist { get; init; }

    /// <summary>Which ratings are shown. Null shows all.</summary>
    public RatingSwitches? Ratings { get; init; }

    /// <summary>Tiles or rows on the Continue watching and Recently added pages.</summary>
    public ListLooks Looks { get; init; } = new();

    /// <summary>The videos that are no movies or shows, as their addon keeps them. Null for a viewer.</summary>
    public OtherMediaService? OtherMedia { get; init; }

    /// <summary>There is an Other media page to put videos on: its addon is on.</summary>
    public bool HasOtherMedia => OtherMedia?.IsOn == true;

    /// <summary>The colour and blur of the collections' tiles.</summary>
    public CollectionLooks CollectionLooks { get; init; } = new();

    public RatingVisibility VisibleRatings => Ratings?.Current ?? RatingVisibility.All;

    /// <summary>"Rate" with the rating the title has now. Empty while titles can't be rated, and for a title no source knows.</summary>
    internal IEnumerable<MenuEntry> RateEntry(RatingTarget? target, string header = "Rate")
    {
        if (target is null || Ratings?.Mine is not { } mine) return [];

        return
        [
            new MenuEntry(header, () =>
            {
                Dialogs.Rate(new MyRatingViewModel(mine, target, Notice));
                return Task.CompletedTask;
            })
            {
                Badge = mine.Of(target.Key) is { } rating ? MyRatingViewModel.Format(rating) : null,
            },
        ];
    }

    public EpisodeRatingStore? EpisodeRatings { get; init; }

    /// <summary>The rating shown first on title pages and in the episode graph.</summary>
    public Func<RatingSource> LeadRating { get; init; } = () => RatingSource.Tmdb;

    /// <summary>Whether the cast table shows how many episodes of a show each actor is in.</summary>
    public Func<bool> ShowCastEpisodeCount { get; init; } = () => false;

    /// <summary>Whether tiles show how many episodes a series has.</summary>
    public Func<bool> ShowSeriesEpisodeCounts { get; init; } = () => false;

    /// <summary>The fields a movie's or a show's page shows.</summary>
    public Func<TitleKind, TitleFields> PageFields { get; init; } = FieldCatalog.OnPage;

    /// <summary>Opens a title's page on another site, asking first: the title's name, the site's name and the address.</summary>
    public Func<string, string, string, Task> OpenSite { get; init; } = (_, _, _) => Task.CompletedTask;

    /// <summary>Whether a show's episode list shows a picture of each episode.</summary>
    public Func<bool> ShowEpisodeFrames { get; init; } = () => true;

    /// <summary>Takes an episode's picture from its video file (the path), see <see cref="EpisodeFrames.GetAsync"/>. Null takes none.</summary>
    public Func<string, CancellationToken, Task<string?>>? TakeFrame { get; init; }

    /// <summary>The same for a moment of a video: its path, the moment and the video's length in seconds.</summary>
    public Func<string, double, double, CancellationToken, Task<string?>>? TakeFrameAt { get; init; }

    /// <summary>Reads a video's length in seconds from its file (the path). Null when it can't.</summary>
    public Func<string, CancellationToken, Task<double?>> ReadLength { get; init; } = (_, _) => Task.FromResult<double?>(null);

    /// <summary>The picture of an episode whose file is on this PC, taken from the file. Null when there is none to have.</summary>
    public async Task<string?> FrameOfFileAsync(int fileId, CancellationToken ct)
    {
        if (TakeFrame is not { } take || !FilesHere || Owner is not { } owner) return null;

        try
        {
            return await Task.Run(() => owner.FilePaths([fileId]).FirstOrDefault(), ct) is { } path ? await take(path, ct) : null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Hub.Log(ActivityLevel.Warning, "Couldn't take an episode's picture from its file.", e.Message);
            return null;
        }
    }

    /// <summary>The page's clock, for the "Updated 5 min ago" text.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>The dialogs a card's menu opens.</summary>
    public CardDialogs Dialogs { get; init; } = CardDialogs.None;

    /// <summary>Asks before a change that can't be taken back. True when the viewer confirmed. With no window to ask in, nothing is confirmed.</summary>
    public Func<ConfirmPrompt, Task<bool>> Confirm { get; init; } = _ => Task.FromResult(false);

    /// <summary>Where "Change poster" finds other posters. Null where the owner's PC isn't this one.</summary>
    public IPosterSource? PosterSource { get; init; }

    /// <summary>People's photos for the cast under a description. Null shows none.</summary>
    public PersonPhotos? People { get; init; }

    /// <summary>The session bar, which "Watch together" opens a room through. Null for a run without watch together.</summary>
    public PartyBarViewModel? Party { get; init; }

    /// <summary>Per-title audio and subtitle overrides. Null for a viewer or test without a local database.</summary>
    public TitleTracksStore? TitleTracks { get; init; }

    /// <summary>Probes local media files for Media info and file-aware track pickers. Null when unavailable.</summary>
    public IMediaInfoProbe? MediaInfo { get; init; }

    /// <summary>Current global audio and subtitle defaults from Settings.</summary>
    public Func<PlaybackTracks> GlobalTracks { get; init; } = () => new();

    private volatile IReadOnlySet<int> _editedTrackTitles = new HashSet<int>();

    /// <summary>Whether this title has a saved per-title audio or subtitle override.</summary>
    public bool HasEditedTracks(int titleId) => _editedTrackTitles.Contains(titleId);

    /// <summary>Loads the set of titles with per-title track overrides off the UI thread.</summary>
    public async Task RefreshEditedTracksAsync()
    {
        if (TitleTracks is not { } store) return;
        try
        {
            _editedTrackTitles = await Task.Run(store.AllEditedTitleIds);
        }
        catch (Exception e)
        {
            Hub.Log(ActivityLevel.Warning, $"Couldn't read saved track preferences: {e.Message}");
        }
    }

    /// <summary>Opens "Set audio &amp; subtitles" for a title, offering only tracks found on its file.</summary>
    public async Task<bool> EditTitleTracksAsync(int titleId, string titleName, int? fileId = null)
    {
        try
        {
            var (info, saved, global) = await Task.Run(async () =>
            {
                var path = ResolveFilePath(titleId, fileId);
                var probed = path is not null && MediaInfo is not null
                    ? await MediaInfo.ProbeAsync(path, CancellationToken.None).ConfigureAwait(false)
                    : null;
                return (probed, TitleTracks?.Get(titleId), GlobalTracks());
            });

            var model = new TitleTracksViewModel(titleName, info, saved, global);
            if (await Dialogs.EditTitleTracks(model) is not { } result) return false;

            if (TitleTracks is { } store)
            {
                await Task.Run(() => store.Set(titleId, result.Tracks));
                var next = new HashSet<int>(_editedTrackTitles);
                if (result.Tracks is { IsEmpty: false }) next.Add(titleId);
                else next.Remove(titleId);
                _editedTrackTitles = next;
            }

            return true;
        }
        catch (Exception e)
        {
            Hub.Log(ActivityLevel.Error, $"Couldn't save track preferences: {e.Message}");
            return false;
        }
    }

    /// <summary>Opens "Media info" for a title's or episode's file on disk.</summary>
    public async Task ShowMediaInfoAsync(int titleId, string titleName, int? fileId = null)
    {
        try
        {
            var info = await Task.Run(async () =>
            {
                var path = ResolveFilePath(titleId, fileId);
                return path is not null && MediaInfo is not null
                    ? await MediaInfo.ProbeAsync(path, CancellationToken.None).ConfigureAwait(false)
                    : null;
            });

            if (info is null)
            {
                await Dialogs.Message("File not found");
                return;
            }

            await Dialogs.ShowMediaInfo(new MediaInfoViewModel(titleName, info));
        }
        catch (Exception e)
        {
            Hub.Log(ActivityLevel.Error, $"Couldn't read media info: {e.Message}");
        }
    }

    private string? ResolveFilePath(int titleId, int? fileId)
    {
        if (Owner is null) return null;
        var resolvedId = fileId ?? Library.NextEpisodeFileId(titleId) ?? Owner.FileIdsOf(titleId).FirstOrDefault();
        if (resolvedId <= 0) return null;
        return Owner.FilePaths([resolvedId]).FirstOrDefault();
    }

    // Only an edit the page offered reaches this, and a page offers edits only when Owner is set.
    internal IOwnerLibrary Edits => Owner ?? throw new InvalidOperationException("A viewer's library takes no edits.");

    public const string RevealEntry = "Open in File Explorer";

    /// <summary>The library's files are on this PC, so File Explorer can show them.</summary>
    public bool FilesHere => Capabilities.ManagesFolders;

    /// <summary>Shows "Change poster" for a library title. True when its poster changed. Call on the UI thread.</summary>
    public async Task<bool> ChangePosterAsync(int titleId, string name)
    {
        PosterState? state;
        try
        {
            state = await Task.Run(() => Edits.Poster(titleId));
        }
        catch (Exception e)
        {
            Hub.Log(ActivityLevel.Error, $"Couldn't load the poster: {e.Message}");
            return false;
        }

        if (state is null) return false;

        var picker = new PosterPickerViewModel(name, state, Edits, PosterSource, Posters, Hub, Dialogs.PickImage);
        await Dialogs.ChoosePoster(picker);
        return picker.Changed;
    }

    /// <summary>Shows the files in File Explorer (see <see cref="FileExplorer.Reveal"/>). Call on the UI thread.</summary>
    /// <param name="fileIds">The files, looked up off the UI thread.</param>
    public async Task RevealAsync(Func<IOwnerLibrary, IReadOnlyCollection<int>> fileIds)
    {
        try
        {
            if (!await Task.Run(() => FileExplorer.Reveal(Edits.FilePaths(fileIds(Edits))))) await Dialogs.Message("File not found");
        }
        catch (Exception e)
        {
            Hub.Log(ActivityLevel.Error, $"Couldn't open File Explorer: {e.Message}");
        }
    }
}

/// <summary>A player a file can be opened in.</summary>
/// <param name="IsDefault">It is the one Play starts.</param>
/// <param name="Path">The player's exe, or its <c>shell:AppsFolder</c> path for a Microsoft Store app, which its icon is read from.</param>
public sealed record PlayerChoice(string Id, string Name, bool IsDefault, string? Path = null)
{
    public bool SupportsTrackPreferences => PlayerSessionFactory.SupportsTrackPreferences(Id);

    /// <summary>"Play in" and its players, or nothing when Play's own player is the only one.</summary>
    /// <param name="header">The entry's name: "Play in" or "Resume in".</param>
    /// <param name="play">Starts the file in the player with this id.</param>
    public static IEnumerable<MenuEntry> Menu(IReadOnlyList<PlayerChoice> players, string header, Func<string, Task> play)
    {
        var others = players.Where(p => !p.IsDefault).ToList();
        if (others.Count > 0)
        {
            yield return new MenuEntry(header)
            {
                Submenu = () => others.Select(p => new MenuEntry(p.Name, () => play(p.Id)) { IconPath = p.Path }).ToList(),
            };
        }
    }
}

/// <summary>One rating under a title's name.</summary>
/// <param name="Open">Opens the title's page on the site the rating is from. Null when that page isn't known.</param>
public sealed record RatingLink(RatingPick Pick, IAsyncRelayCommand? Open)
{
    public bool CanOpen => Open is not null;

    public string? OpenText => CanOpen ? $"Open on {ProviderLinks.Name(Pick.Source)}" : null;

    /// <summary>What a screen reader says: "8.4, open on IMDb".</summary>
    public string Description => RatingLabel.Format(Pick.Value) + (CanOpen ? $", open on {ProviderLinks.Name(Pick.Source)}" : "");
}

/// <summary>A question asked before a change that can't be taken back.</summary>
/// <param name="Question">What is about to happen, as a question.</param>
/// <param name="Detail">One sentence under it that says what the change does.</param>
/// <param name="Yes">The button that goes ahead.</param>
public sealed record ConfirmPrompt(string Question, string Detail, string Yes);

/// <summary>What a title page can ask the shell to do. All run on the UI thread.</summary>
/// <param name="Back">Returns to the page that opened this one.</param>
/// <param name="OpenSettings">Opens Settings (the Play button does when there is no player).</param>
/// <param name="Replace">Shows another library title in place of this page (a fixed match moved the file to it).</param>
/// <param name="OpenRatingSources">Opens Settings at what sets up a rating source: a key, or the IMDb pack.</param>
/// <param name="OpenBrowse">Opens the page of a genre or person.</param>
/// <param name="OpenTitle">Opens another library title, which Back returns from.</param>
/// <param name="Cards">The menu of the poster cards on the page. Null gives them none.</param>
public sealed record TitleNavigation(
    Action Back, Action OpenSettings, Action<int> Replace, Action? OpenRatingGuide = null, Action<GridRatings>? OpenRatingSources = null,
    Action<BrowseTarget>? OpenBrowse = null, Action<int>? OpenTitle = null, CardMenu? Cards = null);
