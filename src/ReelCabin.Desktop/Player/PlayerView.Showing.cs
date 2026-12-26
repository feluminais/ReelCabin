using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ReelCabin.Desktop.Player;

// When the controls show and hide, and what is said over the picture without them.
public partial class PlayerView
{
    private static readonly TimeSpan HideAfter = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan HideAfterLeaving = TimeSpan.FromSeconds(0.5);
    private static readonly TimeSpan PeekLasts = TimeSpan.FromSeconds(1);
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
    private UiTimer _hide = null!;
    private UiTimer _peek = null!;
    private long _pokedAt;
    private TimeSpan _hideAfter = HideAfter;
    private bool _overControl;

    private void ListenToTime(TimeProvider time)
    {
        (_overlay, _strip) = (new Fade(Overlay, time), new Fade(Strip, time));
        News.Attach(time, Heard);
        _hide = new UiTimer(time, OnHideDue);
        _peek = new UiTimer(time, () => { if (_controls == Controls.Peek) SetControls(Controls.Hidden); });
    }

    /// <summary>The film stands still, or the viewer is at something, so the controls stay.</summary>
    private bool MustStay =>
        _model is not { } model || model.Problem is not null || model.IsLoading || model.IsBeforeStart || !model.State.Playing
        || _overControl || IsPanelOpen || _chatCovers || Seek.IsDragging || VolumeSlider.IsDragging || HasFocusedControl;

    /// <summary>The keyboard went to a control. A click never leaves the focus on one.</summary>
    private bool HasFocusedControl => IsKeyboardFocusWithin && !IsFocused && !Side.IsKeyboardFocusWithin; // the chat stays anyway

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
            HidePreview();
        }
        else
        {
            if (before == Controls.Peek) HidePreview();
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
        News.Clear();
        _steppedFrame = false;
        CoverSubtitles();
        Poke();
    }

    private void StopShowing()
    {
        ClosePanel();
        UpdateChat();
        _bubbles?.Clear();
        PutCardAway();
        if (_showsInfo) ToggleInfo();
        foreach (var timer in (UiTimer[])[_hide, _peek, _minute]) timer.Stop();
        Busy.Stop();
        News.Clear();
        Follow(null);
        _controls = Controls.Hidden;
        _overlay.Snap(false);
        _strip.Snap(false);
        HidePreview();
        Cursor = null;
        CoverSubtitles(); // in the small window they have their own place
    }

    private void CoverSubtitles()
    {
        if (_model?.Player is not { } player || Bounds.Height <= 0) return;
        player.CoverBottom(_controls == Controls.Hidden || !Bottom.IsVisible ? 0 : Math.Min(0.6, (BottomHeight + SubtitleGap) * UiScale / Bounds.Height));
    }

    private void UpdateCentre()
    {
        if (_model is not { } model) return;
        ShowProblem(model.Problem);
        ShowLobby(model.IsBeforeStart && model.Problem is null);
        Busy.Refresh();
    }

    private void Tell(PlayerNews news)
    {
        if (!_isOn) return;
        if (_controls == Controls.Shown && !news.Always)
        {
            Heard.Say(news.Spoken); // the control that shows it isn't the one with the focus
            return;
        }

        News.Say(news);
        if (_showsInfo) PlaceNews();
    }

    private void UpdateNews()
    {
        if (_model is not { } model) return;
        if (model.Problem is null) News.Stand(model.StandingNews);
        else News.Clear();
        if (_showsInfo) PlaceNews();
    }
}
