using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>
/// What a page of cards shows over them while one is dragged: a note at the top when the sort can't be rearranged,
/// and a strip at the bottom with the places to drop on, such as the collections.
/// </summary>
public partial class DragOverlay : UserControl
{
    public DragOverlay()
    {
        InitializeComponent();
    }

    /// <param name="targets">The places in the strip. None shows no strip.</param>
    /// <param name="sortHint">The note at the top. Null shows none.</param>
    public void Show(IReadOnlyList<DropTarget> targets, string? sortHint)
    {
        DropTargets.ItemsSource = targets;
        DropStrip.IsVisible = targets.Count > 0;
        StripHeading.Text = targets.Any(t => t.Holds) ? "Drop to add, or on a ticked collection to remove" : "Drop on a collection to add";
        SortHintText.Text = sortHint;
        SortHint.IsVisible = sortHint is not null;
    }

    public void Hide() => DropStrip.IsVisible = SortHint.IsVisible = false;

    /// <summary>The place in the strip under a point of <paramref name="view"/>, and its bounds there.</summary>
    public (DropTarget Target, Rect Bounds)? TargetAt(Visual view, Point at)
    {
        foreach (var container in DropTargets.GetRealizedContainers())
        {
            if (container.DataContext is not DropTarget target || container.GetVisualChildren().FirstOrDefault() is not Control name) continue;
            if (name.TranslatePoint(default, view) is not { } origin) continue;

            var bounds = new Rect(origin, name.Bounds.Size);
            if (bounds.Contains(at)) return (target, bounds);
        }

        return null;
    }

    /// <summary>Whether the point of <paramref name="view"/> is on the strip, where a drop lands among no cards.</summary>
    public bool StripHas(Visual view, Point at) =>
        DropStrip.IsVisible && DropStrip.TranslatePoint(default, view) is { } origin && new Rect(origin, DropStrip.Bounds.Size).Contains(at);

    /// <summary>How far a point of <paramref name="view"/> is from the strip: 0 on it, null with no strip.</summary>
    public double? DistanceToStrip(Visual view, Point at)
    {
        if (!DropStrip.IsVisible || DropStrip.TranslatePoint(default, view) is not { } origin) return null;

        var strip = new Rect(origin, DropStrip.Bounds.Size);
        var dx = Math.Max(0, Math.Max(strip.Left - at.X, at.X - strip.Right));
        var dy = Math.Max(0, Math.Max(strip.Top - at.Y, at.Y - strip.Bottom));
        return Math.Sqrt((dx * dx) + (dy * dy));
    }
}
