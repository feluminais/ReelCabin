using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ReelCabin.Desktop.Player;

/// <summary>How far the film is, along the edge of the small window. It draws itself again only when its end moves by a pixel.</summary>
public sealed class ThinLine : Control
{
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<ThinLine, IBrush?>(nameof(Fill));

    private static readonly IBrush Rest = new SolidColorBrush(Colors.White, 0.30).ToImmutable();

    private double _value;
    private int _pixels;

    static ThinLine() => AffectsRender<ThinLine>(FillProperty);

    public ThinLine() => (Height, IsHitTestVisible) = (3, false);

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <summary>From 0 to 1.</summary>
    public double Value
    {
        get => _value;
        set
        {
            _value = value;
            if (Pixels() != _pixels) InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        _pixels = Pixels();
        context.FillRectangle(Rest, new Rect(Bounds.Size));
        if (Fill is { } fill && _pixels > 0) context.FillRectangle(fill, new Rect(0, 0, _pixels / Scaling, Bounds.Height));
    }

    private double Scaling => TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

    private int Pixels() => (int)Math.Round(_value * Bounds.Width * Scaling);
}
