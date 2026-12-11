using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>A collection on the Collections page: a folder tile with its name, how many titles it holds and some of their posters.</summary>
public sealed partial class CollectionTileViewModel : PosterItemViewModel
{
    private const int PreviewCount = 4;

    private readonly Action<CollectionTileViewModel> _open;

    private CollectionTileViewModel(
        TileSource source, PosterCardViewModel? photo, IReadOnlyList<PosterCardViewModel> previews, Action<CollectionTileViewModel> open)
        : base(source, $"c{source.Id}", source.Name)
    {
        Id = source.Id;
        Count = source.Count;
        Photo = photo;
        Previews = previews;
        _open = open;
    }

    public int Id { get; }

    public int Count { get; }

    public string CountText => Plural.Of(Count, "title");

    /// <summary>The photo chosen for the tile, which it shows in place of the previews. Null when there is none.</summary>
    public PosterCardViewModel? Photo { get; }

    public bool HasPhoto => Photo is not null;

    /// <summary>Cards of their own for the first titles that have a poster, so the tile asks for pictures on its own.</summary>
    public IReadOnlyList<PosterCardViewModel> Previews { get; }

    /// <summary>What the collection has of its own, which may be nothing.</summary>
    public CollectionLook Look { get; private set; } = new();

    /// <summary>The folder's colour. Null is the theme's.</summary>
    [ObservableProperty]
    public partial Color? Tint { get; private set; }

    /// <summary>How much the photo is blurred, 0 to 100.</summary>
    [ObservableProperty]
    public partial int Blur { get; private set; }

    private IEnumerable<PosterCardViewModel> Pictures => Photo is null ? Previews : [Photo];

    public override bool IsLookingForPoster => Pictures.Any(p => p.IsLookingForPoster);

    /// <param name="saved">Its watchlist titles, which count and lend their posters after the library's.</param>
    /// <param name="previous">The tile this collection had before, or null: an unchanged one is kept.</param>
    public static CollectionTileViewModel For(
        CollectionView collection, PosterLoader loader, Action<CollectionTileViewModel> open,
        IReadOnlyList<WatchlistEntry>? saved = null, CollectionTileViewModel? previous = null)
    {
        saved ??= [];
        var photo = collection.PosterPath is { } path ? PosterCardViewModel.Picture(path, collection.Name, loader) : null;
        var shown = photo is not null ? [] : collection.Titles.Where(t => t.PosterPath is not null)
            .Select(t => PosterCardViewModel.For(t, loader, _ => { }))
            .Concat(saved.Where(e => e.PosterPath is not null).Select(e => PosterCardViewModel.For(e, loader, _ => { }, _ => { })))
            .Take(PreviewCount).ToList();
        var source = new TileSource(
            collection.Id, collection.Name, collection.Titles.Count + saved.Count, collection.PosterPath ?? string.Join('|', shown.Select(c => c.PosterPath)));
        if (previous is not null && previous.Source.Equals(source)) return previous;

        foreach (var card in photo is null ? shown : [photo])
        {
            if (previous?.Pictures.FirstOrDefault(p => p.PosterPath == card.PosterPath) is { } old) card.Inherit(old);
        }

        return new CollectionTileViewModel(source, photo, shown, open);
    }

    /// <summary>Draws the tile with its collection's look, and with the app's where that leaves something open.</summary>
    public void Wear(CollectionLook look, CollectionLook app)
    {
        Look = look;
        var shown = look.Over(app);
        Tint = FolderColors.Parse(shown.Color);
        Blur = FolderColors.BlurOf(shown);
    }

    /// <summary>A second tile over the same pictures, to try a look on.</summary>
    public CollectionTileViewModel Sample() => new((TileSource)Source, Photo, Previews, _ => { });

    public override void RequestPoster()
    {
        foreach (var picture in Pictures) picture.RequestPoster();
    }

    public override void CancelPoster()
    {
        foreach (var picture in Pictures) picture.CancelPoster();
    }

    protected override void OnOpen() => _open(this);

    private sealed record TileSource(int Id, string Name, int Count, string Posters);
}
