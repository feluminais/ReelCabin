using Avalonia.Controls;
using Avalonia.Input;

namespace ReelCabin.Desktop.Player;

// The keyboard: the keys in Shortcuts, and the way from one control to the next.
public partial class PlayerView
{
    private bool _steppedFrame;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        TakeKey(e);
    }

    /// <summary>A key pressed while the player covers the window, wherever the focus is.</summary>
    public void TakeKey(KeyEventArgs e)
    {
        if (e.Handled || _model is not { } model) return;
        if (IsWriting && e.Key != Key.Tab)
        {
            e.Handled = TakeBoxKey(e);
            return;
        }

        e.Handled = e.Key == Key.Tab ? MoveFocus(back: e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            : TakePanelKey(e) || e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && Escape()
            || IsWayBack(e) || model.Problem is null && Press(model, e);
    }

    private bool Press(PlayerModel model, KeyEventArgs e)
    {
        if (FilmKeys.Press(model, e, out var moved))
        {
            if (moved) Peek();
            return true;
        }

        if (e.KeyModifiers != KeyModifiers.None) return false;
        if (e.PhysicalKey is PhysicalKey.Comma or PhysicalKey.Period)
        {
            StepFrame(model, forward: e.PhysicalKey == PhysicalKey.Period);
            return true;
        }

        if (e.Key is not (Key.F or Key.F11)) return PressForPanel(model, e.Key);
        ToggleFullScreen();
        return true;
    }

    // The frame is what the viewer wants to see, so nothing covers it.
    private void StepFrame(PlayerModel model, bool forward)
    {
        if (!model.StepFrame(forward)) return;
        _steppedFrame = true;
        SetControls(Controls.Hidden);
    }

    /// <summary>One layer at a time: what is open over the picture, full screen, the player.</summary>
    private bool Escape()
    {
        if (ClosePanel()) return true;
        if (_chatCovers)
        {
            SetChat(false);
            return true;
        }

        if (IsFullScreen) ToggleFullScreen();
        else Leave();
        return true;
    }

    // The app's own keys for going back leave the player at once, and full screen with it.
    private bool IsWayBack(KeyEventArgs e)
    {
        var back = e is { Key: Key.Back or Key.BrowserBack, KeyModifiers: KeyModifiers.None } or { Key: Key.Left, KeyModifiers: KeyModifiers.Alt };
        if (back) Leave();
        return back;
    }

    // The row, the chat, Back, the seek bar, and around again. The first Tab lands on Play.
    private bool MoveFocus(bool back)
    {
        Poke();
        if (IsPanelOpen) return MoveInPanel(back ? -1 : 1, wraps: true);

        var stops = Stops().Where(c => c is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true, IsTabStop: true }).ToList();
        if (stops.Count == 0) return true;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        var at = stops.FindIndex(c => ReferenceEquals(c, focused));
        var next = at < 0 ? back ? stops.Count - 1 : 0 : (at + (back ? -1 : 1) + stops.Count) % stops.Count;
        stops[next].Focus(NavigationMethod.Tab, back ? KeyModifiers.Shift : KeyModifiers.None);
        return true;
    }

    private IEnumerable<Control> Stops() => [.. Bottom.IsVisible ? Row.InView : [], .. CardStops(), .. CentreStops(), .. SideStops(), BackButton, .. Bottom.IsVisible ? (Control[])[Seek] : []];
}
