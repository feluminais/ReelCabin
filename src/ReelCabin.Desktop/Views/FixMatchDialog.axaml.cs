using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>
/// The "Fix match" window: closes with the answer, or null. The keys work as in the search palette: the arrows move the
/// selection while the caret stays in the box, Enter uses the selected title, and Escape clears the text first and then
/// closes.
/// </summary>
public partial class FixMatchDialog : Window
{
    private readonly FixMatchPickerViewModel? _picker;

    public FixMatchDialog()
    {
        InitializeComponent();
        DialogFrame.Apply(this, Title ?? "ReelCabin");
    }

    /// <param name="search">Makes the search, given what to call with the answer (null when cancelled).</param>
    public FixMatchDialog(Func<Action<MatchAnswer?>, FixMatchPickerViewModel> search)
        : this()
    {
        var picker = search(answer => Close(answer));
        _picker = picker;
        DataContext = picker;

        Input.AddHandler(KeyDownEvent, OnInputKeyDown, RoutingStrategies.Tunnel);
        RowList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            picker.Select(ChoiceOf(e.Source));
            Input.Focus(); // a press on a row, which takes no focus, left it on the window
        });
        RowList.DoubleTapped += (_, e) =>
        {
            if (ChoiceOf(e.Source) is null) return;

            e.Handled = true;
            picker.PickSelectedCommand.Execute(null);
        };
        Scroller.ScrollChanged += (_, _) => TellRowsInView();
        picker.PropertyChanged += OnPickerChanged;
        Closed += (_, _) =>
        {
            picker.PropertyChanged -= OnPickerChanged;
            picker.Stop(); // closed from the title strip
        };
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            Input.Focus();
            Input.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    private static MatchChoice? ChoiceOf(object? source) => (source as StyledElement)?.DataContext as MatchChoice;

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (_picker is null || e.KeyModifiers != KeyModifiers.None) return;

        switch (e.Key)
        {
            case Key.Down:
                _picker.MoveDownCommand.Execute(null);
                break;
            case Key.Up:
                _picker.MoveUpCommand.Execute(null);
                break;
            case Key.Enter:
                _picker.EnterCommand.Execute(null);
                break;
            case Key.Escape:
                _picker.EscapeCommand.Execute(null);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    // Escape outside the search box, which takes its own.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;

        e.Handled = true;
        Close(null);
    }

    // Before the next frame, so the list never shows new results scrolled down or the selection out of view.
    private void OnPickerChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FixMatchPickerViewModel.Results):
                BeforeFrame.Post(() =>
                {
                    Scroller.Offset = default;
                    RowList.UpdateLayout();
                    TellRowsInView();
                });
                break;
            case nameof(FixMatchPickerViewModel.Selected):
                BeforeFrame.Post(() =>
                {
                    if (_picker is not { SelectedIndex: >= 0 and var index }) return;

                    RowList.UpdateLayout();
                    RowList.ContainerFromIndex(index)?.BringIntoView();
                });
                break;
        }
    }

    private void TellRowsInView()
    {
        var (top, bottom) = (Scroller.Offset.Y, Scroller.Offset.Y + Scroller.Viewport.Height);
        var inView = Enumerable.Range(0, RowList.ItemCount)
            .Where(i => RowList.ContainerFromIndex(i) is { Bounds: { Height: > 0 } row } && row.Bottom > top && row.Top < bottom)
            .ToList();
        if (inView.Count > 0) _picker?.ShowRows(inView[0], inView[^1]);
    }
}
