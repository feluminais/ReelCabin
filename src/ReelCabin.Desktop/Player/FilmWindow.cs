using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Sizing;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// The window films play in, beside the library's. Closing it ends the film and hides the window, which stays where it is for the
/// next one: with the library in the tray since the start, closing the only window there is would end the app.
/// </summary>
internal sealed class FilmWindow : Window
{
    private const double LeastWidth = 480;
    private const double LeastHeight = 270;

    private readonly PlayerModel _model;
    private AppSettings _settings;
    private bool _closing;

    /// <param name="model">What the controls show and do.</param>
    /// <param name="library">The main window. This one opens on the same screen.</param>
    public FilmWindow(PlayerModel model, Window library)
    {
        _model = model;
        View = new PlayerView();
        View.Attach(model);
        Content = View;
        Background = Brushes.Black;
        Icon = AppIcons.Current();
        WindowDecorations = WindowDecorations.BorderOnly;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = 40;
        WindowStartupLocation = WindowStartupLocation.Manual;

        var store = model.Parts.Settings;
        _settings = store.Load();
        store.Changed += FollowSettings;
        Closed += (_, _) => store.Changed -= FollowSettings;
        ScaleControls();
        model.Changed += NameFilm;
        NameFilm();

        var screen = library.Screens.ScreenFromWindow(library) ?? library.Screens.Primary;
        _ = WindowSize.OfFilm(this, screen, store); // kept alive by this window's events
        if (screen is not null) Position = MiddleOf(screen);
    }

    /// <summary>The viewer closed the window, and the film with it.</summary>
    public event Action? CloseRequested;

    public PlayerView View { get; }

    /// <summary>Brings the window to the front.</summary>
    public void Present()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>Takes the window off the screen until the next film. It goes before its full screen does, which nobody sees end.</summary>
    public void PutAway()
    {
        if (IsVisible) Hide();
        View.Hide();
    }

    /// <summary>Closes the window for good, with the app.</summary>
    public void CloseWithLibrary()
    {
        _closing = true;
        Close();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closing || e.CloseReason != WindowCloseReason.WindowClosing) return;
        e.Cancel = true;
        CloseRequested?.Invoke();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ClientSizeProperty) ScaleControls();
    }

    // Every key is the player's, also with the focus on nothing.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        View.TakeKey(e);
    }

    private void FollowSettings(AppSettings saved) => Dispatcher.UIThread.Post(() =>
    {
        _settings = saved;
        ScaleControls();
    });

    // By this window's own width, so the controls are larger in full screen than in a small window.
    private void ScaleControls()
    {
        if (_settings is null) return; // the base class sets its size first
        var scale = UiSizes.For(_settings, ClientSize.Width).TextScale;
        if (Resources.TryGetValue("UiScale", out var now) && now is double same && same == scale) return;
        Resources["UiScale"] = scale;
        (MinWidth, MinHeight) = (LeastWidth * scale, LeastHeight * scale);
    }

    private void NameFilm() =>
        Title = _model.Facts is not { } facts ? "ReelCabin" : facts.EpisodeLine is { } line ? $"{facts.Title} · {line}" : facts.Title;

    private PixelPoint MiddleOf(Screen screen)
    {
        var size = PixelSize.FromSize(new Size(Width, Height), screen.Scaling);
        return screen.WorkingArea.CenterRect(new PixelRect(size)).Position;
    }
}
