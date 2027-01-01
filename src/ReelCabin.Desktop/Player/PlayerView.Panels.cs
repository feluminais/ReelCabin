using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Desktop.Player.Panels;

namespace ReelCabin.Desktop.Player;

// The panel over the row: one at a time, made when it opens and gone when it closes.
public partial class PlayerView
{
    private const double StripHeight = 40;

    private FilmPanel? _panel;
    private Border? _panelFrame;
    private ScrollViewer? _panelScroll;
    private Button? _opener;
    private IInputElement? _focusBefore;
    private bool _showsInfo;

    private bool IsPanelOpen => _panel is not null;

    private void OnTracks(object? sender, RoutedEventArgs e) => TogglePanel(TracksButton, Tracks);

    private void OnSpeed(object? sender, RoutedEventArgs e) => TogglePanel(SpeedButton, m => ChoicePanel.Speeds(m, CloseIt));

    private void OnEpisodes(object? sender, RoutedEventArgs e) => TogglePanel(EpisodesButton, m => Episodes(m));

    private void OnChapters(object? sender, RoutedEventArgs e) => TogglePanel(ChapterButton, m => Chapters(m));

    private void OnMore(object? sender, RoutedEventArgs e) => TogglePanel(MoreButton, More);

    private void OnQuality(object? sender, RoutedEventArgs e) => TogglePanel(QualityButton, Qualities);

    private bool PressForPanel(PlayerModel model, Key key)
    {
        switch (key)
        {
            case Key.A when model.IsOpen:
                TogglePanel(TracksButton, Tracks, byKey: true);
                return true;
            case Key.Q when QualityButton is { IsVisible: true, IsEnabled: true }:
                TogglePanel(QualityButton, Qualities, byKey: true);
                return true;
            case Key.E when model.IsOpen && EpisodesButton.IsVisible:
                TogglePanel(Row.IsDropped(EpisodesButton) ? MoreButton : EpisodesButton, m => Episodes(m), byKey: true);
                return true;
            case Key.C when model.Parts.Chat is { IsAvailable: true }:
                ToggleChat();
                return true;
            case Key.Enter when model.Parts.Chat is { IsAvailable: true }:
                Write();
                return true;
            case Key.I:
                ToMini();
                return true;
            default:
                return false;
        }
    }

    // The way in and the way out are the same button.
    private void TogglePanel(Button opener, Func<PlayerModel, FilmPanel> make, bool byKey = false)
    {
        if (_opener == opener && IsPanelOpen)
        {
            ClosePanel();
            return;
        }

        if (_model is { } model) Open(make(model), opener, default, byKey || opener.Classes.Contains(":focus-visible"));
    }

    private void OpenMoreAt(Point at)
    {
        if (_model is { } model) Open(More(model), null, at, byKeyboard: false);
    }

