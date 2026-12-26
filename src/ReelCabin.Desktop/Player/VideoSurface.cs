using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// Shows a film's picture, with black where it doesn't reach. It never draws for a new frame by itself, takes no clicks away
/// from what is around it, and the film plays on whether or not a surface shows it.
/// </summary>
public sealed class VideoSurface : Control
{
    /// <summary>The picture shown. Setting the same one on another surface, also in another window, moves it there.</summary>
    public static readonly StyledProperty<FilmPicture?> PictureProperty = AvaloniaProperty.Register<VideoSurface, FilmPicture?>(nameof(Picture));

    private TopLevel? _window;

    public FilmPicture? Picture
    {
        get => GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var all = new Rect(Bounds.Size);
        context.FillRectangle(Brushes.Black, all);
        Picture?.DrawIn(context, all);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this);
        if (_window is not null) _window.ScalingChanged += OnScalingChanged;
        Show();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_window is not null) _window.ScalingChanged -= OnScalingChanged;
        _window = null;
        Picture?.HideFrom(this);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PictureProperty)
        {
            (change.OldValue as FilmPicture)?.HideFrom(this);
            Show();
            InvalidateVisual();
        }
        else if (change.Property == BoundsProperty)
        {
            Fit();
        }
    }

    // A window that moved to a screen with another scaling covers another number of pixels at the same size.
    private void OnScalingChanged(object? sender, EventArgs e) => Fit();

    private void Show()
    {
        if (_window is null || Picture is not { } picture) return;
        picture.ShowIn(this);
        Fit();
    }

    private void Fit()
    {
        if (_window is not null && Bounds is { Width: > 0, Height: > 0 }) Picture?.Resize(Bounds.Size, _window.RenderScaling);
    }
}
