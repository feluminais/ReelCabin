using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Controls;

/// <summary>Where a drag would land.</summary>
public abstract record DropPlace;

/// <summary>On a target, such as a collection's name: <paramref name="Outline"/> is drawn around it, in the view's coordinates.</summary>
public sealed record DropOnto(Rect Outline, Action Drop) : DropPlace;

/// <summary>
/// Among the cards of <paramref name="Items"/>, before the one at <paramref name="Index"/> of the list as it is shown.
/// <paramref name="Move"/> takes the index in the list as it was before the drag.
/// </summary>
public sealed record DropAmong(IMovableList Items, int Index, Action<int> Move) : DropPlace;

/// <summary>
/// Dragging poster cards and collection tiles with the mouse or a pen: a press on one, then a move, carries it. A copy of
/// the card, raised on a panel, follows the pointer, and its place in the grid stays empty; with several, a badge counts
/// them. Among the cards the empty place moves to where they would land, the other cards making room, and letting go
/// leaves them there. On a target, such as a collection, an outline marks it. Escape, letting go where there is no
/// place, the window losing the focus and the page closing put everything back. The wheel scrolls the page. Nearing the
/// drop targets, the copy fades, so the target under it stays readable.
/// <para>The view says what a press carries and where a point lands; this class owns the gesture and what is drawn.</para>
/// </summary>
public sealed class CardDrag
{
    // How far the pointer moves before a press becomes a drag. A click-and-hold selects only while it stays inside 4.
    private const double StartSlop = 6;
    // A wheel notch: what the scroller itself moves.
    private const double WheelStep = 50;
    // The panel the copy is raised on: its edge around the card.
    private const double PictureEdge = 8;
    // The copy fades over this distance from the drop targets, down to FadedOpacity on them.
    private const double FadeDistance = 160;
    private const double FadedOpacity = 0.2;

    private readonly Control _view;
    private readonly Func<PosterItemViewModel, IReadOnlyList<PosterItemViewModel>> _carried;
    private readonly Func<Point, IReadOnlyList<PosterItemViewModel>, DropPlace?> _placeAt;
    private readonly ScrollViewer? _scroller;
    private PosterItemViewModel? _pressed;
    private PosterHost? _pressedHost;
    private Point _pressedAt;
    // Where on the card the press was: the copy keeps that point under the pointer.
    private Point _grab;
    private Point _at;
    private IPointer? _pointer;
    private IReadOnlyList<PosterItemViewModel>? _carrying;
    private DropPlace? _place;
    // Kept, because a page that closed mid-drag can no longer find its layer.
    private OverlayLayer? _layer;
    private WindowBase? _window;
    private Border? _mark;
    private Border? _picture;
    // The list that shows where the cards would land, its order before the drag, and the index in it to move them to.
    private IMovableList? _shown;
    private object[] _before = [];
    private int _moveTo;
    private bool _viewFocusable;

