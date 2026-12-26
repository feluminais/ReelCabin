using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using ReelCabin.Desktop.Sizing;

namespace ReelCabin.Desktop.Player.Panels;

/// <summary>How a panel comes in: a few pixels up while it fades in. It goes at once.</summary>
internal static class PanelIn
{
    private static readonly Animation Rise = new()
    {
        Duration = TimeSpan.FromMilliseconds(120),
        Easing = new CubicEaseOut(),
        Children =
        {
            new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Visual.OpacityProperty, 0.0), new Setter(TranslateTransform.YProperty, 4.0) } },
            new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Visual.OpacityProperty, 1.0), new Setter(TranslateTransform.YProperty, 0.0) } },
        },
    };

    public static void Run(Control panel)
    {
        if (!StillMotion.On) _ = Rise.RunAsync(panel);
    }
}
