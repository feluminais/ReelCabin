using Avalonia;
using Avalonia.Controls;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// Pages a row of cards sideways with a Previous and a Next button. A page ends after the last card that shows whole, so
/// a card cut off at the edge is the first one of the next page. The buttons show only while the row is wider than its
/// room, and each one is off at its end of the row. A second pair floats over the row's ends and fades in while the
/// pointer is near that end; an edge arrow that reaches its end stays shown (muted) until the pointer leaves it, so fast
/// repeated clicks never fall through onto the poster underneath.
/// </summary>
public sealed class RowPager
{
    private const double Edge = 1;
    // How far from a row's end the pointer brings up the arrow on that end.
    private const double EdgeZone = 96;
    private static readonly TimeSpan Slide = TimeSpan.FromMilliseconds(220);

    private readonly ScrollViewer _row;
    private readonly ItemsControl _items;
    private readonly Button _previous;
    private readonly Button _next;
    private readonly Control _edges;
    private readonly Button _edgePrevious;
    private readonly Button _edgeNext;
    private Point? _pointer;
    private bool _holdPrevious;
    private bool _holdNext;

    public RowPager(ScrollViewer row, ItemsControl items, Button previous, Button next,
        Control edges, Button edgePrevious, Button edgeNext)
    {
        _row = row;
        _items = items;
        _previous = previous;
        _next = next;
        _edges = edges;
        _edgePrevious = edgePrevious;
        _edgeNext = edgeNext;
        previous.Click += (_, _) => Page(back: true);
        next.Click += (_, _) => Page(back: false);
        edgePrevious.Click += (_, _) => Page(back: true);
        edgeNext.Click += (_, _) => Page(back: false);
        edges.PointerMoved += (_, e) =>
        {
            _pointer = e.GetPosition(edges);
            Update();
        };
        edges.PointerExited += (_, _) =>
        {
            _pointer = null;
            _holdPrevious = _holdNext = false;
            Update();
        };
        edgePrevious.PointerExited += (_, _) => ReleaseHold(ref _holdPrevious);
        edgeNext.PointerExited += (_, _) => ReleaseHold(ref _holdNext);
        row.ScrollChanged += (_, _) => Update();
        Update();
    }

    private double Max => Math.Max(0, _row.Extent.Width - _row.Viewport.Width);

    private Vector TargetOffset => (_row.Presenter as SmoothScrollPresenter)?.TargetOffset ?? _row.Offset;

    /// <summary>Moves the row by a page. At its end it stays.</summary>
    public void Page(bool back)
    {
        var offset = TargetOffset;
        var at = offset.X;
        var cards = Cards();
        var target = back
            ? PreviousPage(cards, at, _row.Viewport.Width, Max)
            : NextPage(cards, at, _row.Viewport.Width, Max);
        if (Math.Abs(target - at) <= Edge) return;

        if (_row.Presenter is SmoothScrollPresenter presenter)
            presenter.ScrollTo(offset.WithX(target), Slide);
        else
            _row.SetCurrentValue(ScrollViewer.OffsetProperty, offset.WithX(target));
        Update();
    }

    private void Update()
    {
        var max = Max;
        var at = TargetOffset.X;
        var overflows = max > Edge;
        _previous.IsVisible = _next.IsVisible = overflows;
        var canBack = overflows && at > Edge;
        var canNext = overflows && at < max - Edge;

        // A button that turns off under the keyboard hands the focus to the other one.
        if (!canNext && _next.IsFocused && canBack) _previous.Focus();
        if (!canBack && _previous.IsFocused && canNext) _next.Focus();
        _previous.IsEnabled = canBack;
        _next.IsEnabled = canNext;

        var zone = Math.Min(EdgeZone, _edges.Bounds.Width / 4);
        UpdateEdge(_edgePrevious, canBack, overflows, _pointer is { } p && p.X < zone, ref _holdPrevious);
        UpdateEdge(_edgeNext, canNext, overflows, _pointer is { } q && q.X > _edges.Bounds.Width - zone, ref _holdNext);
    }

    private void ReleaseHold(ref bool held)
    {
        if (!held) return;
        held = false;
        Update();
    }

    private void UpdateEdge(Button button, bool canMove, bool overflows, bool inZone, ref bool held)
    {
        var wasActive = button.Classes.Contains("shown") && !button.Classes.Contains("atEnd");
        var overButton = IsOver(button);
        if (!overflows || !overButton || canMove)
            held = false;
        else if (wasActive)
            held = true;

        button.Classes.Set("shown", (canMove && inZone) || (overflows && held));
        button.Classes.Set("atEnd", !canMove);
    }

    private bool IsOver(Button button) =>
        _pointer is { } point
        && button.TranslatePoint(default, _edges) is { } origin
        && point.X >= origin.X && point.X <= origin.X + button.Bounds.Width
        && point.Y >= origin.Y && point.Y <= origin.Y + button.Bounds.Height;

    // Where each card starts and ends along the row.
    private List<(double Left, double Right)> Cards()
    {
        var cards = new List<(double, double)>();
        for (var i = 0; i < _items.ItemCount; i++)
            if (_items.ContainerFromIndex(i) is { IsVisible: true } card)
                cards.Add((card.Bounds.Left, card.Bounds.Right));
        return cards;
    }

    /// <summary>The offset that starts the row at the first card not shown whole.</summary>
    public static double NextPage(IReadOnlyList<(double Left, double Right)> cards, double offset, double viewport, double max)
    {
        var end = offset + viewport;
        var target = cards.Where(c => c.Right > end + Edge).Select(c => c.Left).DefaultIfEmpty(max).First();
        // A card wider than the room is already at the start: move on by the room instead.
        if (target <= offset + Edge) target = offset + viewport;
        return Math.Clamp(target, 0, max);
    }

    /// <summary>The offset that ends the row at the last card left of the room that is not shown whole.</summary>
    public static double PreviousPage(IReadOnlyList<(double Left, double Right)> cards, double offset, double viewport, double max)
    {
        var target = cards.Where(c => c.Left < offset - Edge).Select(c => c.Right - viewport).DefaultIfEmpty(0).Last();
        if (target >= offset - Edge) target = offset - viewport;
        return Math.Clamp(target, 0, max);
    }
}