    /// <param name="view">The page's view.</param>
    /// <param name="carried">What a drag that starts on this item carries; nothing when it can't be dragged now.</param>
    /// <param name="placeAt">Where the carried items would land at this point of the view; null where there is no place.</param>
    /// <param name="scroller">The scroller the wheel moves during a drag.</param>
    public CardDrag(
        Control view, Func<PosterItemViewModel, IReadOnlyList<PosterItemViewModel>> carried,
        Func<Point, IReadOnlyList<PosterItemViewModel>, DropPlace?> placeAt, ScrollViewer? scroller = null)
    {
        _view = view;
        _carried = carried;
        _placeAt = placeAt;
        _scroller = scroller;

        // Tunnel: a card is a button, which handles the press and the release itself.
        view.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        view.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        view.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        view.AddHandler(InputElement.PointerCaptureLostEvent, OnCaptureLost, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        view.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        // The view holds the pointer during a drag, so the wheel comes here and never reaches the scroller inside it.
        view.AddHandler(InputElement.PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        view.DetachedFromVisualTree += (_, _) => End();
    }

    public bool IsDragging => _carrying is not null;

    /// <summary>
    /// How far a point of the view is from the drop targets shown during a drag, such as the strip of collections; 0 on
    /// them, and null when there are none.
    /// </summary>
    public Func<Point, double?>? DistanceToTargets { get; set; }

    /// <summary>Raised when a drag starts, with what it carries: the view shows its drop targets.</summary>
    public event Action<IReadOnlyList<PosterItemViewModel>>? Started;

    /// <summary>Raised when the drag is over, dropped or not.</summary>
    public event Action? Ended;

    /// <summary>
    /// Where a point lands among the cards of <paramref name="items"/>, shown by a repeater: the index to insert at. The
    /// nearest card decides, and the half of it the point is in says before or after.
    /// </summary>
    public static int? InsertionAt(ItemsRepeater repeater, IMovableList items, Control view, Point at)
    {
        (int Index, Rect Bounds)? best = null;
        var bestDistance = double.MaxValue;
        foreach (var child in repeater.Children)
        {
            // By its item: right after a move the repeater can still give a moved card's element its old index.
            var index = child.DataContext is { } item ? items.IndexOf(item) : -1;
            if (index < 0 || !child.IsVisible || child.TranslatePoint(default, view) is not { } origin) continue;

            // The card without the space kept around it.
            var bounds = new Rect(origin, child.Bounds.Size).Deflate(child.Margin);
            // The row first: a card in another row is never nearer than one in the pointer's row.
            var dx = Math.Max(0, Math.Max(bounds.Left - at.X, at.X - bounds.Right));
            var dy = Math.Max(0, Math.Max(bounds.Top - at.Y, at.Y - bounds.Bottom));
            var distance = (dy * 10_000) + dx;
            if (distance < bestDistance) (best, bestDistance) = ((index, bounds), distance);
        }

        if (best is not var (found, rect)) return null;

        return at.X < rect.Center.X ? found : found + 1;
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        End();
        if (e.Pointer.Type == PointerType.Touch || e.KeyModifiers != KeyModifiers.None) return; // a finger scrolls the page
        if (!e.GetCurrentPoint(_view).Properties.IsLeftButtonPressed) return;
        if ((e.Source as Visual)?.FindAncestorOfType<PosterHost>(includeSelf: true) is not { DataContext: PosterItemViewModel item } host) return;

        _pressed = item;
        _pressedHost = host;
        _pressedAt = e.GetPosition(_view);
        _grab = e.GetPosition(host);
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        _at = e.GetPosition(_view);
        if (_carrying is null)
        {
            if (_pressed is not { } pressed) return;

            var moved = _at - _pressedAt;
            if (Math.Abs(moved.X) <= StartSlop && Math.Abs(moved.Y) <= StartSlop) return;

            _pressed = null;
            if (!e.GetCurrentPoint(_view).Properties.IsLeftButtonPressed) return;

            var carried = _carried(pressed);
            if (carried.Count == 0) return;

            Start(carried, e.Pointer);
        }

        Follow();
        e.Handled = true;
    }

    private void Start(IReadOnlyList<PosterItemViewModel> carried, IPointer pointer)
    {
        _carrying = carried;
        _pointer = pointer;
        // The card's button loses the pointer, so the release is no click.
        pointer.Capture(_view);
        // A list control keeps the element that has the focus where it was when its item moves, so the page holds the
        // focus while the cards move; the card gets it back when the drag ends.
        _viewFocusable = _view.Focusable;
        _view.Focusable = true;
        _view.Focus();
        _view.Cursor = new Cursor(StandardCursorType.DragMove);
        _window = TopLevel.GetTopLevel(_view) as WindowBase;
        if (_window is not null) _window.Deactivated += OnDeactivated;
        _layer = OverlayLayer.GetOverlayLayer(_view);
        if (_layer is not null)
        {
            _mark = new Border { IsHitTestVisible = false, IsVisible = false, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(2) };
            _mark[!Border.BorderBrushProperty] = _view.GetResourceObservable("AccentBrush").ToBinding();
            _picture = Picture(carried.Count);
            // The outline over the copy, which fades over the targets.
            if (_picture is not null) _layer.Children.Add(_picture);
            _layer.Children.Add(_mark);
        }

        foreach (var item in carried) item.IsCarried = true;
        Started?.Invoke(carried);
    }

    // A copy of the pressed card on a raised panel, with a badge that counts the cards when there are several. A live
    // copy, so it is drawn at the display's scale like the card itself.
    private Border? Picture(int count)
    {
        if (_pressedHost is not { } host || Activator.CreateInstance(host.GetType()) is not PosterHost copy) return null;

        copy.IsCopy = true;
        copy.DataContext = host.DataContext;
        copy.Width = host.Bounds.Width;
        var content = new Panel();
        content.Children.Add(copy);
        if (count > 1)
        {
            var badge = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -PictureEdge - 8, -PictureEdge - 8, 0),
                Padding = new Thickness(8, 3),
                CornerRadius = new CornerRadius(10),
                Child = new TextBlock { Text = Plural.Of(count, "title"), FontWeight = FontWeight.SemiBold },
            };
            badge[!Border.BackgroundProperty] = _view.GetResourceObservable("AccentBrush").ToBinding();
            badge.Child[!TextBlock.ForegroundProperty] = _view.GetResourceObservable("OnAccentBrush").ToBinding();
            content.Children.Add(badge);
        }

        var picture = new Border
        {
            IsHitTestVisible = false,
            Padding = new Thickness(PictureEdge),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 12 32 0 #80000000"),
            Child = content,
        };
        picture[!Border.BackgroundProperty] = _view.GetResourceObservable("PanelBrush").ToBinding();
        picture[!Border.BorderBrushProperty] = _view.GetResourceObservable("AccentBrush").ToBinding();
        return picture;
    }

