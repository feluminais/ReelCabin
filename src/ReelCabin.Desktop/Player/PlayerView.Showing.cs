using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Sizing;

namespace ReelCabin.Desktop.Player;

// When the controls show and hide, and what is said over the picture without them.
public partial class PlayerView
{
    private static readonly TimeSpan HideAfter = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan HideAfterLeaving = TimeSpan.FromSeconds(0.5);
    private static readonly TimeSpan PeekLasts = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LoadingShowsAfter = TimeSpan.FromSeconds(0.3);
    private static readonly TimeSpan BufferingShowsAfter = TimeSpan.FromSeconds(0.5);
    private static readonly Cursor NoCursor = new(StandardCursorType.None);

    private enum Controls
    {
        Hidden,

        /// <summary>The seek line and the time, for a moment after a skip by key.</summary>
        Peek,
        Shown,
    }

    private Controls _controls;
    private Fade _overlay = null!;
    private Fade _strip = null!;
    private Fade _news = null!;
    private UiTimer _hide = null!;
    private UiTimer _peek = null!;
    private UiTimer _newsOver = null!;
    private UiTimer _busy = null!;
    private long _pokedAt;
    private TimeSpan _hideAfter = HideAfter;
    private bool _overControl;
    private PlayerNews? _note;
    private bool _busyWaited;

    private void ListenToTime(TimeProvider time)
    {
        (_overlay, _strip, _news) = (new Fade(Overlay, time), new Fade(Strip, time), new Fade(News, time));
        _hide = new UiTimer(time, OnHideDue);
        _peek = new UiTimer(time, () => { if (_controls == Controls.Peek) SetControls(Controls.Hidden); });
        _newsOver = new UiTimer(time, () => { _note = null; UpdateNews(); });
        _busy = new UiTimer(time, () => { _busyWaited = true; UpdateCentre(); });
    }

    /// <summary>The film stands still, or the viewer is at something, so the controls stay.</summary>
    private bool MustStay =>
        _model is not { } model || model.Problem is not null || model.IsLoading || model.IsBeforeStart || !model.State.Playing
        || _overControl || IsPanelOpen || Seek.IsDragging || VolumeSlider.IsDragging || HasFocusedControl;

    /// <summary>The keyboard went to a control. A click never leaves the focus on one.</summary>
    private bool HasFocusedControl => IsKeyboardFocusWithin && !IsFocused;

    /// <summary>The viewer did something: the controls show, and go away after a while of nothing.</summary>
    private void Poke(TimeSpan? hideAfter = null)
    {
        if (_model is not { } model) return;
        _hideAfter = hideAfter ?? HideAfter;
        _pokedAt = model.Parts.Time.GetTimestamp();
        if (_controls != Controls.Shown) SetControls(Controls.Shown);

        // A pointer moves many times a second. The timer looks at the last move when it is due.
        if (!_hide.IsRunning || hideAfter is not null) _hide.Start(_hideAfter);
    }

    private void OnHideDue()
    {
        if (_controls != Controls.Shown || _model is not { } model) return;
        var left = _hideAfter - model.Parts.Time.GetElapsedTime(_pokedAt);
        if (left > TimeSpan.Zero) _hide.Start(left);
        else if (!MustStay) SetControls(Controls.Hidden); // whatever keeps them says so when it ends
    }

    // After any change: a film that was paused shows them, and one that plays again lets them go.
    private void UpdateShowing()
    {
        if (_model is not { } model) return;
        var isBare = model.Problem is not null || model.IsBeforeStart;
        Bottom.IsVisible = BottomShade.IsVisible = !isBare;
        if (model.Problem is not null || model.Player is not null && !model.State.Playing && !_steppedFrame)
        {
            if (_controls != Controls.Shown) Poke();
        }
        else if (_controls == Controls.Shown && !_hide.IsRunning)
        {
            Poke();
        }
    }

    /// <summary>Shows the seek line and the time for a moment. Nothing when the controls show anyway.</summary>
    private void Peek()
    {
        if (_controls == Controls.Shown)
        {
            Poke();
            return;
        }

        SetControls(Controls.Peek);
        _peek.Start(PeekLasts);
    }

