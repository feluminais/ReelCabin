using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Styling;
using ReelCabin.Desktop.Sizing;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// Brief opacity settle when a container's content swaps (Home filter, page change, List/Tiles switch, season change).
/// Skipped when reduced/still motion is active.
/// </summary>
public static class QuickSwap
{
    private static readonly ConditionalWeakTable<Control, CancellationTokenSource> Active = new();

    public static void Pulse(Control target, double fromOpacity = 0.45, int ms = 110)
    {
        if (StillMotion.On)
        {
            target.Opacity = 1;
            return;
        }

        if (Active.TryGetValue(target, out var prior))
        {
            prior.Cancel();
            prior.Dispose();
            Active.Remove(target);
        }

        var cts = new CancellationTokenSource();
        Active.Add(target, cts);

        var animation = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(ms),
            Easing = new CubicEaseOut(),
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame
                {
                    Cue = new Cue(0.0),
                    Setters = { new Setter(Visual.OpacityProperty, fromOpacity) },
                },
                new KeyFrame
                {
                    Cue = new Cue(1.0),
                    Setters = { new Setter(Visual.OpacityProperty, 1.0) },
                },
            },
        };

        _ = RunAsync(target, animation, cts);
    }

    private static async Task RunAsync(Control target, Animation animation, CancellationTokenSource cts)
    {
        try
        {
            await animation.RunAsync(target, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Replaced by a newer Pulse.
        }
        finally
        {
            if (Active.TryGetValue(target, out var current) && ReferenceEquals(current, cts))
            {
                target.Opacity = 1;
                Active.Remove(target);
            }
            cts.Dispose();
        }
    }
}
