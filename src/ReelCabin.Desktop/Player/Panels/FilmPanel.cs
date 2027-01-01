using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace ReelCabin.Desktop.Player.Panels;

/// <summary>What opens above a button of the player: rows, one under the other.</summary>
internal abstract class FilmPanel : StackPanel
{
    /// <summary>Its name for a screen reader.</summary>
    public abstract string Title { get; }

    /// <summary>How wide it is, given the width of the picture's area.</summary>
    public abstract double WidthIn(double area);

    /// <summary>It is one of the lists inside this one. Escape and its header go back there.</summary>
    public Action? GoBack { get; init; }

    /// <summary>Asks to be closed, once a choice is made.</summary>
    public Action Close { get; init; } = () => { };

    /// <summary>Something about the film changed.</summary>
    public virtual void Refresh() => RefreshIn(this);

    /// <summary>How far down the list starts, for one that opens at what plays now.</summary>
    /// <param name="height">The height that shows.</param>
    public virtual double StartAt(double height) => 0;

    /// <summary>It is gone from the screen.</summary>
    public virtual void OnClosed()
    {
    }

    /// <summary>Everything in it that takes the focus, from top to bottom.</summary>
    public virtual IReadOnlyList<Control> Stops => this.GetVisualDescendants().OfType<Control>()
        .Where(c => c is Button or TextBox && c is { Focusable: true, IsEffectivelyEnabled: true, IsEffectivelyVisible: true }).ToList();

    /// <summary>Where the keyboard starts: the choice that is made, or the first row.</summary>
    public virtual Control? FirstStop => Stops.OfType<PanelRow>().FirstOrDefault(row => row.IsOnNow && row.Classes.Contains("choice")) ?? Stops.FirstOrDefault();

    /// <summary>Moves the focus by a row. A list that makes its rows as they come into view moves by itself.</summary>
    public virtual void MoveFocus(Control? from, FocusMove move, bool wraps)
    {
        var stops = Stops;
        if (stops.Count == 0) return;
        var at = from is null ? -1 : stops.ToList().IndexOf(from);
        var next = move switch
        {
            FocusMove.First => 0,
            FocusMove.Last => stops.Count - 1,
            _ when at < 0 => 0,
            FocusMove.Next => at + 1,
            _ => at - 1,
        };
        next = wraps ? (next + stops.Count) % stops.Count : Math.Clamp(next, 0, stops.Count - 1);
        stops[next].Focus(NavigationMethod.Directional);
        stops[next].BringIntoView();
    }

    protected void AddHeader(string text)
    {
        if (GoBack is not { } back)
        {
            Children.Add(new TextBlock { Text = text, Classes = { "filmHeader" } });
            return;
        }

        var button = new Button
        {
            Classes = { "filmRow", "filmBack" },
            Content = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 4,
                Children = { new Glyph { Icon = FilmIcon.Back }, new TextBlock { Text = text, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center } },
            },
        };
        Avalonia.Automation.AutomationProperties.SetName(button, $"Back from {text}");
        button.Click += (_, _) => back();
        Children.Add(button);
    }

    /// <summary>One of several. A press closes the panel unless <paramref name="stays"/>.</summary>
    protected PanelRow Choice(Func<RowLook> look, Action pick, bool stays = false, string? number = null, bool keepsText = false)
    {
        var row = new PanelRow(RowKind.Choice, look, () =>
        {
            pick();
            if (!stays) Close();
        }, number, keepsText: keepsText);
        row.Classes.Add("choice");
        return row;
    }

    protected static Control Rule() => new Border { Classes = { "filmRule" } };

    protected static void RefreshIn(Visual parent)
    {
        foreach (var visual in parent.GetVisualChildren())
        {
            switch (visual)
            {
                case PanelRow row:
                    row.Refresh();
                    break;
                case PanelStepper stepper:
                    stepper.Refresh();
                    break;
                default:
                    RefreshIn(visual);
                    break;
            }
        }
    }
}

internal enum FocusMove { Next, Previous, First, Last }

/// <summary>Holds the one open panel and puts it above its button, inside the picture's area.</summary>
internal sealed class PanelHost : Panel
{
    private const double Edge = 8;

    // From the bottom of the area: the seek bar's top, and a little air.
    private const double AboveSeek = 78;
    private const double BelowAnchor = 6;

    private double _width;

    /// <summary>The button it belongs to. Null for a panel at the pointer.</summary>
    public Control? Anchor { get; set; }

    public Point At { get; set; }

    /// <summary>What the title strip takes at the top.</summary>
    public double TopEdge { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children)
        {
            var width = child is Border { Child: ScrollViewer { Content: FilmPanel panel } } ? panel.WidthIn(availableSize.Width) : availableSize.Width;
            _width = Math.Max(0, Math.Min(width, availableSize.Width - 2 * Edge));
            child.Measure(new Size(_width, Room(availableSize).Height));
        }

        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var room = Room(finalSize);
        foreach (var child in Children)
        {
            var size = child.DesiredSize.WithWidth(_width);
            var (x, y) = Anchor is null ? (At.X, At.Y)
                : (Place(finalSize).Center.X - size.Width / 2, IsHigh(finalSize) ? room.Top : room.Bottom - size.Height);
            child.Arrange(new Rect(
                Math.Clamp(x, Edge, Math.Max(Edge, finalSize.Width - size.Width - Edge)),
                Math.Clamp(y, room.Top, Math.Max(room.Top, finalSize.Height - size.Height - Edge)),
                size.Width, size.Height));
        }

        return finalSize;
    }

    private Rect Room(Size area)
    {
        if (Anchor is null) return new Rect(0, TopEdge, area.Width, Math.Max(0, area.Height - TopEdge - Edge));
        var top = IsHigh(area) ? Place(area).Bottom + BelowAnchor : TopEdge;
        var bottom = area.Height - (IsHigh(area) ? Edge : AboveSeek);
        return new Rect(0, top, area.Width, Math.Max(0, bottom - top));
    }

    // A button in the middle of the picture, as on the page of a film that can't play, has its panel below it.
    private bool IsHigh(Size area) => Place(area).Top < area.Height * 0.62;

    private Rect Place(Size area) =>
        Anchor is { } anchor && anchor.TranslatePoint(default, this) is { } at ? new Rect(at, anchor.Bounds.Size)
            : new Rect(area.Width / 2, area.Height, 0, 0);
}
