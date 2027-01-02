using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Addons;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Addons;

namespace ReelCabin.Desktop.ViewModels;

public enum VideoSort { Date, Name, Length }

/// <summary>A video or a group the search found.</summary>
public sealed record OtherMediaHit(string Key, string Name, string? Detail, Action Open);

/// <summary>An entry of the page's sort list.</summary>
public sealed record VideoSortOption(VideoSort Sort, string Label);

/// <summary>
/// The Other media page: home videos, clips and other videos that are no movies or shows. Groups come first, then the
/// videos in no group. A group opens in place. Searching lists the videos of every group.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "A cancellation source with no timer or linked token holds nothing to release.")]
public sealed partial class OtherMediaViewModel : PageViewModel, ICardPage, ISelectionPage
{
    private const int MaxFound = 50; // by the search, which asks on every key

    private static readonly VideoSortOption[] Sorts = [new(VideoSort.Date, "Date"), new(VideoSort.Name, "Name"), new(VideoSort.Length, "Length")];

    // "Clip 2" comes before "Clip 10".
    private static readonly StringComparer Names =
        StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    private readonly TitleServices _s;
    private readonly OtherMediaService _media;
    private readonly BackgroundQuery _query;
    private readonly Action _addFolder;
    private readonly OtherMediaActions _actions;
    private readonly Dictionary<int, double?> _lengths = []; // read on this page. Null for a file that gave none
    private Dictionary<string, WideTileViewModel> _known = [];
    private Dictionary<int, string> _groupNames = [];
    private CancellationTokenSource? _reading;
    private bool _isShown;
    private int? _openId;
    private double _scrollOutside;

    /// <param name="addFolder">Starts adding a folder, for a page with no videos.</param>
    public OtherMediaViewModel(TitleServices services, OtherMediaService media, Action addFolder, Func<IReadOnlyList<PlayerChoice>>? players = null,
        Action? openSettings = null)
        : base("Other media")
    {
        _s = services;
        _media = media;
        _addFolder = addFolder;
        _query = new BackgroundQuery(services.Hub, "Other media", NoteLoadFailed);
        _actions = new OtherMediaActions(services, media, this, players ?? (() => []), openSettings ?? (() => { }));
        Selection = new CardSelection<VideoTileViewModel>(() => Videos.OfType<VideoTileViewModel>(), enabled: true, _actions.ForSelection);
    }

    public BulkObservableCollection<PosterItemViewModel> Groups { get; } = new();

    /// <summary>The videos in no group, those of the open one, or those found.</summary>
    public BulkObservableCollection<PosterItemViewModel> Videos { get; } = new();

    public CardSelection<VideoTileViewModel> Selection { get; }

    CardSelection ISelectionPage.Selection => Selection;

    internal MediaShelf Shelf { get; private set; } = MediaShelf.Empty;

    /// <summary>The name of the open group. Null on the page itself.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen), nameof(Heading))]
    public partial string? GroupName { get; private set; }

    public bool IsOpen => GroupName is not null;

    public string Heading => GroupName ?? Title;

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    public bool IsSearching => SearchText.Trim().Length > 0;

    public IReadOnlyList<VideoSortOption> SortOptions => Sorts;

    [ObservableProperty]
    public partial VideoSortOption SelectedSort { get; set; } = Sorts[0];

    public bool HasGroups => Groups.Count > 0;

    public bool HasVideos => Videos.Count > 0;

    /// <summary>The headings tell the groups from the videos, so they show only while there are both.</summary>
    public bool HasBoth => HasGroups && HasVideos;

    [ObservableProperty]
    public partial bool IsLoaded { get; private set; }

    /// <summary>There are no videos at all.</summary>
    public bool ShowEmpty => IsLoaded && !HasGroups && !HasVideos && !IsSearching && !IsOpen;

    /// <summary>A line in place of the tiles. Null while there are some.</summary>
    public string? Note => !IsLoaded ? LoadFailed ? FailureText.LoadFailed : null
        : HasGroups || HasVideos ? null
        : IsSearching ? "No videos found"
        : IsOpen ? "No videos" : null;

