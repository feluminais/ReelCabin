using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace ReelCabin.Desktop.Tests.Support;

/// <summary>
/// Finds what a fixed-width box cuts off: a control drawn past the box's right edge, a line of text given less width
/// than it needs, or the box itself cut by what holds it (a flyout's own width cap, a scroller around it). A box with
/// a fixed width (a flyout panel, a dialog column) keeps that width while the text grows with the UI size and the
/// window, so the last item of a row slides out of sight and nothing reports it. Content scrolled inside the box is
/// left alone: it is meant to run past the edge.
/// </summary>
internal static class Overflow
{
    public static IReadOnlyList<string> In(Control box)
    {
        var found = new List<string>();
        foreach (var holder in box.GetVisualAncestors().OfType<Control>())
        {
            if (holder is ScrollViewer scroller && scroller.Extent.Width > scroller.Viewport.Width + 0.5)
                found.Add($"{Describe(holder)} around the box scrolls sideways: {scroller.Extent.Width:0.#} in {scroller.Viewport.Width:0.#}");
            else if (holder.ClipToBounds && box.TranslatePoint(new Point(box.Bounds.Width, 0), holder)?.X > holder.Bounds.Width + 0.5)
                found.Add($"{Describe(holder)} around the box cuts it at {holder.Bounds.Width:0.#}");
        }

        foreach (var control in box.GetVisualDescendants().OfType<Control>())
        {
            if (!control.IsEffectivelyVisible || control.Bounds.Width <= 0 || Scrolled(control, box)) continue;

            var right = control.TranslatePoint(new Point(control.Bounds.Width, 0), box)?.X ?? 0;
            if (right > box.Bounds.Width + 0.5) found.Add($"{Describe(control)} ends at {right:0.#}, past the box's {box.Bounds.Width:0.#}");

            if (control is TextBlock { TextWrapping: TextWrapping.NoWrap, TextTrimming: var trimming } text
                && trimming == TextTrimming.None
                && text.DesiredSize.Width - text.Margin.Left - text.Margin.Right > text.Bounds.Width + 0.5)
                found.Add($"{Describe(control)} needs {text.DesiredSize.Width:0.#} and has {text.Bounds.Width:0.#}");
        }
        return found;
    }

    private static bool Scrolled(Visual control, Visual box) =>
        control.GetVisualAncestors().TakeWhile(v => v != box).Any(v => v is ScrollContentPresenter);

    private static string Describe(Control control) => control switch
    {
        TextBlock { Text: { } text } => $"Text \"{text}\"",
        ContentControl { Content: string content } => $"{control.GetType().Name} \"{content}\"",
        _ when control.Name is { } name => $"{control.GetType().Name} {name}",
        _ => control.GetType().Name,
    };
}
