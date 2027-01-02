using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Storage;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// Something on the title page the viewer can rename or hide: the title itself, a season, an episode or a file.
/// A page refresh updates the items it already has (see <c>Refresh</c> on each), so the row a viewer is typing in or
/// has keyboard focus on is the same row after the refresh.
/// </summary>
public partial class EditableItem : ObservableObject
{
    private readonly TitleViewModel? _page;

    public EditableItem(TitleViewModel? page, TargetKind kind, int id, string name, bool isHidden)
    {
        _page = page;
        Kind = kind;
        Id = id;
        Name = name;
        IsHidden = isHidden;
    }

    public TargetKind Kind { get; }

    /// <summary>The id the library edits by (<see cref="SeasonView.Id"/> for a season).</summary>
    public int Id { get; }

    [ObservableProperty]
    public partial string Name { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HideText))]
    public partial bool IsHidden { get; private set; }

    public string HideText => IsHidden ? "Show" : "Hide";

    /// <summary>False for a viewer, whose library refuses a rename or a hide.</summary>
    public bool CanEdit => _page?.CanEdit != false;

    [ObservableProperty]
    public partial bool IsEditing { get; set; }

    [ObservableProperty]
    public partial string EditText { get; set; } = "";

    /// <summary>What the library says now. The text being typed in an open edit is not touched.</summary>
    internal void Update(string name, bool hidden)
    {
        Name = name;
        IsHidden = hidden;
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void BeginRename()
    {
        EditText = Name;
        IsEditing = true;
    }

    [RelayCommand]
    private void CancelRename() => IsEditing = false;

    /// <summary>Saves the new name. An empty one clears the override, so the original name comes back.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task CommitRenameAsync()
    {
        IsEditing = false;
        var text = EditText.Trim();
        if (_page is null || text == Name) return;

        await _page.RenameAsync(Kind, Id, text.Length == 0 ? null : text);
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task ToggleHiddenAsync() => _page?.SetHiddenAsync(Kind, Id, !IsHidden) ?? Task.CompletedTask;
}

public sealed partial class SeasonItem : EditableItem
{
    private readonly TitleViewModel _owner;

    public SeasonItem(TitleViewModel page, SeasonView season, IReadOnlyList<EpisodeItem> episodes)
        : base(page, TargetKind.Season, season.Id, season.Name, season.Hidden)
    {
        _owner = page;
        Number = season.Number;
        Episodes = episodes;
        Summary = SummaryOf(episodes);
    }

    public int Number { get; private set; }

    public IReadOnlyList<EpisodeItem> Episodes { get; private set; }

    /// <summary>"3 of 8 watched", with the episodes that have no file named: what the season header says under its name.</summary>
    [ObservableProperty]
    public partial string Summary { get; private set; }

    /// <summary>There is a season before this one on the page. The header's back button works.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PreviousCommand))]
    public partial bool CanPrevious { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial bool CanNext { get; private set; }

    internal void Refresh(SeasonView season, IReadOnlyList<EpisodeItem> episodes)
    {
        Update(season.Name, season.Hidden);
        Number = season.Number;
        Episodes = episodes;
        Summary = SummaryOf(episodes);
    }

    internal void SetNeighbours(bool previous, bool next)
    {
        CanPrevious = previous;
        CanNext = next;
    }

    [RelayCommand(CanExecute = nameof(CanPrevious))]
    private void Previous() => _owner.StepSeason(-1);

    [RelayCommand(CanExecute = nameof(CanNext))]
    private void Next() => _owner.StepSeason(1);

    private static string SummaryOf(IReadOnlyList<EpisodeItem> episodes)
    {
        var withFile = episodes.Count(e => e.FileId is not null);
        if (withFile == 0) return episodes.Count == 0 ? "No episodes" : "No files";

        var watched = episodes.Count(e => e.IsWatched && e.FileId is not null);
        var without = episodes.Count - withFile;
        return without == 0 ? $"{watched} of {withFile} watched" : $"{watched} of {withFile} watched, {without} without a file";
    }
}

/// <summary>The line above the files that belong to no episode, or above the extras.</summary>
public sealed class FilesHeader
{
    public static FilesHeader OtherFiles { get; } = new("Other files");

    public static FilesHeader Extras { get; } = new("Extras");

    private FilesHeader(string text) => Text = text;

    public string Text { get; }
}

/// <summary>A trailer, featurette or other extra of the title. It can be played and found on disk, and keeps no progress.</summary>
public sealed partial class ExtraItem(TitleViewModel page, ExtraVideo extra)
{
    internal ExtraVideo Extra { get; } = extra;

    public string Name => Extra.Name;

    public string RelPath => Extra.RelPath;

    [RelayCommand]
    private Task PlayAsync() => page.PlayExtraAsync(Extra.FileId);

    /// <summary>What the row's menu offers: playing it, then the file.</summary>
    public IReadOnlyList<MenuEntry> Menu() => MenuEntry.Grouped([new("Play", PlayAsync)], page.FileMenu(Extra.FileId, Name, missing: false));
}

/// <summary>One rating's place in an episode row. A blank one keeps the width of its source's column.</summary>
public sealed record RatingSlot(RatingPick Pick, bool IsBlank = false)
{
    public double Opacity => IsBlank ? 0 : 1;
}

/// <summary>An episode row, one part of an episode held in several files, or a file the library could not place in an episode.</summary>
[SuppressMessage("Design", "CA1001", Justification = "LoadFrameAsync disposes the cancellation source it creates.")]
public sealed partial class EpisodeItem : EditableItem
{
    private readonly TitleViewModel _page;

    // The files of an episode held in parts, in order. Empty for any other row.
    private IReadOnlyList<FileView> _partFiles = [];

    private EpisodeItem(
        TitleViewModel page, TargetKind kind, int id, string name, bool hidden, string? label, string? code, int? fileId, bool watched,
        double positionS, double durationS, bool missing)
        : base(page, kind, id, name, hidden)
    {
        _page = page;
        Set(label, code, fileId, watched, positionS, durationS, missing);
    }

    public static EpisodeItem Of(TitleViewModel page, EpisodeRow row) =>
        new EpisodeItem(page, TargetKind.Episode, row.EpisodeId, row.Name, row.Hidden, $"E{row.Number:00}", $"S{row.Season:00}E{row.Number:00}", row.FileId, row.Watched,
            row.PositionS, row.DurationS, row.Missing) { Number = row.Number, SeasonNumber = row.Season, Meta = MetaOf(row), _airs = DateOf(row), CanRemove = row.CanRemove }
            .WithParts(row);

    public static EpisodeItem Of(TitleViewModel page, FileView file) =>
        new(page, TargetKind.File, file.FileId, file.Name, file.Hidden, PartLabel(file), null, file.FileId, file.Watched,
            file.PositionS, file.DurationS, file.Missing) { Meta = file.RelPath, CanRemove = file.CanRemove };

    private static string? PartLabel(FileView file) =>
        file.Part is { } part ? string.Create(CultureInfo.InvariantCulture, $"Part {part}") : null;

    /// <summary>
    /// An episode held in parts says how many are watched, and its bar runs over all of them: the row's own file is
    /// only the part to play next.
    /// </summary>
    private EpisodeItem WithParts(EpisodeRow row)
    {
        _partFiles = row.Parts ?? [];
        if (_partFiles.Count == 0 || IsWatched || FileId is null) return this;

        var watched = _partFiles.Count(p => p.Watched);
        var current = DurationS > 0 ? Math.Clamp(PositionS / DurationS, 0, 1) : 0;
        Progress = (watched + current) / _partFiles.Count;
        if (watched > 0 && !Missing) StatusText = $"{watched} of {_partFiles.Count} watched";
        return this;
    }

    /// <summary>
    /// The line under the name: where the viewer is with the episode, then <see cref="Meta"/>. An episode with no file
    /// that is still to air says when it airs.
    /// </summary>
    public string Facts
    {
        get
        {
            if (FileId is null && !IsWatched && _airs is { } airs && airs > DateOnly.FromDateTime(_page.Now.UtcDateTime)) return $"Airs {DateText(airs)}";

            var stopped = FileId is not null && !Missing && !IsWatched && PositionS > 0 && StatusText == TimeText.Format(PositionS);
            return string.Join(", ", new[] { stopped ? $"Stopped at {StatusText}" : StatusText, Meta }.Where(s => s.Length > 0));
        }
    }

    private DateOnly? _airs;

    private static string DateText(DateOnly date) => date.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    private static DateOnly? DateOf(EpisodeRow row) =>
        DateOnly.TryParseExact(row.AirDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    // "12 Mar 2021, 24 min": what is known about the episode besides its name. Empty when nothing is.
    private static string MetaOf(EpisodeRow row)
    {
        var parts = new List<string>(2);
        if (DateOf(row) is { } aired) parts.Add(DateText(aired));
        if (row.RuntimeMin is { } minutes and > 0) parts.Add($"{minutes} min");
        return string.Join(", ", parts);
    }

    /// <summary>Takes what the library says now. The row stays the same object, so the list control keeps its elements.</summary>
    internal void Refresh(EpisodeRow row)
    {
        Update(row.Name, row.Hidden);
        Number = row.Number;
        SeasonNumber = row.Season;
        Set($"E{row.Number:00}", $"S{row.Season:00}E{row.Number:00}", row.FileId, row.Watched, row.PositionS, row.DurationS, row.Missing);
        Meta = MetaOf(row);
        _airs = DateOf(row);
        CanRemove = row.CanRemove;
        WithParts(row);
        RaiseAll();
    }

    internal void Refresh(FileView file)
    {
        Update(file.Name, file.Hidden);
        Set(PartLabel(file), null, file.FileId, file.Watched, file.PositionS, file.DurationS, file.Missing);
        Meta = file.RelPath;
        CanRemove = file.CanRemove;
        RaiseAll();
    }

    private void Set(string? label, string? code, int? fileId, bool watched, double positionS, double durationS, bool missing)
    {
        Label = label;
        Code = code;
        PositionS = positionS;
        DurationS = durationS;
        FileId = fileId;
        IsWatched = watched;
        Missing = missing;
        Progress = !watched && durationS > 0 ? Math.Clamp(positionS / durationS, 0, 1) : 0;
        StatusText = fileId is null ? watched ? "Watched · No file" : "No file"
            : missing ? "File missing"
            : watched ? "Watched"
            : positionS > 0 ? TimeText.Format(positionS)
            : "";
    }

    private void RaiseAll()
    {
        foreach (var name in Derived) OnPropertyChanged(name);
    }

    private static readonly string[] Derived =
    [
        nameof(Label), nameof(Code), nameof(PositionS), nameof(DurationS), nameof(FileId), nameof(IsWatched), nameof(Missing), nameof(Progress),
        nameof(HasProgress), nameof(Meta), nameof(StatusText), nameof(Facts), nameof(CanPlay), nameof(Resumes), nameof(PlayText), nameof(CanMarkWatched),
        nameof(WatchedText), nameof(IsCompact), nameof(ShowsFrame), nameof(HasMenu),
    ];

    /// <summary>"E04", or "Part 2" for a part of an episode. Null for a file with no episode.</summary>
    public string? Label { get; private set; }

    /// <summary>The rows of the episode's parts, listed under it. Empty for an episode in one file.</summary>
    public IReadOnlyList<EpisodeItem> Parts { get; internal set; } = [];

    public int Number { get; private set; }

    internal int SeasonNumber { get; private set; }

    /// <summary>The episode's ratings, the one shown first leading. Empty for none.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<RatingPick> Ratings { get; private set; } = [];

    /// <summary>
    /// What the row draws: one place per source the listed season shows, in the same order on every row, blank where
    /// this episode has no rating from that source. That keeps each source in one column down the list.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<RatingSlot> RatingSlots { get; private set; } = [];

    /// <param name="columns">The sources the season's rows show, in column order, each as one of its ratings.</param>
    internal void SetRatings(IReadOnlyList<RatingPick> ratings, IReadOnlyList<RatingPick> columns)
    {
        if (!Ratings.SequenceEqual(ratings)) Ratings = ratings;

        var slots = columns
            .Select(column => ratings.Where(r => r.Source == column.Source).Select(r => new RatingSlot(r)).FirstOrDefault()
                ?? new RatingSlot(column with { Value = 0, IsEdited = false }, IsBlank: true))
            .ToList();
        if (!RatingSlots.SequenceEqual(slots)) RatingSlots = slots;
    }

    /// <summary>"S01E04", for the Play button. Null for a file with no episode.</summary>
    public string? Code { get; private set; }

    public double PositionS { get; private set; }

    /// <summary>The file's length in seconds; 0 when unknown.</summary>
    public double DurationS { get; private set; }

    public int? FileId { get; private set; }

    public bool IsWatched { get; private set; }

    public bool Missing { get; private set; }

    /// <summary>How far through the file the viewer is, 0 to 1; 0 hides the bar.</summary>
    public double Progress { get; private set; }

    public bool HasProgress => Progress > 0;

    /// <summary>"Watched", the time left off at, "File missing" or "No file". Empty for an episode not started.</summary>
    public string StatusText { get; private set; } = "";

    /// <summary>The air date and length of an episode, or the path of a loose file. Empty when nothing is known.</summary>
    public string Meta { get; private set; } = "";

    /// <summary>The episode the Play button starts: its row is marked.</summary>
    [ObservableProperty]
    public partial bool IsNext { get; internal set; }

    public bool CanPlay => FileId is not null && !Missing;

    /// <summary>Whether the row's Play button picks up where the file stopped.</summary>
    public bool Resumes => !IsWatched && PositionS > 0;

    /// <summary>The row's Play button.</summary>
    public string PlayText => Resumes ? "Resume" : "Play";

    /// <summary>One of a movie's several files: a lower row, with no picture or description.</summary>
    public bool IsCompact => _page.ListsMovieFiles;

    // ---- The episode's picture and description ----

    private string? _stillPath;
    private bool _detailsSettled; // no still is on its way, so the video may be read for a picture
    private bool _inView;
    private CancellationTokenSource? _frameRun;

    /// <summary>What the episode is about. Null for a file, and while no source says.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOverview))]
    public partial string? Overview { get; private set; }

    public bool HasOverview => !string.IsNullOrEmpty(Overview);

    /// <summary>The row keeps a place for the episode's picture.</summary>
    public bool ShowsFrame => !IsCompact && _page.ShowsEpisodeFrames;

    /// <summary>The picture's file: the source's still, else a frame of the video. Null until it is found, and when there is none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFrame))]
    public partial string? FramePath { get; private set; }

    public bool HasFrame => FramePath is not null;

    /// <param name="settled">The source has answered, or can't: an episode without a still has none coming.</param>
    internal void SetDetails(string? overview, string? stillPath, bool settled)
    {
        Overview = overview;
        _detailsSettled = settled;
        if (_stillPath != stillPath)
        {
            _stillPath = stillPath;
            StopLoadingFrame();
            FramePath = null;
        }

        _ = LoadFrameAsync();
    }

    /// <summary>The row came on screen or left it. A picture is only looked for while it is there.</summary>
    internal void SetInView(bool inView)
    {
        _inView = inView;
        if (inView) _ = LoadFrameAsync();
        else StopLoadingFrame();
    }

    internal void RaiseFrameShown()
    {
        OnPropertyChanged(nameof(ShowsFrame));
        _ = LoadFrameAsync();
    }

    private void StopLoadingFrame()
    {
        _frameRun?.Cancel();
        _frameRun = null;
    }

    private async Task LoadFrameAsync()
    {
        if (!_inView || !ShowsFrame || HasFrame || _frameRun is not null || (_stillPath is null && !_detailsSettled)) return;

        using var run = new CancellationTokenSource();
        _frameRun = run;
        try
        {
            var found = _stillPath is { } still ? await _page.LoadStillAsync(still, run.Token) : null;
            if (found is null && _detailsSettled && CanPlay && FileId is { } file) found = await _page.FrameOfFileAsync(file, run.Token);
            if (ReferenceEquals(_frameRun, run)) FramePath = found;
        }
        catch (OperationCanceledException)
        {
            // The row left the screen, or its still changed.
        }
        finally
        {
            if (ReferenceEquals(_frameRun, run)) _frameRun = null;
        }
    }

    public bool CanMarkWatched => FileId is not null;

    public string WatchedText => IsWatched ? "Mark unwatched" : "Mark watched";

    /// <summary>
    /// What the episode's right-click menu offers for playing its file, in two groups: playing, then watched state.
    /// "Reset progress" forgets both the watched flag and the place the file was left at. Unwatching alone keeps a place
    /// that isn't the end.
    /// </summary>
    public IReadOnlyList<MenuEntry> PlaybackMenu()
    {
        if (FileId is null) return [];

        var play = new List<MenuEntry>(5);
        var watched = new List<MenuEntry>(2);
        if (CanPlay)
        {
            var resumes = !IsWatched && PositionS > 0;
            var header = resumes ? "Resume" : "Play";
            var playIn = PlayerChoice.Menu(_page.Players, header + " in", player => _page.PlayFileAsync(FileId.Value, player)).FirstOrDefault();
            play.Add(new(header, PlayAsync) { Split = playIn });
            if (resumes)
                play.Add(new("Play from start", () => _page.PlayFileAsync(FileId.Value, fromStart: true)));
            if (_page.CanStartRooms) play.Add(new("Watch together", () => _page.StartRoomAsync(FileId.Value)));
            if (_page.Players.Any(p => p.SupportsTrackPreferences))
            {
                play.Add(new("Set audio & subtitles", () => _page.EditFileTracksAsync(FileId.Value))
                {
                    Badge = _page.HasEditedTracks ? "edited" : null,
                });
            }
        }

        if (!IsWatched) watched.Add(new("Mark watched", ToggleWatchedAsync));
        if (IsWatched || PositionS > 0) watched.Add(new("Reset progress", ResetProgressAsync));
        return MenuEntry.Grouped(play, watched);
    }

    /// <summary>Media info and File Explorer, for a file on this PC.</summary>
    public IReadOnlyList<MenuEntry> FileMenu() => FileId is { } id ? _page.FileMenu(id, Name, Missing) : [];

    /// <summary>The row's menu has something in it.</summary>
    public bool HasMenu => CanEdit || CanRate || FileId is not null;

    /// <summary>Rename, on a PC that may edit.</summary>
    public IReadOnlyList<MenuEntry> EditMenu() => !CanEdit ? [] :
    [
        new("Rename", () =>
        {
            BeginRenameCommand.Execute(null);
            return Task.CompletedTask;
        }),
    ];

    /// <summary>Hide or Show, on a PC that may edit. It goes with what removes the row.</summary>
    public IReadOnlyList<MenuEntry> HideMenu() => !CanEdit ? [] : [new(HideText, () => ToggleHiddenCommand.ExecuteAsync(null))];

    /// <summary>The file is missing from a folder that could be read, so it can leave the library.</summary>
    public bool CanRemove { get; private set; }

    /// <summary>What the row's own right-click menu adds: "Remove from library" for a missing file, on a PC that may edit.</summary>
    public IReadOnlyList<MenuEntry> RowMenu() => CanRemove && CanEdit
        ? [new MenuEntry(MissingFiles.Remove, () => _page.RemoveMissingAsync(Kind, Id, Name)) { IsDanger = true }]
        : [];

    /// <summary>
    /// What the menu offers for the match of the row's file, on a PC that may edit: "Set episode" on a show, and
    /// "Fix match" for the file alone. An episode held in parts offers both on its parts' rows.
    /// </summary>
    public IReadOnlyList<MenuEntry> MatchMenu()
    {
        if (!CanEdit || FileId is not { } file || _partFiles.Count > 0) return [];

        var entries = new List<MenuEntry>(2);
        if (_page.CanSetEpisode) entries.Add(new("Set episode", () => _page.SetEpisodeAsync(file, Name)));
        entries.Add(new("Fix match for this file", () => _page.FixFileMatchAsync(file, Name)));
        return entries;
    }

    // An episode in parts resets every part, and is marked as a whole.
    private async Task ResetProgressAsync()
    {
        if (FileId is not { } file) return;

        IReadOnlyList<int> files = _partFiles.Count > 0 ? [.. _partFiles.Select(p => p.FileId)] : [file];
        foreach (var id in files) await _page.ResetProgressAsync(id);
    }

    [RelayCommand]
    private Task ToggleWatchedAsync()
    {
        if (FileId is not { } file) return Task.CompletedTask;

        var target = !IsWatched;
        return _partFiles.Count > 0
            ? _page.SetWatchedAsync([.. _partFiles.Where(p => p.Watched != target).Select(p => p.FileId)], target)
            : _page.SetWatchedAsync(file, target);
    }

    [RelayCommand]
    private Task PlayAsync() => FileId is { } file && CanPlay ? _page.PlayFileAsync(file) : Task.CompletedTask;
}

public static class TimeText
{
    /// <summary>"23:10", or "1:02:10" from an hour on.</summary>
    public static string Format(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Clamp(Math.Floor(seconds), 0, ProgressEntry.MaxSeconds));
        return time.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{time.Minutes}:{time.Seconds:00}");
    }

    /// <summary>"00:47:39": always hours, minutes and seconds.</summary>
    public static string Clock(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Clamp(Math.Floor(seconds), 0, ProgressEntry.MaxSeconds));
        return string.Create(CultureInfo.InvariantCulture, $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}");
    }
}
