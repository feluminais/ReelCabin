using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Addons;
using ReelCabin.Core.Addons;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>A picture on a wide tile: a drawing that comes with the app, or a file that is looked for while the tile shows.</summary>
[SuppressMessage("Design", "CA1001", Justification = "Each search disposes its own source when it ends.")]
public sealed partial class TilePicture : ObservableObject
{
    private readonly Func<CancellationToken, Task<string?>>? _find;
    private CancellationTokenSource? _looking;
    private bool _without; // looked, and there is none

    private TilePicture(string key, string? title) => (Key, Title) = (key, title);

    /// <param name="key">Two pictures with the same key are the same.</param>
    /// <param name="title">What its place says while there is no picture.</param>
    /// <param name="find">Finds the file. Null when there is none.</param>
    public TilePicture(string key, string? title, Func<CancellationToken, Task<string?>> find)
        : this(key, title) => _find = find;

    public static TilePicture Of(Drawing drawing) => new($"drawing:{drawing.Key}", null) { Drawing = drawing };

    /// <summary>The place of a tile with no picture to find, which says <paramref name="title"/>.</summary>
    public static TilePicture None(string title) => new("none", title);

    internal string Key { get; }

    public string? Title { get; }

    public Drawing? Drawing { get; private init; }

    public bool IsDrawing => Drawing is not null;

    [ObservableProperty]
    public partial string? Path { get; private set; }

    internal bool IsLooking => _looking is not null;

    internal void Request()
    {
        if (_find is not null && Path is null && !_without && _looking is null) _ = LookAsync(_find);
    }

    internal void Cancel()
    {
        _looking?.Cancel();
        _looking = null;
    }

    private async Task LookAsync(Func<CancellationToken, Task<string?>> find)
    {
        var looking = _looking = new CancellationTokenSource();
        try
        {
            var path = await find(looking.Token);
            if (!ReferenceEquals(looking, _looking)) return;

            Path = path;
            _without = path is null;
        }
        catch (OperationCanceledException)
        {
            // Scrolled away. The next time the tile shows it is looked for again.
        }
        finally
        {
            if (ReferenceEquals(looking, _looking)) _looking = null;
            looking.Dispose();
        }
    }
}

/// <summary>A wide tile on the Other media page: a video, or a group of them.</summary>
public abstract partial class WideTileViewModel(object source, string key, string name, IReadOnlyList<TilePicture> pictures)
    : PosterItemViewModel(source, key, name)
{
    private readonly TilePicture[] _pictures = [.. pictures];

    /// <summary>One picture, or three: a large one and two beside it.</summary>
    public IReadOnlyList<TilePicture> Pictures => _pictures;

    public TilePicture First => Pictures[0];

    /// <summary>The picture of a tile that has one.</summary>
    public TilePicture? Whole => IsMosaic ? null : First;

    /// <summary>The large one of three.</summary>
    public TilePicture? Large => IsMosaic ? First : null;

    public TilePicture? Second => IsMosaic ? Pictures[1] : null;

    public TilePicture? Third => IsMosaic ? Pictures[2] : null;

    public bool IsMosaic => Pictures.Count > 2;

    public abstract string Subtitle { get; }

    /// <summary>In the picture's corner. Null for none.</summary>
    public virtual string? Badge => null;

    public bool HasBadge => Badge is not null;

    public virtual double Progress => 0;

    public bool HasProgress => Progress > 0;

    /// <summary>A click starts a video.</summary>
    public virtual bool Plays => false;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>Takes over the pictures that are the same on the tile this one replaces, so they are not looked for again.</summary>
    internal void Inherit(WideTileViewModel before)
    {
        for (var i = 0; i < _pictures.Length && i < before._pictures.Length; i++)
        {
            if (_pictures[i].Key == before._pictures[i].Key) _pictures[i] = before._pictures[i];
        }
    }

    public override bool IsLookingForPoster => Pictures.Any(p => p.IsLooking);

    public override void RequestPoster()
    {
        foreach (var picture in Pictures) picture.Request();
    }

    public override void CancelPoster()
    {
        foreach (var picture in Pictures) picture.Cancel();
    }

    /// <summary>"4:05", "1:02:33".</summary>
    internal static string Length(double seconds)
    {
        var length = TimeSpan.FromSeconds(Math.Max(1, Math.Round(seconds)));
        return length.ToString(length.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);
    }
}

/// <summary>A video on the Other media page. A click plays it.</summary>
/// <param name="lengthS">In seconds. Null while it isn't known.</param>
/// <param name="groupName">Shown where videos of several groups are listed together.</param>
public sealed class VideoTileViewModel(
    ShelvedVideo video, double? lengthS, string? groupName, TilePicture picture, Action<VideoTileViewModel> open)
    : WideTileViewModel((video, lengthS, groupName), KeyOf(video.File.FileId), video.Name, [picture]), ISelectableItem
{
    public int FileId => video.File.FileId;

    public ShelvedVideo Video => video;

    public double? LengthS => lengthS;

    public bool IsWatched => video.File.Watched;

    /// <summary>It was left somewhere in the middle.</summary>
    public bool Resumes => !IsWatched && video.File.PositionS > 0;

    public override bool Plays => true;

    public override string? Badge => lengthS is { } length ? Length(length) : null;

    public override double Progress => Resumes && lengthS > 0 ? Math.Clamp(video.File.PositionS / lengthS.Value, 0, 1) : 0;

    public override string Subtitle => string.Join(" · ", ((string?[])
    [
        video.File.Written.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture),
        groupName,
        IsWatched ? "Watched" : null,
    ]).OfType<string>());

    public static string KeyOf(int fileId) => string.Create(CultureInfo.InvariantCulture, $"v{fileId}");

    protected override void OnOpen() => open(this);
}

/// <summary>A group on the Other media page. A click opens it.</summary>
public sealed class GroupTileViewModel(
    VideoGroup group, int count, double totalS, IReadOnlyList<TilePicture> pictures, Action<GroupTileViewModel> open)
    : WideTileViewModel((group, count, totalS, string.Join('|', pictures.Select(p => p.Key))), KeyOf(group.Id), group.Name, pictures)
{
    public int Id => group.Id;

    public VideoGroup Group => group;

    public override string Subtitle =>
        Plural.Of(count, "video") + (totalS > 0 ? $" · {MediaInfoViewModel.FormatDuration(totalS)}" : "");

    public static string KeyOf(int groupId) => string.Create(CultureInfo.InvariantCulture, $"g{groupId}");

    protected override void OnOpen() => open(this);
}
