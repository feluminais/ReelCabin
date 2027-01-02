using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace ReelCabin.Desktop.Controls;

/// <summary>A drawing that comes with the app, cut to the shape of the control. It is decoded in the background.</summary>
public sealed class DrawingImage : Image
{
    public static readonly StyledProperty<Drawing?> DrawingProperty = AvaloniaProperty.Register<DrawingImage, Drawing?>(nameof(Drawing));

    private const int DecodeWidth = 420;

    private int _generation;

    public DrawingImage() => Stretch = Stretch.UniformToFill;

    protected override Type StyleKeyOverride => typeof(Image);

    public Drawing? Drawing
    {
        get => GetValue(DrawingProperty);
        set => SetValue(DrawingProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DrawingProperty && VisualRoot is not null) _ = LoadAsync();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _ = LoadAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _generation++;
        Show(null);
    }

    private async Task LoadAsync()
    {
        var generation = ++_generation;
        var drawing = Drawing;
        var picture = drawing is null ? null : await Task.Run(() =>
        {
            using var stream = drawing.Open();
            return Bitmap.DecodeToWidth(stream, DecodeWidth);
        });
        if (generation == _generation) Show(picture);
        else picture?.Dispose(); // another one was asked for meanwhile, or the control has gone
    }

    private void Show(Bitmap? picture)
    {
        var old = Source as Bitmap;
        Source = picture;
        old?.Dispose();
    }
}