    public bool HasNote => Note is not null;

    /// <summary>There is something to search and sort.</summary>
    public bool ShowTools => IsLoaded && !ShowEmpty;

    /// <summary>A scan reports many changes, and the page reloads when it is opened.</summary>
    public override bool RefreshesWhileHidden => false;

    public event Action<string?, int>? FocusRequested;

    /// <summary>Raised to scroll the page: to the top on opening a group, back to where it was on leaving.</summary>
    public event Action<double>? ScrollRequested;

    public override void Opened()
    {
        _isShown = true;
        ArriveAfter(IsLoaded, RefreshAsync());
    }

    public override void Closed()
    {
        _isShown = false;
        _reading?.Cancel();
        Selection.Clear();
    }

    public override Task RefreshAsync() => _query.RunAsync(_media.LoadAsync, shelf =>
    {
        if (shelf is null)
        {
            NoteLoadFailed();
            OnPropertyChanged(nameof(Note));
            OnPropertyChanged(nameof(HasNote));
            return;
        }

        Shelf = shelf;
        _groupNames = shelf.Groups.ToDictionary(g => g.Id, g => g.Name);
        if (_openId is { } id)
        {
            if (_groupNames.TryGetValue(id, out var name)) GroupName = name;
            else (_openId, GroupName) = (null, null); // it was deleted, or its last video went
        }

        IsLoaded = true;
        Show();
        _ = ReadLengthsAsync();
    });

    protected override Task LoadFirstAsync() => IsLoaded ? Task.CompletedTask : RefreshAsync();

    /// <summary>The groups and videos with the text in their name, for the search. A video plays when it is chosen.</summary>
    public IReadOnlyList<OtherMediaHit> Find(string text, Action<int> openGroup) =>
    [
        .. Shelf.Groups.Where(g => Has(g.Name, text)).Select(g => new OtherMediaHit(
            GroupTileViewModel.KeyOf(g.Id), g.Name, Plural.Of(Shelf.Videos.Count(v => v.GroupId == g.Id), "video"), () => openGroup(g.Id))),
        .. Shelf.Videos.Where(v => Has(v.Name, text)).OrderByDescending(v => v.File.Written).Take(MaxFound).Select(v => new OtherMediaHit(
            VideoTileViewModel.KeyOf(v.File.FileId), v.Name, GroupNameOf(v), () => _ = _actions.PlayAsync(v.File.FileId))),
    ];

    public async Task AfterEditAsync(IReadOnlyList<PosterItemViewModel> items)
    {
        var from = items.Count > 0 ? items[0] : null;
        var place = from is null ? 0 : Math.Max(Groups.IndexOf(from), Videos.IndexOf(from));
        Selection.Clear();
        await RefreshAsync();
        FocusRequested?.Invoke(from?.Key, Math.Max(place, 0));
    }

    public void OpenGroup(int id)
    {
        if (!_groupNames.TryGetValue(id, out var name)) return;

        if (_openId is null) _scrollOutside = ScrollOffset;
        Selection.Clear();
        _openId = id;
        GroupName = name;
        SearchText = "";
        Show();
        Scroll(0);
        FocusRequested?.Invoke(null, 0);
    }

    /// <summary>Back from a group to the page, as it was left.</summary>
    [RelayCommand]
    public void CloseGroup()
    {
        if (_openId is not { } id) return;

        Selection.Clear();
        _openId = null;
        GroupName = null;
        SearchText = "";
        Show();
        Scroll(_scrollOutside);
        FocusRequested?.Invoke(GroupTileViewModel.KeyOf(id), 0);
    }

    public override bool GoBack()
    {
        if (!IsOpen) return false;

        CloseGroup();
        return true;
    }

    [RelayCommand]
    private Task NewGroupAsync() => _actions.NewGroupAsync([]);