    /// <summary>Puts a panel over the row, in place of the one that is open.</summary>
    private void Open(FilmPanel panel, Button? opener, Point at, bool byKeyboard)
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        ClosePanel();
        if (_chatCovers) SetChat(false);
        Poke();
        (_opener, _focusBefore) = (opener, byKeyboard ? focused : null);
        opener?.Classes.Set("open", true);
        if (opener is not null) ToolTip.SetIsOpen(opener, false);
        PanelLayer.Anchor = opener;
        PanelLayer.At = at;
        PanelLayer.TopEdge = (IsFullScreen ? StripHeight : StripHeight / UiScale) + 4;
        _panelScroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _panelFrame = new Border { Classes = { "floating", "filmPanel" }, Child = _panelScroll };
        PanelLayer.Children.Add(_panelFrame);
        Fill(panel);
        PanelIn.Run(_panelFrame);
        if (byKeyboard) panel.FirstStop?.Focus(NavigationMethod.Directional);
    }

    // Another list in the same frame, as from More to its sleep timer.
    private void Turn(FilmPanel panel)
    {
        if (_panelScroll is null) return;
        var byKeyboard = _focusBefore is not null || _panelFrame!.IsKeyboardFocusWithin && HasVisibleFocus;
        Fill(panel);
        if (byKeyboard) panel.FirstStop?.Focus(NavigationMethod.Directional);
    }

    private void Fill(FilmPanel panel)
    {
        _panel?.OnClosed();
        _panel = panel;
        AutomationProperties.SetName(_panelFrame!, panel.Title);
        _panelScroll!.Content = panel;

        // A long list opens at what plays, in its first frame.
        _panelScroll.Offset = default;
        PanelLayer.InvalidateMeasure();
        PanelLayer.UpdateLayout();
        _panelScroll.Offset = new Vector(0, panel.StartAt(_panelScroll.Viewport.Height));
        PanelLayer.UpdateLayout();
    }

    private void CloseIt() => ClosePanel();

    /// <summary>Closes the open panel. False when there is none.</summary>
    private bool ClosePanel()
    {
        if (_panel is not { } panel) return false;
        var hadFocus = _panelFrame!.IsKeyboardFocusWithin;
        if (_panelFrame.IsPointerOver) _overControl = false; // a pointer that rests is over the picture then, and tells nobody
        var (opener, before) = (_opener, _focusBefore);
        opener?.Classes.Set("open", false);
        (_panel, _opener, _focusBefore) = (null, null, null);
        panel.OnClosed();

        // Back to where the keyboard came from, before the panel takes the focus with it.
        if (hadFocus) (before is Control { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } was ? was : (IInputElement)this).Focus();
        PanelLayer.Children.Clear();
        (_panelFrame, _panelScroll) = (null, null);
        Poke();
        return true;
    }

    // A panel's button can lose its place in the row while the window gets narrower.
    private void FollowDropped()
    {
        if (_opener is { } opener && Row.IsDropped(opener))
        {
            opener.Classes.Set("open", false);
            _opener = MoreButton;
            MoreButton.Classes.Set("open", true);
            PanelLayer.Anchor = MoreButton;
            PanelLayer.InvalidateArrange();
        }

        _panel?.Refresh();
    }

    private bool TakePanelKey(KeyEventArgs e)
    {
        if (_panel is not { } panel || e.KeyModifiers != KeyModifiers.None) return false;
        switch (e.Key)
        {
            case Key.Up or Key.Down:
                return MoveInPanel(e.Key == Key.Down ? 1 : -1, wraps: false);
            case Key.Home or Key.End:
                panel.MoveFocus(FocusedInPanel, e.Key == Key.Home ? FocusMove.First : FocusMove.Last, wraps: false);
                return true;
            case Key.Escape when panel.GoBack is { } back:
                back();
                return true;
            default:
                return false;
        }
    }

    private bool MoveInPanel(int by, bool wraps)
    {
        _panel?.MoveFocus(FocusedInPanel, by > 0 ? FocusMove.Next : FocusMove.Previous, wraps);
        return true;
    }

    private Control? FocusedInPanel =>
        _panelFrame is { IsKeyboardFocusWithin: true } ? TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control : null;

    private bool HasVisibleFocus => FocusedInPanel?.Classes.Contains(":focus-visible") == true;

    private FilmPanel Tracks(PlayerModel model) => new TracksPanel(model, () => _ = AddSubtitlesAsync(model)) { Close = CloseIt };

    private FilmPanel Qualities(PlayerModel model) => new QualityPanel(model) { Close = CloseIt };

    private FilmPanel Episodes(PlayerModel model, Action? back = null) => new EpisodesPanel(model) { Close = CloseIt, GoBack = back }.Filled();

    private FilmPanel Chapters(PlayerModel model, Action? back = null) => new ChaptersPanel(model) { Close = CloseIt, GoBack = back }.Filled();

    private FilmPanel More(PlayerModel model)
    {
        void Back() => Turn(More(model));
        return new MorePanel(model, new MoreActions(
            Audio: () => Turn(TrackList(TrackKind.Audio)),
            Subtitles: () => Turn(TrackList(TrackKind.Subtitle)),
            Speed: () => Turn(ChoicePanel.Speeds(model, CloseIt, Back)),
            Episodes: () => Turn(Episodes(model, Back)),
            Chapters: () => Turn(Chapters(model, Back)),
            Picture: () => Turn(ChoicePanel.Fits(model, CloseIt, Back)),
            Sleep: () => Turn(ChoicePanel.SleepTimes(model, CloseIt, Back)),
            OtherPlayers: () => Turn(ChoicePanel.Players(model, model.OtherPlayers, CloseIt, Back)),
            Mini: ToMini,
            ToggleInfo: ToggleInfo,
            RoomWindow: () => model.Parts.People?.OpenWindowCommand.Execute(null))
        {
            Missing = () => (Dropped(SpeedButton), Dropped(EpisodesButton), Dropped(MiniButton)),
            IsInfoOn = () => _showsInfo,
        }) { Close = CloseIt };

        TrackListPanel TrackList(TrackKind kind) => new TrackListPanel(model, kind, () =>
        {
            CloseIt();
            _ = AddSubtitlesAsync(model);
        }) { Close = CloseIt, GoBack = Back }.Filled();

        bool Dropped(Control control) => control.IsVisible && Row.IsDropped(control);
    }

    private async Task AddSubtitlesAsync(PlayerModel model)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add subtitles",
            FileTypeFilter = [new FilePickerFileType("Subtitles") { Patterns = SubtitleFiles.Select(end => "*" + end).ToList() }],
        });
        if (picked is [var file] && file.TryGetLocalPath() is { } path) await model.AddSubtitlesAsync(path);
    }
}
