using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _vm;
    private InputElement? _focusBeforeSearch;
    private InputElement? _focusBeforeFilm;
    private GuideWindow? _guide;
    private bool _guideAsked;
    private InputElement? _guideOpener;

    private const string MaximizeIcon = "M5.5 5.5 H14.5 V14.5 H5.5 Z";
    private const string RestoreIcon = "M7.5 5.5 H14.5 V12.5 M5.5 7.5 H12.5 V14.5 H5.5 Z";

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(PointerPressedEvent, OnHistoryButton, RoutingStrategies.Tunnel);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // Shown for the first time, or back from the tray. A start in the tray has nothing to put a guide over.
        if (change.Property == IsVisibleProperty)
        {
            if (!IsVisible) PutGuideAway();
            Dispatcher.UIThread.Post(SyncGuide, DispatcherPriority.Loaded);
        }

        if (change.Property != WindowStateProperty) return;

        // Minimised, the system hides a pinned guide along with this window, and PutGuideAway the others.
        if (WindowState == WindowState.Minimized) PutGuideAway();
        else Dispatcher.UIThread.Post(SyncGuide, DispatcherPriority.Loaded);

        var maximized = WindowState == WindowState.Maximized;
        MaximizeGlyph.Data = Geometry.Parse(maximized ? RestoreIcon : MaximizeIcon);
        ToolTip.SetTip(MaximizeButton, maximized ? "Restore" : "Maximise");
    }

    /// <summary>The tray button: hide the window and keep the app running behind the tray icon.</summary>
    public event Action? ToTrayRequested;

    private void OnToTray(object? sender, RoutedEventArgs e) => ToTrayRequested?.Invoke();

    private void OnMinimize(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximize(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    // The collection message stays while the pointer is over it, on its way to Undo.
    private void OnNoticeEntered(object? sender, PointerEventArgs e) => (CollectionNotice.DataContext as UndoNoticeViewModel)?.Hold();

    private void OnNoticeExited(object? sender, PointerEventArgs e) => (CollectionNotice.DataContext as UndoNoticeViewModel)?.Release();

    private Flyout? WatchingRoomsFlyout => WatchingRoomsButton.Flyout as Flyout;

    // Click comes before the button runs its Join command, and hiding the flyout now would take the button out of the
    // window first, so its command would never run. The flyout closes once the click is done.
    private void OnWatchingRoomJoined(object? sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() => WatchingRoomsFlyout?.Hide());

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnViewModelChanged;
            if (_vm.Connection is { } left) left.PropertyChanged -= OnConnectionChanged;
            if (_vm.Party is { } oldParty)
            {
                oldParty.PropertyChanged -= OnPartyChanged;
                oldParty.RoomsChanging -= KeepRoomFocus;
            }
            if (_vm.Guide is { } guided)
            {
                guided.PropertyChanged -= OnGuideChanged;
                guided.Asked -= OnGuideAsked;
                guided.Followed -= OnGuideFollowed;
            }
        }

        _vm = DataContext as MainWindowViewModel;
        if (_vm is not null)
        {
            _vm.PropertyChanged += OnViewModelChanged;
            if (_vm.Connection is { } connection) connection.PropertyChanged += OnConnectionChanged;
            if (_vm.Party is { } party)
            {
                party.PropertyChanged += OnPartyChanged;
                party.RoomsChanging += KeepRoomFocus;
            }
            if (_vm.Guide is { } guide)
            {
                guide.PropertyChanged += OnGuideChanged;
                guide.Asked += OnGuideAsked;
                guide.Followed += OnGuideFollowed;
            }
        }

        base.OnDataContextChanged(e);
        if (IsVisible) SyncGuide();
    }

    private void OnPartyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PartyBarViewModel.ShowWatchingTag) && _vm?.Party is { ShowWatchingTag: false })
            WatchingRoomsFlyout?.Hide();
    }

    private void KeepRoomFocus()
    {
        if (WatchingRoomsFlyout is not { IsOpen: true } || _vm?.Party is not { } party) return;
        var top = TopLevel.GetTopLevel(Rooms);
        var focus = top?.FocusManager;
        if (focus?.GetFocusedElement() is not Button button) return;
        var row = button.DataContext as PartyRow;
        if (row is null && button != RetryRooms) return;
        var place = row is null ? 0 : party.Rooms.IndexOf(row);

        Dispatcher.UIThread.Post(() =>
        {
            if (_vm?.Party != party || WatchingRoomsFlyout is not { IsOpen: true }) return;
            var current = focus.GetFocusedElement();
            if (current is not null && current != button) return;
            if (current == button && button.IsEffectivelyVisible && (row is null || button.DataContext == row)) return;
            if (party.HasRooms)
            {
                var index = row is null ? -1 : party.Rooms.IndexOf(row);
                if (index < 0) index = Math.Clamp(place, 0, party.Rooms.Count - 1);
                Rooms.ScrollIntoView(index);
                Rooms.UpdateLayout();
                if (FocusTargets.First(Rooms.ContainerFromIndex(index))?.Focus() == true) return;
            }

            if (WatchingRoomsButton.IsEffectivelyVisible) WatchingRoomsButton.Focus();
            else FocusNewPage();
        }, DispatcherPriority.Loaded);
    }

    // The panel can stay while its button goes: a retry that connected to an empty library.
    private void OnConnectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConnectionPanelViewModel.HasAction)) FocusNewPage();
    }

    // Raised before the guide opens, so a new window knows it was asked for. An open one comes forward now.
    private void OnGuideAsked()
    {
        _guideOpener = FocusedHere() ?? _guideOpener;
        if (_guide is { IsVisible: true } open)
        {
            open.WindowState = WindowState.Normal;
            open.Activate();
            open.TakeFocus();
        }
        else _guideAsked = true;
    }

    // A link in the guide opened a page here: this window comes in front, over the guide unless it is pinned.
    private void OnGuideFollowed()
    {
        if (_guide is { IsVisible: true }) Activate();
    }

    // A guide that isn't pinned would stay on screen without the app. It goes, and SyncGuide brings it back with the app,
    // where it was.
    private void PutGuideAway()
    {
        if (_guide is not { IsVisible: true } open || _vm?.Guide is { IsPinned: true }) return;

        open.Hide();
    }

    private void OnGuideChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GuideViewModel.IsOpen)) SyncGuide();
    }

    // Puts the guide's window on screen while the guide is open and this window is, and closes it with the guide. One
    // that opens by itself takes no focus.
    private void SyncGuide()
    {
        if (_vm?.Guide is not { IsOpen: true } guide)
        {
            if (_guide is not { } leaving) return;

            _guide = null;
            leaving.Close();
            GiveFocusBack(ref _guideOpener);
            return;
        }

        if (!IsVisible || _guide is { IsVisible: true }) return;

        var asked = _guideAsked;
        _guideAsked = false;
        var window = _guide ?? NewGuideWindow(guide);
        window.ShowActivated = asked;
        window.Show(this);
        window.ApplyPin();
        if (asked) Dispatcher.UIThread.Post(window.TakeFocus, DispatcherPriority.Loaded);
    }

    // Back to what opened the guide or a film. A key saved in the guide can take that button away, and the pages hear about
    // the key through posts of their own, so wait behind those.
    private void GiveFocusBack(ref InputElement? opener)
    {
        var back = opener;
        opener = null;
        Dispatcher.UIThread.Post(() =>
        {
            if (FocusedHere() is { IsEffectivelyVisible: true }) return;

            if (back is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true }) back.Focus();
            else FocusNewPage();
        }, DispatcherPriority.Background);
    }

    // The focused element, unless the focus is in another window, the guide's own included.
    private InputElement? FocusedHere() =>
        FocusManager?.GetFocusedElement() is InputElement focused && ReferenceEquals(TopLevel.GetTopLevel(focused), this)
            ? focused
            : null;

    private GuideWindow NewGuideWindow(GuideViewModel guide)
    {
        var window = new GuideWindow { DataContext = guide };
        window.FitInto(this);
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_guide, window)) _guide = null;
        };
        _guide = window;
        return window;
    }

    // Opening the palette remembers what had the focus and puts the caret in its box (the box becomes visible in the
    // same pass, so focus after it). Closing gives the focus back.
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.ShownPage) or nameof(MainWindowViewModel.IsPageCovered))
        {
            if (e.PropertyName == nameof(MainWindowViewModel.ShownPage) && PageHost.IsEffectivelyVisible)
            {
                QuickSwap.Pulse(PageHost, fromOpacity: 0.80, ms: 100);
                _ = PulseWhenArrivedAsync(_vm?.ShownPage);
            }

            FocusNewPage();
            return;
        }

        if (e.PropertyName == nameof(MainWindowViewModel.IsFilmOpen))
        {
            if (_vm is { IsFilmOpen: true }) _focusBeforeFilm = FocusedHere();
            else GiveFocusBack(ref _focusBeforeFilm);
            return;
        }

        if (e.PropertyName != nameof(MainWindowViewModel.IsSearchOpen) || _vm is null) return;

        if (_vm.IsSearchOpen)
        {
            _focusBeforeSearch = FocusManager?.GetFocusedElement() as InputElement;
            Dispatcher.UIThread.Post(() => Palette.FocusInput());
        }
        else
        {
            var back = _focusBeforeSearch;
            _focusBeforeSearch = null;
            Dispatcher.UIThread.Post(() =>
            {
                if (back is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true }) back.Focus();
                else FocusManager?.FindFirstFocusableElement()?.Focus();
            });
        }
    }

    // A page whose load outlasted the wait is on screen without its data. The data settles in the way a page does.
    private async Task PulseWhenArrivedAsync(object? page)
    {
        if (page is not PageViewModel { Arriving: { IsCompleted: false } arriving }) return;

        await Task.WhenAny(arriving); // never throws
        if (ReferenceEquals(_vm?.ShownPage, page) && PageHost.IsEffectivelyVisible) QuickSwap.Pulse(PageHost, fromOpacity: 0.80, ms: 100);
    }

    // The page that was open takes its focused control with it (the card that was pressed, a Back button, a row's
    // button), and the focus would be nowhere. Put it on the new page's first control, silently (no cue, no tooltip),
    // unless it is already somewhere visible: the sidebar button that was pressed keeps it. The new page's rows are
    // built in the layout pass, so wait for it. The connection panel going over a page, or off it, is the same thing: what
    // had the focus is out of sight, and keys must not go on reaching it. A panel with no button leaves the root, which
    // keeps Ctrl+F working.
    private void FocusNewPage()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (FocusManager?.GetFocusedElement() is InputElement { IsEffectivelyVisible: true }) return;

            var shown = _vm is { IsPageCovered: true } ? (Control)ConnectionHost : PageHost;
            shown.UpdateLayout();
            (FocusTargets.First(shown) ?? Root).Focus();
        }, DispatcherPriority.Loaded);
    }

    // Escape peels one layer, after the focused control had its turn (a text box clears its text): the palette when focus
    // is not in it, a page's selection, the page's Back link (a page the sidebar opens has none), then the guide while it
    // is pinned in front of this window. A bubbling handler, not a KeyBinding: a binding would run before every handler
    // below the window. A page with a selection takes Escape and Ctrl+A even with the focus outside it, such as on the
    // sidebar button that opened it.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _vm is null) return;

        // The film covers everything, so every key is the player's, even with the focus somewhere behind it.
        if (_vm.IsFilmOpen)
        {
            Film.TakeKey(e);
            return;
        }

        var escape = e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None };
        if (_vm.IsSearchOpen)
        {
            if (!escape) return;

            _vm.CloseSearchCommand.Execute(null);
            e.Handled = true;
        }
        else if (_vm.IsPageCovered)
        {
            // The connection panel stands in for the page and takes no page keys.
        }
        else if (_vm.CurrentPage is ISelectionPage page && page.Selection.HandleKey(e.Key, e.KeyModifiers))
        {
            e.Handled = true;
        }
        else if (escape)
        {
            e.Handled = _vm.CurrentPage is PageViewModel shown && shown.GoBack() || CloseGuideInFront();
        }
        else if (FocusManager?.GetFocusedElement() is TextBox)
        {
            // A letter or Backspace is typing.
        }
        else if (HistoryStep(e) is { } back)
        {
            // Only a key no control used: a list moving its selection keeps it.
            e.Handled = back ? _vm.StepBack() : _vm.Forward();
        }
        else if (e.KeyModifiers == KeyModifiers.None && _vm.CurrentPage is HomeViewModel)
        {
            // From anywhere in the window, such as the sidebar button that opened Home.
            e.Handled = PageHost.FindDescendantOfType<HomeView>()?.PageRow(e.Key) == true;
        }
    }

    private bool CloseGuideInFront()
    {
        if (_guide is not { IsVisible: true } || _vm?.Guide is not { IsOpen: true, IsPinned: true } guide) return false;

        guide.CloseCommand.Execute(null);
        return true;
    }

    // Backspace goes back and the right arrow forward. Alt with the left or right arrow as in a browser.
    private static bool? HistoryStep(KeyEventArgs e) => (e.Key, e.KeyModifiers) switch
    {
        (Key.Back, KeyModifiers.None) or (Key.Left, KeyModifiers.Alt) or (Key.BrowserBack, _) => true,
        (Key.Right, KeyModifiers.None) or (Key.Right, KeyModifiers.Alt) or (Key.BrowserForward, _) => false,
        _ => null,
    };

    // The mouse's back and forward buttons, wherever the pointer is.
    private void OnHistoryButton(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null || _vm.IsSearchOpen || _vm.IsPageCovered || _vm.IsFilmOpen) return;

        var point = e.GetCurrentPoint(this).Properties;
        if (point.IsXButton1Pressed) e.Handled = _vm.StepBack();
        else if (point.IsXButton2Pressed) e.Handled = _vm.Forward();
    }

    // Only a click on the dimmed area itself closes the palette, not one that bubbled up from the palette.
    private void OnBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, SearchBackdrop)) return;

        _vm?.CloseSearchCommand.Execute(null);
        e.Handled = true;
    }

    // A press no control handled (TextBox and Button handle their own) ends a text edit: the caret and the box's focus
    // styling go. Focus moves to the root, never to nothing, so Ctrl+F and Escape keep working.
    private void OnRootPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm?.IsSearchOpen == true) return;
        if (FocusManager?.GetFocusedElement() is TextBox) Root.Focus();
    }
}