    // The copy under the pointer, and the place where the items would land shown.
    private void Follow()
    {
        if (_carrying is not { } carrying) return;

        _place = _placeAt(_at, carrying);
        if (_place is DropAmong among) ShowAmong(among, carrying);
        else PutBack();

        if (_layer is null) return;

        if (_picture is not null && _view.TranslatePoint(_at, _layer) is { } at)
        {
            Canvas.SetLeft(_picture, at.X - _grab.X - PictureEdge - 1);
            Canvas.SetTop(_picture, at.Y - _grab.Y - PictureEdge - 1);
            _picture.Opacity = DistanceToTargets?.Invoke(_at) is { } distance
                ? FadedOpacity + ((1 - FadedOpacity) * Math.Clamp(distance / FadeDistance, 0, 1))
                : 1;
        }

        if (_mark is null) return;

        _mark.IsVisible = _place is DropOnto;
        if (_place is not DropOnto onto || _view.TranslatePoint(onto.Outline.TopLeft, _layer) is not { } origin) return;

        Canvas.SetLeft(_mark, origin.X);
        Canvas.SetTop(_mark, origin.Y);
        _mark.Width = onto.Outline.Width;
        _mark.Height = onto.Outline.Height;
    }

    // Moves the carried items to where they would land, so their empty places stand there.
    private void ShowAmong(DropAmong place, IReadOnlyList<PosterItemViewModel> carried)
    {
        if (!ReferenceEquals(_shown, place.Items))
        {
            PutBack();
            _shown = place.Items;
            _before = Enumerable.Range(0, place.Items.Count).Select(i => place.Items.ItemAt(i)!).ToArray();
        }

        var moving = carried.ToHashSet<object>(ReferenceEqualityComparer.Instance);
        // The first item that stays, at or after the place: the carried ones go before it, or last when there is none.
        object? next = null;
        for (var i = Math.Max(0, place.Index); i < place.Items.Count && next is null; i++)
        {
            if (place.Items.ItemAt(i) is { } item && !moving.Contains(item)) next = item;
        }

        var order = _before.Where(i => !moving.Contains(i)).ToList();
        order.InsertRange(next is null ? order.Count : order.IndexOf(next), _before.Where(moving.Contains));
        _moveTo = next is null ? _before.Length : Array.IndexOf(_before, next);
        if (Arrange(place.Items, order)) _view.UpdateLayout();
    }

