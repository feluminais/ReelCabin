using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// Closes a tooltip as soon as the pointer leaves the control it belongs to. Avalonia keeps one open while the pointer
/// is over the tooltip itself, which only helps when there is something in it to click. None of the app's tooltips has
/// that, so the pointer goes through them to what is underneath.
/// </summary>
public static class PassiveTips
{
    private static bool _installed;

    /// <summary>Makes every tooltip let the pointer through, once for the lifetime of the app.</summary>
    public static void Install()
    {
        if (_installed) return;
        _installed = true;

        // A tooltip makes its popup the first time it opens, and the popup hands this on to the window it shows.
        StyledElement.ParentProperty.Changed.AddClassHandler<ToolTip>((_, e) =>
        {
            if (e.NewValue is Popup popup) popup.IsHitTestVisible = false;
        });
    }
}
