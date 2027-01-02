using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

public partial class ReviewView : UserControl
{
    private ReviewViewModel? _vm;
    private bool _shift; // held for the click that is on its way

    public ReviewView()
    {
        InitializeComponent();
        _ = new ScrollMemory(this, Scroller);
        AddHandler(PointerReleasedEvent, (_, e) => _shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) => _shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel);
        AddHandler(Button.ClickEvent, OnTick);
    }

    // A box shows what the page says is ticked. Shift ticks every file from the last one on.
    private void OnTick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || e.Source is not CheckBox box || !box.Classes.Contains("tick")) return;

        switch (box.DataContext)
        {
            case ReviewRowViewModel row:
                if (_shift) _vm.Selection.SelectRange(row);
                else _vm.Selection.Toggle(row);
                box.SetCurrentValue(ToggleButton.IsCheckedProperty, row.IsSelected); // the click turned the box by itself
                break;
            case ReviewGroup group:
                group.Tick();
                break;
            default:
                _vm.TickAll();
                break;
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_vm is not null) _vm.Items.CollectionChanged -= OnItemsChanged;
        _vm = DataContext as ReviewViewModel;
        if (_vm is not null) _vm.Items.CollectionChanged += OnItemsChanged;
        base.OnDataContextChanged(e);
    }

    // A row the viewer settled (picked, or "Not a movie or show") leaves the list with the button they pressed. The
    // focus goes to the row that took its place, or the nearest one built, so Tab goes on from there.
    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Remove || _vm is null) return;

        var at = e.OldStartingIndex;
        Dispatcher.UIThread.Post(() =>
        {
            if (TopLevel.GetTopLevel(this)?.FocusManager is not { } focus) return;
            if (focus.GetFocusedElement() is InputElement { IsEffectivelyVisible: true }) return;

            List.UpdateLayout();
            var count = _vm.Items.Count;
            var target = Enumerable.Range(Math.Min(at, count), Math.Max(0, count - at))
                .Concat(Enumerable.Range(0, Math.Min(at, count)).Reverse())
                .Select(i => FocusTargets.First(List.ContainerFromIndex(i)))
                .FirstOrDefault(t => t is not null);
            (target ?? focus.FindFirstFocusableElement())?.Focus();
        }, DispatcherPriority.Loaded);
    }
}