    [RelayCommand]
    private void AddFolder() => _addFolder();

    /// <summary>What the open group's menu offers.</summary>
    public IReadOnlyList<MenuEntry> OpenGroupEntries() =>
        _openId is { } id && Shelf.Groups.FirstOrDefault(g => g.Id == id) is { } group ? _actions.ForGroup(group, isOpen: true) : [];

    /// <summary>A video's length as far as it is known.</summary>
    internal double? LengthOf(ShelvedVideo video) => video.File.LengthS ?? _lengths.GetValueOrDefault(video.File.FileId);

    /// <summary>The videos of a group, in the page's order.</summary>
    internal IReadOnlyList<ShelvedVideo> VideosOf(int groupId) => Sorted(Shelf.Videos.Where(v => v.GroupId == groupId));

    partial void OnSearchTextChanged(string value) => Show();

    partial void OnSelectedSortChanged(VideoSortOption value)
    {
        if (value is not null) Show(); // the list reports null while it is rebuilt
    }

    private void Show()
    {
        var known = new Dictionary<string, WideTileViewModel>(StringComparer.Ordinal);
        var find = SearchText.Trim();
        IEnumerable<ShelvedVideo> videos = Shelf.Videos;
        if (_openId is { } id) videos = videos.Where(v => v.GroupId == id && Has(v.Name, find));
        else if (find.Length > 0) videos = videos.Where(v => Has(v.Name, find) || Has(GroupNameOf(v), find));
        else videos = videos.Where(v => v.GroupId is null);

        var tiles = Sorted(videos).Select(v => Keep(known, Tile(v, _openId is null ? GroupNameOf(v) : null))).ToList();
        var groups = _openId is null && find.Length == 0 ? GroupTiles().Select(g => Keep(known, g)).ToList() : [];
        foreach (var gone in _known.Values.Where(t => !ReferenceEquals(known.GetValueOrDefault(t.Key), t))) gone.CancelPoster();
        _known = known;
        CollectionUpdate.Apply(Groups, groups);
        CollectionUpdate.Apply(Videos, tiles);
        Selection.Sync();
        foreach (var name in (string[])
            [nameof(HasGroups), nameof(HasVideos), nameof(HasBoth), nameof(ShowEmpty), nameof(Note), nameof(HasNote), nameof(ShowTools), nameof(IsSearching)])
            OnPropertyChanged(name);
    }

    private static bool Has(string? text, string find) => text?.Contains(find, StringComparison.CurrentCultureIgnoreCase) == true;

    private string? GroupNameOf(ShelvedVideo video) => video.GroupId is { } id ? _groupNames.GetValueOrDefault(id) : null;

    // A tile that shows the same as before stays, with the picture it has found.
    private PosterItemViewModel Keep(Dictionary<string, WideTileViewModel> known, WideTileViewModel tile)
    {
        if (_known.GetValueOrDefault(tile.Key) is { } before)
        {
            if (before.Source.Equals(tile.Source)) tile = before;
            else tile.Inherit(before);
        }

        known[tile.Key] = tile;
        return tile;
    }

    private VideoTileViewModel Tile(ShelvedVideo video, string? groupName)
    {
        var tile = new VideoTileViewModel(video, LengthOf(video), groupName, PictureOf(video, video.Name), t => _ = _actions.PlayAsync(t.FileId));
        tile.Menu = () => _actions.ForVideo(tile);
        return tile;
    }

