using Avalonia.Controls;
using Avalonia.Input;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// Keeps keyboard focus (Tab and arrow keys) in view inside a <see cref="ScrollViewer"/> without letting pointer
/// clicks or window reactivation (for instance after taking a screenshot) yank a scrolled page back up to a control
/// that still held focus off-screen.
/// </summary>
public static class ScrollFocus
{
    private static bool _installed;

    /// <summary>Registers the focus-scroll handler on <see cref="ScrollViewer"/> once for the lifetime of the app.</summary>
    public static void Install()
    {
        if (_installed) return;
        _installed = true;

        InputElement.GotFocusEvent.AddClassHandler<ScrollViewer>(OnGotFocus);
    }

    private static void OnGotFocus(ScrollViewer scroller, FocusChangedEventArgs e)
    {
        if (e.NavigationMethod is not (NavigationMethod.Tab or NavigationMethod.Directional)) return;
        if (e.Source is Control control && !ReferenceEquals(control, scroller))
            control.BringIntoView();
    }
}