    // The list back in the order it had before the drag.
    private void PutBack()
    {
        if (_shown is not { } shown) return;

        _shown = null;
        if (Arrange(shown, _before)) _view.UpdateLayout();
    }

    // Moves the items of the list into this order; false when there was nothing to move. A list that changed under the
    // drag (a scan added a title) is left as it is.
    private static bool Arrange(IMovableList list, IReadOnlyList<object> order)
    {
        if (list.Count != order.Count) return false;

        var moved = false;
        for (var i = 0; i < order.Count; i++)
        {
            if (ReferenceEquals(list.ItemAt(i), order[i])) continue;

            var from = list.IndexOf(order[i]);
            if (from < i) return moved;

            // Avoid inserting at index 0: ItemsRepeater's UniformGridLayout shifts its first realized index to 1 and
            // leaves slot 0 empty on the top row. Moving into 1 and swapping 0 -> 1 produces the same order.
            if (i == 0)
            {
                if (from > 1) list.Move(from, 1);
                list.Move(0, 1);
            }
            else
            {
                list.Move(from, i);
            }
            moved = true;
        }

        return moved;
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_carrying is null || _scroller is null) return;

        ScrollBy(-e.Delta.Y * WheelStep);
        e.Handled = true;
    }

    // Scrolls, then shows where the cards now under the pointer would put the carried ones.
    private void ScrollBy(double distance)
    {
        if (_scroller is not { } scroller) return;

        var offset = Math.Clamp(scroller.Offset.Y + distance, 0, Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height));
        if (offset == scroller.Offset.Y) return;

        scroller.Offset = new Vector(scroller.Offset.X, offset);
        _view.UpdateLayout();
        Follow();
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        _pressed = null;
        if (_carrying is null) return;

        _at = e.GetPosition(_view);
        Follow();
        var moveTo = _moveTo;
        var drop = _place switch
        {
            DropOnto onto => onto.Drop,
            DropAmong among => () => among.Move(moveTo),
            _ => null,
        };
        End();
        e.Handled = true;
        drop?.Invoke();
    }

    private void OnCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        // The card's button losing the pointer to this view is the start of the drag, not its end.
        if (ReferenceEquals(e.Source, _view)) End();
    }

    // Another window took the focus, such as with Alt+Tab: the release will not come here.
    private void OnDeactivated(object? sender, EventArgs e) => End();

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_carrying is null || e.Key != Key.Escape) return;

        End();
        e.Handled = true;
    }

    private void End()
    {
        _pressed = null;
        _pressedHost = null;
        if (_carrying is not { } carried) return;

        PutBack();
        foreach (var item in carried) item.IsCarried = false;
        _carrying = null;
        _place = null;
        _view.Cursor = null;
        if (_window is not null) _window.Deactivated -= OnDeactivated;
        _window = null;
        if (_layer is not null)
        {
            if (_mark is not null) _layer.Children.Remove(_mark);
            if (_picture is not null) _layer.Children.Remove(_picture);
        }

        _layer = null;
        _mark = null;
        _picture = null;
        var pointer = _pointer;
        _pointer = null;
        if (ReferenceEquals(pointer?.Captured, _view)) pointer!.Capture(null);
        _view.Focusable = _viewFocusable;
        // After the drop has moved the cards and they are laid out.
        Dispatcher.UIThread.Post(() => FocusCard(carried[0]), DispatcherPriority.Loaded);
        Ended?.Invoke();
    }

    private void FocusCard(PosterItemViewModel item)
    {
        // Unless the focus went elsewhere meanwhile.
        var focused = TopLevel.GetTopLevel(_view)?.FocusManager?.GetFocusedElement();
        if (!_view.IsAttachedToVisualTree() || (focused is not null && !ReferenceEquals(focused, _view))) return;

        _view.GetVisualDescendants()
            .OfType<PosterHost>()
            .FirstOrDefault(h => ReferenceEquals(h.DataContext, item) && h.IsEffectivelyVisible)?
            .GetVisualDescendants()
            .OfType<Button>()
            .FirstOrDefault(b => b.Focusable)?
            .Focus();
    }
}
