using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>A colour offered for a folder.</summary>
/// <param name="code">How a look stores it. Null for the colour of one's own.</param>
public sealed partial class FolderSwatch(string name, string? code) : ObservableObject
{
    public string Name => name;

    public string? Code => code;

    /// <summary>Null draws the folder in the theme's colour, and the custom one in all of them until a colour is picked.</summary>
    [ObservableProperty]
    public partial Color? Color { get; set; } = FolderColors.Parse(code);

    public bool IsCustom => code is null;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>
/// The colour and blur of a folder tile, for the app (Settings) or for one collection (its Folder look dialog). For a
/// collection, what it has none of its own of shows the app's.
/// </summary>
public sealed partial class CollectionLookEditor : ObservableObject
{
    public const double BlurStep = 10;

    private readonly CollectionLook? _app;
    private bool _typing;

    /// <param name="look">The look to start from.</param>
    /// <param name="app">The app's look, for a collection. Null when this is the app's own.</param>
    /// <param name="hasPhoto">The tile has a photo to blur.</param>
    public CollectionLookEditor(CollectionLook look, CollectionLook? app = null, bool hasPhoto = true)
    {
        _app = app;
        HasPhoto = hasPhoto;
        Swatches =
        [
            new FolderSwatch("Theme", CollectionLook.ThemeColor),
            .. FolderColors.Presets.Select(p => new FolderSwatch(p.Name, FolderColors.Code(p.Color))),
            new FolderSwatch("Custom", null),
        ];
        Show(look);
    }

    public IReadOnlyList<FolderSwatch> Swatches { get; }

    public bool HasPhoto { get; }

    /// <summary>What is kept: only what differs from what it falls back to.</summary>
    public CollectionLook Look { get; private set; } = new();

    private CollectionLook Shown => Look.Over(_app ?? new CollectionLook());

    /// <summary>The folder's colour. Null is the theme's.</summary>
    public Color? Tint => FolderColors.Parse(Shown.Color);

    /// <summary>The blur shown, 0 to 100.</summary>
    public double Blur
    {
        get => FolderColors.BlurOf(Shown);
        set
        {
            var percent = (int)Math.Round(value);
            if (percent == FolderColors.BlurOf(Shown)) return;

            Set(Look with { Blur = percent });
            Settle();
        }
    }

    public int BlurPercent => FolderColors.BlurOf(Shown);

    public string BlurText => BlurPercent == 0 ? "Off" : string.Create(CultureInfo.InvariantCulture, $"{BlurPercent}%");

    public bool CanReset => Look != new CollectionLook();

    /// <summary>The look was settled on: a click, the end of a drag, a colour typed. Not raised while the pointer drags.</summary>
    public event Action? Settled;

    // ---- A colour of one's own ----

    /// <summary>0 to 360.</summary>
    [ObservableProperty]
    public partial double Hue { get; set; }

    /// <summary>0 to 1.</summary>
    [ObservableProperty]
    public partial double Saturation { get; set; }

    /// <summary>0 to 1.</summary>
    [ObservableProperty]
    public partial double Brightness { get; set; }

    [ObservableProperty]
    public partial string Hex { get; set; } = "";

    /// <summary>Shows a look without settling on it.</summary>
    public void Show(CollectionLook look) => Set(look);

    public void Choose(FolderSwatch swatch)
    {
        if (swatch.Code is not { } code) return;

        Set(Look with { Color = code });
        Settle();
    }

    public void Reset()
    {
        Set(new CollectionLook());
        Settle();
    }

    /// <summary>Starts the colour of one's own from the colour shown, which stays until another is picked.</summary>
    public void StartCustom(Color shown)
    {
        (Hue, Saturation, Brightness) = Parts(shown);
        Type(FolderColors.Code(shown));
    }

    /// <summary>Takes a colour from the field or the hue strip while it is dragged.</summary>
    public void PickCustom(double hue, double saturation, double brightness)
    {
        (Hue, Saturation, Brightness) = (hue, saturation, brightness);
        var color = new HsvColor(1, hue, saturation, brightness).ToRgb();
        Type(FolderColors.Code(color));
        Set(Look with { Color = FolderColors.Code(color) });
    }

    public void Settle() => Settled?.Invoke();

    partial void OnHexChanged(string value)
    {
        if (_typing || FolderColors.Parse(value) is not { } color || color == Tint) return;

        (Hue, Saturation, Brightness) = Parts(color);
        Set(Look with { Color = FolderColors.Code(color) });
        Settle();
    }

    private void Type(string hex)
    {
        _typing = true;
        Hex = hex;
        _typing = false;
    }

    private static (double Hue, double Saturation, double Brightness) Parts(Color color)
    {
        var hsv = color.ToHsv();
        return (hsv.H, hsv.S, hsv.V);
    }

    private void Set(CollectionLook look)
    {
        // The app's own look falls back to the theme's colour and no blur, so those are not worth keeping.
        Look = _app is not null ? look : new CollectionLook
        {
            Color = look.Color == CollectionLook.ThemeColor ? null : look.Color,
            Blur = look.Blur == 0 ? null : look.Blur,
        };
        var shown = Tint is { } tint ? FolderColors.Code(tint) : CollectionLook.ThemeColor;
        var chosen = Swatches.FirstOrDefault(s => s.Code == shown) ?? Swatches[^1];
        foreach (var swatch in Swatches) swatch.IsSelected = ReferenceEquals(swatch, chosen);
        Swatches[^1].Color = chosen.IsCustom ? Tint : null;
        OnPropertyChanged(nameof(Look));
        OnPropertyChanged(nameof(Tint));
        OnPropertyChanged(nameof(Blur));
        OnPropertyChanged(nameof(BlurPercent));
        OnPropertyChanged(nameof(BlurText));
        OnPropertyChanged(nameof(CanReset));
    }
}

/// <summary>"Folder look" for one collection: the editor, and a copy of its tile that wears what is being chosen.</summary>
public sealed class CollectionLookViewModel
{
    public CollectionLookViewModel(CollectionTileViewModel tile, CollectionLook app)
    {
        Tile = tile.Sample();
        Editor = new CollectionLookEditor(tile.Look, app, tile.HasPhoto);
        Tile.Wear(Editor.Look, app);
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CollectionLookEditor.Look)) Tile.Wear(Editor.Look, app);
        };
    }

    public CollectionTileViewModel Tile { get; }

    public CollectionLookEditor Editor { get; }
}
