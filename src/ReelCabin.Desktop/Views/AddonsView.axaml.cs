using Avalonia;
using Avalonia.Controls;
using ReelCabin.Desktop.Controls;

namespace ReelCabin.Desktop.Views;

public partial class AddonsView : UserControl
{
    private const double NarrowWidth = 520;

    public AddonsView()
    {
        InitializeComponent();
        _ = new ScrollMemory(this, Scroller);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Classes.Set("narrow", availableSize.Width < NarrowWidth);
        return base.MeasureOverride(availableSize);
    }
}
