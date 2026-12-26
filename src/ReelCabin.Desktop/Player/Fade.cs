using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using ReelCabin.Desktop.Sizing;

namespace ReelCabin.Desktop.Player;

/// <summary>Shows and hides something over the picture: in fast, out slower, and at once where nothing moves.</summary>
internal sealed class Fade
{
    public static readonly TimeSpan In = TimeSpan.FromMilliseconds(150);
    public static readonly TimeSpan Out = TimeSpan.FromMilliseconds(300);

    private readonly Control _target;
    private readonly DoubleTransition _opacity = new() { Property = Visual.OpacityProperty };
    private readonly UiTimer _gone;

    public Fade(Control target, TimeProvider time)
    {
        _target = target;
        _gone = new UiTimer(time, () => target.IsVisible = false);
        IsOn = target.IsVisible;
    }

    /// <summary>It is shown, or on its way.</summary>
    public bool IsOn { get; private set; }

    public void Set(bool on)
    {
        if (on == IsOn) return;
        IsOn = on;
        _gone.Stop();
        if (on)
        {
            // From nothing, unless it was still on its way out.
            if (!_target.IsVisible) Jump(0);
            _target.IsVisible = true;
        }

        if (StillMotion.On)
        {
            Jump(on ? 1 : 0);
            _target.IsVisible = on;
            return;
        }

        _opacity.Duration = on ? In : Out;
        _target.Transitions = [_opacity];
        _target.Opacity = on ? 1 : 0;
        _target.IsHitTestVisible = on;
        if (!on) _gone.Start(Out);
    }

    /// <summary>In its place at once, as in the first frame of a film.</summary>
    public void Snap(bool on)
    {
        IsOn = on;
        _gone.Stop();
        Jump(on ? 1 : 0);
        _target.IsVisible = on;
    }

    private void Jump(double opacity)
    {
        _target.Transitions = null;
        _target.Opacity = opacity;
        _target.IsHitTestVisible = opacity > 0;
    }
}