    private IEnumerable<GroupTileViewModel> GroupTiles()
    {
        var byGroup = Shelf.Videos.Where(v => v.GroupId is not null).ToLookup(v => v.GroupId!.Value);
        var groups = Shelf.Groups.Select(g => (Group: g, Videos: Sorted(byGroup[g.Id]), Total: byGroup[g.Id].Sum(v => LengthOf(v) ?? 0)));
        // An empty one was just made, so it comes first by date.
        var sorted = SelectedSort.Sort switch
        {
            VideoSort.Name => groups.OrderBy(g => g.Group.Name, Names),
            VideoSort.Length => groups.OrderByDescending(g => g.Total).ThenBy(g => g.Group.Name, Names),
            _ => groups.OrderByDescending(g => g.Videos.Count == 0 ? DateTime.MaxValue : g.Videos.Max(v => v.File.Written)).ThenBy(g => g.Group.Name, Names),
        };
        foreach (var (group, videos, total) in sorted)
        {
            yield return new GroupTileViewModel(group, videos.Count, total, PicturesOf(group, videos), t => OpenGroup(t.Id))
            {
                Menu = () => _actions.ForGroup(group, isOpen: false),
            };
        }
    }

    private List<ShelvedVideo> Sorted(IEnumerable<ShelvedVideo> videos) => SelectedSort.Sort switch
    {
        VideoSort.Name => [.. videos.OrderBy(v => v.Name, Names).ThenByDescending(v => v.File.Written)],
        VideoSort.Length => [.. videos.OrderByDescending(v => LengthOf(v) ?? -1).ThenBy(v => v.Name, Names)],
        _ => [.. videos.OrderByDescending(v => v.File.Written).ThenBy(v => v.Name, Names)],
    };

    // Its own picture, else one of its videos, or three of them.
    private IReadOnlyList<TilePicture> PicturesOf(VideoGroup group, IReadOnlyList<ShelvedVideo> videos) =>
        group.Picture is { } chosen && Chosen(chosen, $"group{group.Id}", group.Name, null) is { } own ? [own]
        : videos.Count == 0 ? [TilePicture.None(group.Name)]
        : [.. videos.Take(videos.Count > 2 ? 3 : 1).Select(v => PictureOf(v, null))];

    private TilePicture PictureOf(ShelvedVideo video, string? title) =>
        (video.Picture is { } chosen ? Chosen(chosen, video.File.Path, title, video) : null)
        ?? new TilePicture($"first:{video.File.Path}", title, ct => _s.TakeFrame?.Invoke(video.File.Path, ct) ?? Task.FromResult<string?>(null));

    // Null for a drawing this version doesn't have, and for a moment of a video whose length isn't known.
    private TilePicture? Chosen(VideoPicture picture, string of, string? title, ShelvedVideo? video) => picture.Kind switch
    {
        PictureKind.Drawing => Drawings.All.FirstOrDefault(d => d.Key == picture.Value) is { } drawing ? TilePicture.Of(drawing) : null,
        PictureKind.Photo => new TilePicture($"photo:{picture.Value}", title, _ => Task.FromResult<string?>(picture.Value)),
        _ => video is not null && LengthOf(video) is { } length && _s.TakeFrameAt is { } take
                && double.TryParse(picture.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            ? new TilePicture($"frame:{of}:{picture.Value}", title, ct => take(video.File.Path, seconds, length, ct))
            : null,
    };

    // Nothing else reads the length of these files. One by one, newest first, while the page is open.
    private async Task ReadLengthsAsync()
    {
        _reading?.Cancel();
        if (!_isShown) return;

        var ct = (_reading = new CancellationTokenSource()).Token;
        var read = 0;
        try
        {
            foreach (var video in Shelf.Videos.Where(v => LengthOf(v) is null && !_lengths.ContainsKey(v.File.FileId)).OrderByDescending(v => v.File.Written).ToList())
            {
                var length = await Task.Run(() => _s.ReadLength(video.File.Path, ct), ct);
                _lengths[video.File.FileId] = length;
                if (length is not { } seconds) continue;

                await Task.Run(() => _s.Edits.SetLength(video.File.FileId, seconds), ct);
                // Not after each one: a list sorted by length would keep moving.
                if (++read % 50 == 0) Show();
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Warning, $"Couldn't save the videos' lengths: {e.Message}");
        }

        if (read % 50 != 0) Show();
    }

    private void Scroll(double offset)
    {
        ScrollOffset = offset;
        ScrollRequested?.Invoke(offset);
    }
}
