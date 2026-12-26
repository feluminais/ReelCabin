using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ReelCabin.Desktop.Sizing;

namespace ReelCabin.Desktop.Player;

/// <summary>Turns in the middle while the film opens or waits for data. It shows only once that is a wait: most are over before.</summary>
public sealed class WaitMark : Panel
{
    private static readonly TimeSpan LoadingShowsAfter = TimeSpan.FromSeconds(0.3);
    private static readonly TimeSpan BufferingShowsAfter = TimeSpan.FromSeconds(0.5);
    private static readonly IBrush OverPicture = new SolidColorBrush(Colors.Black, 0.6).ToImmutable();

    private readonly Border _disc;
    private readonly Border _note;
    private readonly TextBlock _words = new() { FontSize = 14 };
    private UiTimer? _due;
    private PlayerModel? _model;
    private Aloud? _aloud;
    private bool _waited;

    public WaitMark()
    {
        (IsVisible, IsHitTestVisible) = (false, false);
        _disc = new Border
        {
            Width = 64,
            Height = 64,
            CornerRadius = new CornerRadius(32),
            Child = new Spinner { Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        _note = new Border { Classes = { "filmNote" }, Padding = new Thickness(12, 7), Child = _words };
        Children.AddRange([_disc, _note]);
    }

    public void Attach(PlayerModel model, Aloud aloud)
    {
        (_model, _aloud) = (model, aloud);
        _due = new UiTimer(model.Parts.Time, () =>
        {
            _waited = true;
            Refresh();
        });
    }

    /// <summary>Called after each change of the film's state.</summary>
    public void Refresh()
    {
        if (_model is not { } model || _due is null) return;
        if (model.IsBeforeStart || !model.IsLoading && !model.IsBuffering)
        {
            Stop();
            return;
        }

        if (!_waited && !_due.IsRunning) _due.Start(model.IsLoading ? LoadingShowsAfter : BufferingShowsAfter);
        if (!_waited) return;
        _disc.Background = model.IsLoading ? null : OverPicture;
        _disc.IsVisible = !StillMotion.On;
        _note.IsVisible = StillMotion.On;
        IsVisible = true;
        var words = model.IsLoading ? "Loading" : "Buffering";
        if (words == _words.Text) return;
        _words.Text = words;
        _aloud?.Say(words);
    }

    public void Stop()
    {
        _due?.Stop();
        _waited = false;
        IsVisible = false;
        _words.Text = "";
    }
}
