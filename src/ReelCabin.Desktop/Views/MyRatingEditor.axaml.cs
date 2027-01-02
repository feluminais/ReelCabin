using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>A rating as stars, a number field and Clear. The number field follows the stars pointed at, unless it is being typed in.</summary>
public partial class MyRatingEditor : UserControl
{
    private MyRatingViewModel? _rating;

    public MyRatingEditor()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Follow(DataContext as MyRatingViewModel);
        Strip.Picked += value => _ = _rating?.RateAsync(value);
        Strip.PropertyChanged += (_, e) =>
        {
            if (e.Property == RatingStrip.PreviewProperty && !Number.IsFocused) ShowNumber();
        };
        Number.LostFocus += (_, _) => Take();
        Number.KeyDown += OnNumberKeyDown;
    }

    /// <summary>Puts the keyboard on the stars.</summary>
    internal void TakeFocus() => Strip.Focus();

    private void Follow(MyRatingViewModel? rating)
    {
        if (_rating is not null) _rating.PropertyChanged -= OnRatingChanged;
        _rating = rating;
        if (rating is not null) rating.PropertyChanged += OnRatingChanged;
        ShowNumber();
    }

    private void OnRatingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MyRatingViewModel.Text)) ShowNumber();
    }

    private void ShowNumber() => Number.Text = Strip.Preview?.ToString(CultureInfo.InvariantCulture) ?? _rating?.Text ?? "";

    private void Take()
    {
        if (_rating is { } rating && Number.Text != rating.Text) rating.Text = Number.Text ?? "";
    }

    private void OnNumberKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Take();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && Number.Text != (_rating?.Text ?? ""))
        {
            ShowNumber();
            e.Handled = true;
        }
    }
}
