using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>What "Rate" opens: the name, the stars and the number. It closes once a rating is given or taken back.</summary>
internal static class RatePopup
{
    /// <summary>Opens under what the keyboard is on, else where the pointer is.</summary>
    public static void Show(Window owner, Control page, MyRatingViewModel rating)
    {
        var editor = new MyRatingEditor { DataContext = rating };
        var flyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = rating.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 380, HorizontalAlignment = HorizontalAlignment.Left },
                    editor,
                },
            },
        };
        rating.Done += flyout.Hide;
        flyout.Opened += (_, _) => editor.TakeFocus();

        // The menu it was chosen from closes first, and gives the focus back.
        Dispatcher.UIThread.Post(() =>
        {
            if (owner.FocusManager?.GetFocusedElement() is Control control && ((IPseudoClasses)control.Classes).Contains(":focus-visible"))
                flyout.ShowAt(control);
            else flyout.ShowAt(page, showAtPointer: true);
        }, DispatcherPriority.Input);
    }
}
