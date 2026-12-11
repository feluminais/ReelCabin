using Avalonia.Controls;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>A folder's own colour: a field of one hue, a strip of hues, and the colour's code to type or copy.</summary>
public partial class ColorPickerView : UserControl
{
    public ColorPickerView()
    {
        InitializeComponent();
        foreach (var surface in new ColorSurface[] { Field, Strip })
        {
            surface.Picked += (hue, saturation, brightness) => (DataContext as CollectionLookEditor)?.PickCustom(hue, saturation, brightness);
            surface.Settled += () => (DataContext as CollectionLookEditor)?.Settle();
        }
    }
}
