using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Rendering;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// A folder silhouette (tab at the top-left over a rounded body) that can be filled, outlined, or both.
/// The outline is inset by half its stroke width so its outer edge matches the fill without clipping at the bounds.
/// </summary>
public sealed class FolderShape : Control, ICustomHitTest
{
    public static readonly StyledProperty<IBrush?> BackgroundProperty =
        Border.BackgroundProperty.AddOwner<FolderShape>();

    public static readonly StyledProperty<IBrush?> BorderBrushProperty =
        Border.BorderBrushProperty.AddOwner<FolderShape>();

    public static readonly StyledProperty<Thickness> BorderThicknessProperty =
        Border.BorderThicknessProperty.AddOwner<FolderShape>();

    public static readonly StyledProperty<double> TabWidthProperty =
        AvaloniaProperty.Register<FolderShape, double>(nameof(TabWidth), 64);

    public static readonly StyledProperty<double> TabHeightProperty =
        AvaloniaProperty.Register<FolderShape, double>(nameof(TabHeight), 12);

    public static readonly StyledProperty<double> CornerRadiusProperty =
        AvaloniaProperty.Register<FolderShape, double>(nameof(CornerRadius), 8);

    public static readonly StyledProperty<Color?> TintProperty =
        AvaloniaProperty.Register<FolderShape, Color?>(nameof(Tint));

    private Size _cachedSize;
    private double _cachedTabWidth;
    private double _cachedTabHeight;
    private double _cachedCornerRadius;
    private double _cachedThickness;
    private StreamGeometry? _fill;
    private StreamGeometry? _stroke;

    static FolderShape() => AffectsRender<FolderShape>(
        BackgroundProperty, BorderBrushProperty, BorderThicknessProperty,
        TabWidthProperty, TabHeightProperty, CornerRadiusProperty, TintProperty);

    public IBrush? Background
    {
        get => GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    public IBrush? BorderBrush
    {
        get => GetValue(BorderBrushProperty);
        set => SetValue(BorderBrushProperty, value);
    }

    public Thickness BorderThickness
    {
        get => GetValue(BorderThicknessProperty);
        set => SetValue(BorderThicknessProperty, value);
    }

    public double TabWidth
    {
        get => GetValue(TabWidthProperty);
        set => SetValue(TabWidthProperty, value);
    }

    public double TabHeight
    {
        get => GetValue(TabHeightProperty);
        set => SetValue(TabHeightProperty, value);
    }

    public double CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    /// <summary>A colour that fills the folder in place of <see cref="Background"/>. Null keeps the theme's.</summary>
    public Color? Tint
    {
        get => GetValue(TintProperty);
        set => SetValue(TintProperty, value);
    }

    public bool HitTest(Point point)
    {
        if (Background is null) return false;
        EnsureGeometry(Bounds.Size);
        return _fill?.FillContains(point) == true;
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0) return;

        EnsureGeometry(size);

        if ((Tint is { } tint ? new ImmutableSolidColorBrush(tint) : Background) is { } fill && _fill is not null)
            context.DrawGeometry(fill, null, _fill);

        var thickness = StrokeWidth();
        if (thickness > 0 && BorderBrush is { } brush && brush is not ISolidColorBrush { Color.A: 0 } && _stroke is not null)
            context.DrawGeometry(null, new Pen(brush, thickness, lineJoin: PenLineJoin.Miter), _stroke);
    }

    private double StrokeWidth() => Math.Max(0, BorderThickness.Left);

    private void EnsureGeometry(Size size)
    {
        var tabW = TabWidth;
        var tabH = TabHeight;
        var radius = CornerRadius;
        var thickness = StrokeWidth();

        if (_fill is not null
            && _cachedSize == size
            && _cachedTabWidth == tabW
            && _cachedTabHeight == tabH
            && _cachedCornerRadius == radius
            && _cachedThickness == thickness)
        {
            return;
        }

        _cachedSize = size;
        _cachedTabWidth = tabW;
        _cachedTabHeight = tabH;
        _cachedCornerRadius = radius;
        _cachedThickness = thickness;

        _fill = Build(size.Width, size.Height, tabW, tabH, radius, inset: 0);
        _stroke = thickness > 0 ? Build(size.Width, size.Height, tabW, tabH, radius, inset: thickness / 2) : null;
    }

    internal static StreamGeometry Build(double width, double height, double tabWidth, double tabHeight, double radius, double inset)
    {
        var geometry = new StreamGeometry();
        if (width <= 0 || height <= 0) return geometry;

        var d = Math.Max(0, inset);
        var tabW = Math.Clamp(tabWidth, 0, width);
        var tabH = Math.Clamp(tabHeight, 0, height);
        var r = Math.Max(0, Math.Min(radius, Math.Min(tabW / 2, Math.Min(tabH, Math.Min(width - tabW, (height - tabH) / 2)))));
        var c = Math.Max(r, d);
        var ri = Math.Max(0, r - d);
        var arc = new Size(ri, ri);

        using var ctx = geometry.Open();
        ctx.BeginFigure(new Point(d, c), isFilled: true);

        // Tab top-left
        ArcOrLine(ctx, new Point(c, d), arc, ri);
        // Tab top edge
        ctx.LineTo(new Point(tabW - c, d));
        // Tab top-right
        ArcOrLine(ctx, new Point(tabW - d, c), arc, ri);
        // Tab right edge down to the inner corner, then body top edge
        ctx.LineTo(new Point(tabW - d, tabH + d));
        ctx.LineTo(new Point(width - c, tabH + d));
        // Body top-right
        ArcOrLine(ctx, new Point(width - d, tabH + c), arc, ri);
        // Body right edge
        ctx.LineTo(new Point(width - d, height - c));
        // Body bottom-right
        ArcOrLine(ctx, new Point(width - c, height - d), arc, ri);
        // Body bottom edge
        ctx.LineTo(new Point(c, height - d));
        // Body bottom-left
        ArcOrLine(ctx, new Point(d, height - c), arc, ri);

        ctx.EndFigure(isClosed: true);
        return geometry;
    }

    private static void ArcOrLine(StreamGeometryContext ctx, Point to, Size size, double radius)
    {
        if (radius > 0)
            ctx.ArcTo(to, size, rotationAngle: 0, isLargeArc: false, SweepDirection.Clockwise);
        else
            ctx.LineTo(to);
    }
}
