using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

public partial class SearchPalette : UserControl
{
    private SearchPaletteViewModel? _vm;

    public SearchPalette()
    {
        InitializeComponent();

        // The arrows, Enter and Escape belong to the palette, whatever the box would do with them.
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);

        // A press on a button that can't take the focus moves it to the window's root, and typing would go nowhere.
        AddHandler(Button.ClickEvent, (_, _) => Input.Focus());
    }

    /// <summary>Puts the caret in the box, with what it holds selected.</summary>
    public void FocusInput()
    {
        Input.Focus();
        Input.SelectAll();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_vm is not null) _vm.PropertyChanged -= OnViewModelChanged;
        _vm = DataContext as SearchPaletteViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnViewModelChanged;
        base.OnDataContextChanged(e);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null || e.KeyModifiers != KeyModifiers.None) return;

        switch (e.Key)
        {
            case Key.Down:
                _vm.MoveDownCommand.Execute(null);
                break;
            case Key.Up:
                _vm.MoveUpCommand.Execute(null);
                break;
            case Key.Enter when _vm.HasActiveFilter:
                _vm.CommitFilterCommand.Execute(null);
                break;
            case Key.Enter:
                _vm.OpenSelectedCommand.Execute(null);
                break;
            case Key.Escape:
                _vm.EscapeCommand.Execute(null);
                break;
            case Key.Back when _vm.HasActiveFilter && _vm.Query.Length == 0:
                _vm.CancelFilterEntryCommand.Execute(null);
                break;
            case Key.Back when _vm.HasScope && _vm.Query.Length == 0:
                _vm.ClearScopeCommand.Execute(null);
                break;
            case Key.Back when _vm.Filters.Count > 0 && _vm.Query.Length == 0:
                _vm.RemoveLastFilterCommand.Execute(null);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    // A long list scrolls: keep the selected row in view. The rows are laid out first, and before the next frame, so the
    // list never shows the selection out of view.
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // A new query can still select index 1 after the previous list was scrolled by hand.
        if (e.PropertyName == nameof(SearchPaletteViewModel.Query)) ResultsScroller.Offset = default;

        if (e.PropertyName == nameof(SearchPaletteViewModel.ActiveFilter) && _vm is not null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_vm is not null && Input.Text != _vm.Query)
                {
                    Input.SetCurrentValue(TextBox.TextProperty, _vm.Query);
                    Input.CaretIndex = _vm.Query.Length;
                }
            }, DispatcherPriority.Input);
        }

        if (e.PropertyName != nameof(SearchPaletteViewModel.SelectedIndex) || _vm is null) return;

        var index = _vm.SelectedIndex;
        BeforeFrame.Post(() =>
        {
            if (index < 0 || index != _vm?.SelectedIndex) return;

            var rows = this.FindControl<ItemsControl>("RowList")!;
            rows.UpdateLayout();
            rows.ContainerFromIndex(index)?.BringIntoView();
        });
    }
}
