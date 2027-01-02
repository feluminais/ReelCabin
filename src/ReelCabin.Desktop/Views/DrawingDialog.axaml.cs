using Avalonia.Controls;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>"Choose drawing" and "Change picture": a click on one takes it.</summary>
public partial class DrawingDialog : Window
{
    public DrawingDialog()
    {
        InitializeComponent();
    }

    public DrawingDialog(DrawingPickerViewModel picker)
        : this()
    {
        DataContext = picker;
        DialogFrame.Apply(this, picker.Title);
        picker.CloseRequested += Close;
        Closed += (_, _) =>
        {
            picker.CloseRequested -= Close;
            picker.Closed();
        };
        Opened += (_, _) =>
        {
            CancelButton.Focus();
            _ = picker.OpenedAsync();
        };
    }
}
