using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace ReelCabin.Desktop.Tests.Support;

/// <summary>The "⋯" menus, opened and pressed the way a window shows them.</summary>
internal static class MoreMenu
{
    /// <summary>Opens the button's menu and returns the entries it shows.</summary>
    public static List<MenuItem> Open(Button more)
    {
        if (more.Flyout is null) more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // a row's, made by the click
        else more.Flyout.ShowAt(more);
        var flyout = (MenuFlyout)(more.Flyout ?? FlyoutBase.GetAttachedFlyout(more))!;
        Ui.Flush();
        return flyout.Items.OfType<MenuItem>().Where(i => i.IsVisible).ToList();
    }

    /// <summary>Opens the button's menu and returns the headers it shows, with "-" for each line between groups.</summary>
    public static List<string?> Lines(Button more)
    {
        Open(more);
        var flyout = (MenuFlyout)(more.Flyout ?? FlyoutBase.GetAttachedFlyout(more))!;
        return flyout.Items.OfType<Control>().Where(c => c.IsVisible)
            .Select(c => c is Separator ? "-" : (c as MenuItem)?.Header as string).ToList();
    }

    /// <summary>With the focus on the button, opens its menu and presses Enter on one entry.</summary>
    public static void Choose(Window window, Button more, string header)
    {
        more.Focus();
        var item = Open(more).Single(i => (string?)i.Header == header);
        item.Focus();
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
        Ui.Flush();
    }
}
