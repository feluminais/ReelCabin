using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace ReelCabin.Desktop.Sizing;

/// <summary>
/// Takes every transition away while it is on (the app's own and those of Fluent's templates, such as the toggle
/// switch's sliding knob, which no style can reach) and gives each one back when it ends. It also marks each window
/// with the <see cref="WindowClass"/> class, for the styles in Styles/StillMotion.axaml.
/// </summary>
public static class StillMotion
{
    private static readonly List<(WeakReference<Animatable> Target, Transitions Was)> Stilled = [];
    private static bool _hooked;

    // Controls come and go while it is on: the list drops the collected ones each time it doubles.
    private static int _pruneAt = 1024;

    public const string WindowClass = "stillMotion";

    public static bool On { get; private set; }

    /// <summary>
    /// Switches still motion on or off for everything in <paramref name="roots"/> and, while on, for every control
    /// shown and every transition set later.
    /// </summary>
    public static void Set(bool on, IEnumerable<Visual> roots)
    {
        if (on == On) return;

        On = on;
        foreach (var root in roots) root.Classes.Set(WindowClass, on);
        if (on)
        {
            Hook();
            foreach (var root in roots)
            {
                foreach (var visual in root.GetSelfAndVisualDescendants()) Still(visual);
            }

            return;
        }

        foreach (var (weak, was) in Stilled)
        {
            if (!weak.TryGetTarget(out var target) || target.Transitions is not null) continue;

            // A template sets its transitions as a local value, which clearing would lose. A style's come back.
            target.ClearValue(Animatable.TransitionsProperty);
            if (target.Transitions is null) target.Transitions = was;
        }

        Stilled.Clear();
    }

    private static void Hook()
    {
        if (_hooked) return;

        _hooked = true;
        // A control shown later loses its transitions once it is styled and in place, and so does a transition a
        // style or state brings after that.
        Control.LoadedEvent.AddClassHandler<Control>((control, _) =>
        {
            if (!On) return;

            if (control is TopLevel) control.Classes.Add(WindowClass);
            Still(control);
        });
        Animatable.TransitionsProperty.Changed.AddClassHandler<Animatable>((target, _) =>
        {
            if (On) Dispatcher.UIThread.Post(() => { if (On) Still(target); });
        });
    }

    private static void Still(Animatable target)
    {
        if (target.Transitions is not { Count: > 0 } was) return;

        target.Transitions = null;
        if (Stilled.Count >= _pruneAt)
        {
            Stilled.RemoveAll(entry => !entry.Target.TryGetTarget(out _));
            _pruneAt = Math.Max(1024, Stilled.Count * 2);
        }

        Stilled.Add((new WeakReference<Animatable>(target), was));
    }
}
