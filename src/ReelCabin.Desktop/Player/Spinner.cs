using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// An arc that turns while it is on screen. The compositor turns it, so it neither waits for the UI thread nor keeps it busy.
/// </summary>
public sealed class Spinner : Control
{
    private static readonly TimeSpan Turn = TimeSpan.FromSeconds(0.9);

    static Spinner() => AffectsRender<Spinner>(TextElement.ForegroundProperty);

    public override void Render(DrawingContext context)
    {
        var thickness = Math.Max(2, Bounds.Width / 12);
        var radius = (Bounds.Width - thickness) / 2;
        var centre = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var arc = new StreamGeometry();
        using (var draw = arc.Open())
        {
            draw.BeginFigure(centre + new Point(0, -radius), isFilled: false);
            draw.ArcTo(centre + new Point(-radius, 0), new Size(radius, radius), 0, isLargeArc: true, SweepDirection.Clockwise);
            draw.EndFigure(isClosed: false);
        }

        context.DrawGeometry(null, new Pen(GetValue(TextElement.ForegroundProperty), thickness, lineCap: PenLineCap.Round), arc);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Spin();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Spin();
    }

    private void Spin()
    {
        if (ElementComposition.GetElementVisual(this) is not { } visual || Bounds.Width <= 0) return;
        visual.CenterPoint = new Vector3D(Bounds.Width / 2, Bounds.Height / 2, 0);
        var turn = visual.Compositor.CreateScalarKeyFrameAnimation();
        turn.InsertKeyFrame(0, 0);
        turn.InsertKeyFrame(1, MathF.Tau, new Avalonia.Animation.Easings.LinearEasing());
        turn.Duration = Turn;
        turn.IterationBehavior = AnimationIterationBehavior.Forever;
        visual.StartAnimation("RotationAngle", turn);
    }
}
