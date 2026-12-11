using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ReelCabin.Desktop.Sizing;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// A poster picture. It decodes the file on a background thread at <see cref="DecodeWidth"/> (never at the file's full
/// size), shares decoded bitmaps app-wide through a cache of <see cref="CacheCapacity"/>, and shows the title on a plain
/// block while there is no picture: no path, a file that can't be read, or a decode still running. A picture whose
/// decode ends while the control is on screen fades in over the block. One the cache holds is drawn at once. Setting
/// the path the control already shows changes nothing, so a refresh doesn't flicker.
/// </summary>
public sealed class PosterImage : Control
{
    /// <summary>How many decoded posters the app keeps in memory.</summary>
    public const int CacheCapacity = 300;

    /// <summary>How many it keeps with low-spec mode's lighter posters.</summary>
    public const int LightCacheCapacity = 150;

    /// <summary>The capacity of the cache every PosterImage in the app shares.</summary>
    public static int SharedCacheCapacity
    {
        get => Shared.Capacity;
        set => Shared.Capacity = value;
    }

    public static readonly StyledProperty<string?> LocalPathProperty =
        AvaloniaProperty.Register<PosterImage, string?>(nameof(LocalPath));

    public static readonly StyledProperty<int> DecodeWidthProperty =
        AvaloniaProperty.Register<PosterImage, int>(nameof(DecodeWidth), 240);

    public static readonly StyledProperty<int> BlurProperty =
        AvaloniaProperty.Register<PosterImage, int>(nameof(Blur));

    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<PosterImage, string?>(nameof(Title));

    /// <summary>How long a picture takes to fade in.</summary>
    public static readonly TimeSpan FadeIn = TimeSpan.FromMilliseconds(140);

    private static readonly LeaseCache<Bitmap> Shared = new(CacheCapacity);
    private static readonly Dictionary<string, Task<Bitmap?>> Decoding = []; // UI thread only

    private LeaseCache<Bitmap>.Entry? _lease;
    private string? _key;
    private string? _shownFile; // the file and width of the picture shown, whatever its blur
    private int _generation;
    private bool _attached;
    private bool _suspended;
    private IBrush? _blockBrush;
    private IBrush? _textBrush;
    private FormattedText? _text;
    private Size _textSize;
    private double _opacity = 1; // of the picture over the block, while it fades in
    private int _fade;

    static PosterImage()
    {
        AffectsRender<PosterImage>(TitleProperty);
        LocalPathProperty.Changed.AddClassHandler<PosterImage>((image, _) => image.Reload());
        DecodeWidthProperty.Changed.AddClassHandler<PosterImage>((image, _) => image.Reload());
        BlurProperty.Changed.AddClassHandler<PosterImage>((image, _) => image.Reload());
        TitleProperty.Changed.AddClassHandler<PosterImage>((image, _) => image._text = null);
    }

    public PosterImage()
    {
        ActualThemeVariantChanged += OnThemeChanged;
        // A panel that recycles a view may only hide it: a hidden image lets go of its bitmap like a detached one.
        PropertyChanged += (_, e) =>
        {
            if (e.Property.Name == nameof(IsEffectivelyVisible)) Reload();
        };
    }

    /// <summary>
    /// Set by a panel that keeps views for reuse (an <c>ItemsRepeater</c> pool) while they are off screen: the image lets
    /// go of its bitmap and stops decoding until it is set back.
    /// </summary>
    public bool Suspended
    {
        get => _suspended;
        set
        {
            if (_suspended == value) return;

            _suspended = value;
            Reload();
        }
    }

    /// <summary>The cached image file to show, or null for the placeholder.</summary>
    public string? LocalPath
    {
        get => GetValue(LocalPathProperty);
        set => SetValue(LocalPathProperty, value);
    }

    /// <summary>The width, in pixels, the picture is decoded at: the width it is drawn at.</summary>
    public int DecodeWidth
    {
        get => GetValue(DecodeWidthProperty);
        set => SetValue(DecodeWidthProperty, value);
    }

    /// <summary>
    /// How much the picture is blurred, 0 to 100. It is blurred once, as it is decoded, and the cache keeps the result,
    /// so drawing it costs the same as a sharp one.
    /// </summary>
    public int Blur
    {
        get => GetValue(BlurProperty);
        set => SetValue(BlurProperty, value);
    }

    /// <summary>What the placeholder says.</summary>
    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>The picture being shown, or null while the placeholder is.</summary>
    public Bitmap? Image => _lease?.Value;

    private bool Active => _attached && !_suspended && IsEffectivelyVisible;

    public bool ShowsPlaceholder => Image is null;

    public string? PlaceholderText => Title;

    /// <summary>A decode is running for the current path.</summary>
    public bool IsLoading { get; private set; }

