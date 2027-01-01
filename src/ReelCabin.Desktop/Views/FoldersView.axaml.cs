using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

public partial class FoldersView : UserControl
{
    private const double NarrowWidth = 620;

    private FoldersViewModel? _page;
    private (ItemsControl List, int Index)? _pressed;

    public FoldersView()
    {
        InitializeComponent();
        _ = new ScrollMemory(this, Scroller);
        FolderList.AddHandler(Button.ClickEvent, RememberRow, handledEventsToo: true);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Classes.Set("narrow", availableSize.Width < NarrowWidth);
        return base.MeasureOverride(availableSize);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_page is not null) _page.Acted -= KeepFocus;
        _page = DataContext as FoldersViewModel;
        if (_page is not null) _page.Acted += KeepFocus;
        base.OnDataContextChanged(e);
    }

    private void RememberRow(object? sender, RoutedEventArgs e)
    {
        _pressed = e.Source is Button { DataContext: IgnoredItem item } button
                   && button.FindAncestorOfType<ItemsControl>() is { } list && list.Items.IndexOf(item) is >= 0 and var index
            ? (list, index)
            : null;
    }

    // A row that was deleted, moved or added back took the focus with it. The row that came in its place gets it.
    private void KeepFocus()
    {
        if (_pressed is not { } pressed) return;

        _pressed = null;
        Dispatcher.UIThread.Post(() =>
        {
            if (TopLevel.GetTopLevel(this) is not { } top
                || top.FocusManager?.GetFocusedElement() is Visual { IsEffectivelyVisible: true } and not TopLevel) return;

            var row = pressed.List.ContainerFromIndex(Math.Min(pressed.Index, pressed.List.ItemCount - 1));
            (FocusTargets.First(row) ?? FocusTargets.First(this))?.Focus();
        }, DispatcherPriority.Loaded);
    }
}