    private void SetControls(Controls controls)
    {
        if (controls == _controls) return;
        var before = _controls;
        _controls = controls;
        if (controls != Controls.Hidden)
        {
            var all = controls == Controls.Shown;
            TopShade.IsVisible = all;
            Row.Opacity = all ? 1 : 0;
            Row.IsHitTestVisible = all;
        }

        _overlay.Set(controls != Controls.Hidden);
        _strip.Set(controls == Controls.Shown);
        Cursor = controls == Controls.Shown ? null : NoCursor;
        if (controls != Controls.Shown) _hide.Stop();
        CoverSubtitles();
        if (controls == Controls.Hidden)
        {
            _minute.Stop();
            Follow(null);
            Preview.IsVisible = false;
        }
        else
        {
            if (before == Controls.Peek) Preview.IsVisible = false;
            Update();
        }

        UpdateCard();
        UpdateNews();
    }

    // The first frame of a film has its controls in place.
    private void SnapControls()
    {
        _controls = Controls.Shown;
        TopShade.IsVisible = true;
        Row.Opacity = 1;
        Row.IsHitTestVisible = true;
        Cursor = null;
        _overlay.Snap(true);
        _strip.Snap(true);
        _news.Snap(false);
        (_note, _steppedFrame) = (null, false);
        Poke();
    }

    private void StopShowing()
    {
        ClosePanel();
        PutCardAway();
        if (_showsInfo) ToggleInfo();
        foreach (var timer in (UiTimer[])[_hide, _peek, _newsOver, _busy, _minute]) timer.Stop();
        Follow(null);
        _controls = Controls.Hidden;
        _overlay.Snap(false);
        _strip.Snap(false);
        _news.Snap(false);
        Preview.IsVisible = false;
        Cursor = null;
        _note = null;
    }

    private void CoverSubtitles()
    {
        if (_model?.Player is not { } player || Bounds.Height <= 0) return;
        player.CoverBottom(_controls == Controls.Hidden || !Bottom.IsVisible ? 0 : Math.Min(0.6, (BottomHeight + SubtitleGap) * UiScale / Bounds.Height));
    }

    // A wait shows only once it is one: most are over before that.
    private void UpdateCentre()
    {
        if (_model is not { } model) return;
        ShowProblem(model.Problem);
        ShowLobby(model.IsBeforeStart && model.Problem is null);
        var waits = !model.IsBeforeStart && (model.IsLoading || model.IsBuffering);
        if (!waits)
        {
            _busy.Stop();
            _busyWaited = false;
        }
        else if (!_busyWaited && !_busy.IsRunning)
        {
            _busy.Start(model.IsLoading ? LoadingShowsAfter : BufferingShowsAfter);
        }

        var shows = waits && _busyWaited;
        BusyDisc.Background = model.IsLoading ? null : DiscBrush;
        BusyDisc.IsVisible = !StillMotion.On;
        BusyNote.IsVisible = StillMotion.On;
        BusyText.Text = shows ? model.IsLoading ? "Loading" : "Buffering" : "";
        Busy.IsVisible = shows;
    }

    private static readonly Avalonia.Media.IBrush DiscBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Colors.Black, 0.6).ToImmutable();

    private void Tell(PlayerNews news)
    {
        if (_controls == Controls.Shown && !news.Always) return;
        _note = news;
        _newsOver.Start(news.Lasts);
        UpdateNews();
    }

    // What was just pressed goes before what stays.
    private void UpdateNews()
    {
        if (_model is not { } model) return;
        var news = model.Problem is null ? _note ?? Standing(model) : null;
        if (news is not null)
        {
            NewsGlyph.Icon = news.Icon;
            NewsGlyph.IsVisible = news.Icon is not null;
            NewsSpinner.IsVisible = news.Waits && !StillMotion.On;
            NewsText.Text = news.Text;
        }

        _news.Set(news is not null);
        if (_showsInfo) PlaceNews();
    }

    private static PlayerNews? Standing(PlayerModel model) =>
        model.IsHeldFast ? new PlayerNews(PlayerModel.SpeedText(model.Tuning.Speed), FilmIcon.Fast)
        : model.InRoom && !model.IsBeforeStart ? model.RoomNews : null;
}
