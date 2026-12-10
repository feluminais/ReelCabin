using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// What the pointer and keys do on a page of poster cards, for any view that shows them. On a page that allows a
/// selection: Ctrl+click, Shift+click and click-and-hold (half a second without moving) select, a click toggles while
/// selecting, Ctrl+A selects all and Escape ends it. On any page of cards: the focus an edit lost goes back near the card.
/// </summary>
public sealed class CardGestures
{
    public static readonly TimeSpan HoldTime = TimeSpan.FromMilliseconds(500);

    // How far the pointer may drift and still count as not moving.
    private const double HoldSlop = 4;

    private readonly Control _view;
    private readonly Func<string?, int, Control?> _locate;
    private readonly DispatcherTimer _hold;
    private ICardPage? _page;
    private CardSelection? _selection;
    private (Button Button, PosterCardViewModel Card)? _pressed;
    private Point _pressedAt;
    private KeyModifiers _modifiers;
    private bool _held; // the press became a selection, so the click that ends it opens nothing

    /// <param name="view">The page's view. Its data context is the page.</param>
    /// <param name="locate">
    /// The view of the card with this key, else of the card at this place, else whatever can take the focus. A
    /// virtualizing list builds it.
    /// </param>
    public CardGestures(Control view, Func<string?, int, Control?> locate)
    {
        _view = view;
        _locate = locate;
        _hold = new DispatcherTimer { Interval = HoldTime };
        _hold.Tick += (_, _) => Held();

        // Tunnel: a button handles the press and the release itself.
        view.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        view.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        view.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        view.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => StopHold(), RoutingStrategies.Tunnel);
        view.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            _modifiers = e.KeyModifiers;
            _held = false; // a key press is its own act, whatever a held pointer left behind
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        // A touch held down asks for the menu too. Here it selects.
        view.AddHandler(Control.ContextRequestedEvent, (_, e) => e.Handled |= _held || _hold.IsEnabled, RoutingStrategies.Tunnel);
        // A button raises Click before it runs its command, and a handled click runs none.
        view.AddHandler(Button.ClickEvent, OnClick);
        view.AddHandler(InputElement.KeyDownEvent, OnKeyDown);

        // The page outlives its views, so only a view on screen listens to it.
        view.DataContextChanged += (_, _) => Follow(view.IsAttachedToVisualTree() ? view.DataContext : null);
        view.AttachedToVisualTree += (_, _) => Follow(view.DataContext);
        view.DetachedFromVisualTree += (_, _) =>
        {
            StopHold();
            Follow(null);
        };
    }

    private void Follow(object? context)
    {
        if (ReferenceEquals(_page, context) && ReferenceEquals(_selection, (context as ISelectionPage)?.Selection)) return;

        if (_page is not null) _page.FocusRequested -= RestoreFocus;
        if (_selection is not null) _selection.Ended -= OnSelectionEnded;
        _page = context as ICardPage;
        _selection = (context as ISelectionPage)?.Selection;
        if (_page is not null) _page.FocusRequested += RestoreFocus;
        if (_selection is not null) _selection.Ended += OnSelectionEnded;
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        _modifiers = e.KeyModifiers;
        _held = false;
        StopHold();
        if (_selection is not { IsEnabled: true, IsActive: false } || e.KeyModifiers != KeyModifiers.None) return;
        if (!e.GetCurrentPoint(_view).Properties.IsLeftButtonPressed || CardOf(e.Source) is not { } card) return;

        _pressed = (card.Button, card.Card);
        _pressedAt = e.GetPosition(_view);
        _hold.Start();
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (!_hold.IsEnabled) return;

        var moved = e.GetPosition(_view) - _pressedAt;
        if (Math.Abs(moved.X) > HoldSlop || Math.Abs(moved.Y) > HoldSlop) StopHold();
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        _modifiers = e.KeyModifiers;
        StopHold();
    }

    private void Held()
    {
        var pressed = _pressed;
        StopHold();
        // A button no longer pressed lost the pointer meanwhile: to a scroll, or to another window.
        if (pressed is not { Button.IsPressed: true, Card: var card } || _selection is not { IsActive: false } selection) return;

        _held = true;
        selection.Toggle(card);
    }

    private void StopHold()
    {
        _hold.Stop();
        _pressed = null;
    }

    private void OnClick(object? sender, RoutedEventArgs e)
    {
        var held = _held;
        _held = false;
        if (_selection is not { } selection || CardOf(e.Source) is not { } card) return;

        if (held || selection.Click(card.Card, _modifiers)) e.Handled = true;
    }

    // The button of a title card under a press or a click, and the card it stands for.
    private static (Button Button, PosterCardViewModel Card)? CardOf(object? source) =>
        (source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is { } button && button.Classes.Contains("card")
        && button.FindAncestorOfType<PosterHost>()?.DataContext is PosterCardViewModel card
            ? (button, card)
            : null;

    // After the focused control had its turn: Escape in the filter box clears the text first.
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!e.Handled && _selection?.HandleKey(e.Key, e.KeyModifiers) == true) e.Handled = true;
    }

    // The selection bar hides with the focus on one of its buttons.
    private void OnSelectionEnded(string? key) => RestoreFocus(key, 0);

    // The card that had the focus may be rebuilt, gone or out of the list. Wait for the layout that follows.
    private void RestoreFocus(string? key, int place) => Dispatcher.UIThread.Post(() =>
    {
        if (TopLevel.GetTopLevel(_view)?.FocusManager is not { } focus) return;
        if (focus.GetFocusedElement() is Control { IsEffectivelyVisible: true } held && held.IsAttachedToVisualTree()) return;

        _view.UpdateLayout();
        var found = _locate(key, place);
        (found is { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true } ? found : FocusTargets.First(found))?.Focus();
    }, DispatcherPriority.Loaded);
}
