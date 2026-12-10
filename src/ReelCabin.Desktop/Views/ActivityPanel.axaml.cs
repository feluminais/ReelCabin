using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ReelCabin.Desktop.Views;

public partial class ActivityPanel : UserControl
{
    /// <summary>Runs when the heading row is clicked. The window sets it to hide the panel.</summary>
    public static readonly StyledProperty<ICommand?> HeaderCommandProperty =
        AvaloniaProperty.Register<ActivityPanel, ICommand?>(nameof(HeaderCommand));

    // How far from the end still counts as at the end, so a rounding gap does not stop the list following.
    private const double EndSlack = 4;

    public ActivityPanel()
    {
        InitializeComponent();
        Scroller.ScrollChanged += OnScrollChanged;
    }

    public ICommand? HeaderCommand
    {
        get => GetValue(HeaderCommandProperty);
        set => SetValue(HeaderCommandProperty, value);
    }

    /// <summary>True while the list shows its last entry: new entries then scroll into view.</summary>
    public bool IsFollowing { get; private set; } = true;

    private bool AtEnd => Scroller.Offset.Y >= Scroller.Extent.Height - Scroller.Viewport.Height - EndSlack;

    // A move of the offset is the reader scrolling (or this panel scrolling to the end, which lands at the end).
    // A change of size alone is entries arriving, changing or leaving, or the panel resizing.
    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.OffsetDelta.Y != 0) IsFollowing = AtEnd;
        else if (IsFollowing && !AtEnd) Scroller.ScrollToEnd();

        ToLatest.IsVisible = !IsFollowing;
    }

    private void OnToLatest(object? sender, RoutedEventArgs e)
    {
        IsFollowing = true;
        ToLatest.IsVisible = false;
        Scroller.ScrollToEnd();
    }
}