    /// <summary>The picture is fading in.</summary>
    public bool IsFadingIn => _opacity < 1;

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        if (Image is { } bitmap && bitmap.Size.Width > 0 && bitmap.Size.Height > 0)
        {
            if (IsFadingIn) RenderPlaceholder(context, bounds);

            // Fill the box, crop what overflows.
            var scale = Math.Max(bounds.Width / bitmap.Size.Width, bounds.Height / bitmap.Size.Height);
            var size = new Size(bitmap.Size.Width * scale, bitmap.Size.Height * scale);
            var target = new Rect((bounds.Width - size.Width) / 2, (bounds.Height - size.Height) / 2, size.Width, size.Height);
            using (context.PushOpacity(_opacity))
            using (context.PushClip(bounds))
                context.DrawImage(bitmap, new Rect(bitmap.Size), target);
            return;
        }

        RenderPlaceholder(context, bounds);
    }

    private void RenderPlaceholder(DrawingContext context, Rect bounds)
    {
        context.DrawRectangle(_blockBrush ?? Brushes.Gray, null, bounds);
        if (string.IsNullOrWhiteSpace(Title)) return;

        const double margin = 10;
        var available = new Size(Math.Max(0, bounds.Width - 2 * margin), Math.Max(0, bounds.Height - 2 * margin));
        if (_text is null || _textSize != available)
        {
            _text = new FormattedText(Title, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface.Default, 14, _textBrush ?? Brushes.White)
            {
                MaxTextWidth = available.Width,
                MaxTextHeight = available.Height,
                TextAlignment = TextAlignment.Center,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            _textSize = available;
        }

        context.DrawText(_text, new Point(margin, Math.Max(margin, (bounds.Height - _text.Height) / 2)));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        ReadBrushes();
        Reload();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        Reload(); // lets go of the bitmap, which the cache may then dispose
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        ReadBrushes();
        _text = null;
        InvalidateVisual();
    }

    private void ReadBrushes()
    {
        _blockBrush = FindBrush("PosterPlaceholderBrush");
        _textBrush = FindBrush("MutedTextBrush");
    }

    private IBrush? FindBrush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var found) ? found as IBrush : null;

    // Shows what the current path and width call for, with as little change on screen as possible.
    private void Reload()
    {
        var path = LocalPath;
        var width = DecodeWidth;
        var blur = Blur;
        if (!Active || string.IsNullOrEmpty(path) || width <= 0)
        {
            _generation++;
            IsLoading = false;
            Show(null, null);
            return;
        }

        var file = $"{width}|{path}";
        var key = blur > 0 ? $"{blur}%{file}" : file;
        if (key == _key) return; // the same picture again: keep what is there

        var generation = ++_generation;
        var cached = Shared.Acquire(key);
        if (cached is not null)
        {
            IsLoading = false;
            Show(cached, key);
            _shownFile = file;
            return;
        }

        // A different picture that isn't ready: show the placeholder, not the previous title's poster. The same one
        // with another blur stays until the new one is there.
        IsLoading = true;
        if (file == _shownFile && Image is not null) _key = key;
        else Show(null, key);
        _ = LoadAsync(key, path, width, blur, file, generation);
    }

    private async Task LoadAsync(string key, string path, int width, int blur, string file, int generation)
    {
        if (!Decoding.TryGetValue(key, out var decode))
        {
            Decoding[key] = decode = Task.Run(() => Decode(path, width, blur));
        }

        var bitmap = await decode; // resumes on the UI thread
        if (Decoding.TryGetValue(key, out var current) && ReferenceEquals(current, decode)) Decoding.Remove(key);

        // The first control back stores the bitmap. The others find it there.
        var entry = Shared.Acquire(key) ?? Shared.Add(key, bitmap);
        if (generation != _generation || !Active)
        {
            Shared.Release(entry); // the control moved on while this decoded
            return;
        }

        IsLoading = false;
        var replaces = Image is not null; // the same picture with another blur: nothing to fade in over
        Show(entry, key);
        _shownFile = file;
        if (entry.Value is not null && !replaces) StartFadeIn();
    }

    private void Show(LeaseCache<Bitmap>.Entry? entry, string? key)
    {
        var old = _lease;
        _lease = entry;
        _key = key;
        _shownFile = null;
        _opacity = 1;
        _fade++; // ends a fade of the picture before
        if (old is not null) Shared.Release(old);
        InvalidateVisual();
    }

    // The block has been on screen, so the picture must not replace it in one frame.
    private void StartFadeIn()
    {
        if (StillMotion.On || TopLevel.GetTopLevel(this) is not { } top) return;

        _opacity = 0;
        var fade = _fade;
        TimeSpan? from = null;
        top.RequestAnimationFrame(Step);

        void Step(TimeSpan now)
        {
            if (fade != _fade) return;

            from ??= now;
            _opacity = Active ? Math.Min(1, (now - from.Value) / FadeIn) : 1;
            InvalidateVisual();
            if (IsFadingIn) top.RequestAnimationFrame(Step);
        }
    }

    private static Bitmap? Decode(string path, int width, int blur)
    {
        try
        {
            if (blur > 0) return PosterPhoto.Blurred(path, width, blur);

            using var stream = File.OpenRead(path);
            return Bitmap.DecodeToWidth(stream, width, BitmapInterpolationMode.MediumQuality);
        }
        catch (Exception)
        {
            return null; // missing, locked or not an image: the placeholder stays
        }
    }
}
