using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

public partial class SharingView : UserControl
{
    // Tab reaches only rows that exist, and the list makes a row once it comes near sight. So the focused row is brought
    // into sight with room for its neighbours, and Tab finds the next row there.
    private const double NeighbourRoom = 48;
    private const double WideThreshold = 1160;

    private SharingViewModel? _vm;
    private bool _isWide;

    public SharingView()
    {
        InitializeComponent();
        _ = new ScrollMemory(this, Scroller);
        PeopleList.GotFocus += OnPeopleFocus;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var wide = !double.IsInfinity(availableSize.Width) && availableSize.Width >= WideThreshold;
        if (wide != _isWide)
        {
            _isWide = wide;
            Classes.Set("wide", wide);
            if (wide)
            {
                // Equal halves: the log's lines are as long as the people rows, and a narrower log wraps every one.
                SectionsGrid.ColumnDefinitions = ColumnDefinitions.Parse("*,*");
                SectionsGrid.ColumnSpacing = 36;
                Grid.SetColumn(SecondaryHost, 1);
                Grid.SetRow(SecondaryHost, 0);
            }
            else
            {
                SectionsGrid.ColumnDefinitions = ColumnDefinitions.Parse("*");
                SectionsGrid.ColumnSpacing = 0;
                Grid.SetColumn(SecondaryHost, 0);
                Grid.SetRow(SecondaryHost, 1);
            }
        }

        return base.MeasureOverride(availableSize);
    }

    private void OnPeopleFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.NavigationMethod is not (NavigationMethod.Tab or NavigationMethod.Directional)) return;
        var row = (e.Source as Visual)?.GetSelfAndVisualAncestors().FirstOrDefault(v => v.GetVisualParent() is VirtualizingStackPanel);
        if (row is not Control container) return;

        var size = container.Bounds.Size;
        container.BringIntoView(new Rect(0, -NeighbourRoom, size.Width, size.Height + 2 * NeighbourRoom));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _vm = DataContext as SharingViewModel;
        if (_vm is null) return;

        _vm.ConnectionNeeded += OnConnectionNeeded;
        _vm.RowsRemoved += OnRowsRemoved;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_vm is null) return;

        _vm.ConnectionNeeded -= OnConnectionNeeded;
        _vm.RowsRemoved -= OnRowsRemoved;
        _vm = null;
    }

    // The fields just became visible, so they can take the focus once laid out.
    private void OnConnectionNeeded() => Dispatcher.UIThread.Post(() =>
    {
        PublicBox.Focus();
        PublicBox.BringIntoView();
    }, DispatcherPriority.Loaded);

    // What had the focus may have gone with the row. The next row's header takes it, or else the next stream's Stop.
    private void OnRowsRemoved(PersonRow? near) => Dispatcher.UIThread.Post(() =>
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is InputElement { IsEffectivelyVisible: true, IsTabStop: true }) return;

        UpdateLayout();
        var target = (near is null ? null : HeaderOf(near)) ?? FocusTargets.First(WatchingList) ?? Switch;
        target.Focus();
    }, DispatcherPriority.Loaded);

    private Button? HeaderOf(PersonRow row) =>
        PeopleList.ContainerFromItem(row)?.GetVisualDescendants().OfType<Button>().FirstOrDefault();
}
