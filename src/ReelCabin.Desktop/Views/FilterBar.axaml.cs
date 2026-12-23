using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace ReelCabin.Desktop.Views;

/// <summary>The filter box and Filters panel above a poster grid.</summary>
public partial class FilterBar : UserControl
{
    public FilterBar()
    {
        InitializeComponent();
    }

    // Closing the panel during the click would take the button away before its command runs.
    private void OnFindOnlineClick(object? sender, RoutedEventArgs e) => Dispatcher.UIThread.Post(() => FiltersButton.Flyout?.Hide());

    // Escape in the filter clears what was typed. With nothing typed it is left for the layers outside.
    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || sender is not TextBox { Text.Length: > 0 } box) return;

        box.Text = "";
        e.Handled = true;
    }
}
