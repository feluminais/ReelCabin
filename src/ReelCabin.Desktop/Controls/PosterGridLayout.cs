using Avalonia;
using Avalonia.Layout;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// The rows of equal cells every poster grid is made of, with their exact height. <see cref="UniformGridLayout"/>
/// estimates it while cells are out of view: it counts a gap after the last cell of a row, so a column too few when the
/// cells fill the width, and drops a last row that is not full. A page then changes height as it scrolls, and its scroll
/// position with it.
/// </summary>
public sealed class PosterGridLayout : UniformGridLayout
{
    // Layout rounding can take a part of a pixel from a width made for a whole number of cells.
    private const double Rounding = 0.5;

    protected override Size MeasureOverride(VirtualizingLayoutContext context, Size availableSize)
    {
        if (context.ItemCount == 0 || double.IsInfinity(availableSize.Width)) return base.MeasureOverride(context, availableSize);

        var column = MinItemWidth + MinColumnSpacing;
        var columns = Math.Max(1, (int)((availableSize.Width + MinColumnSpacing + Rounding) / column));
        // Room for the gap after the last cell, which is less than another cell needs.
        var size = base.MeasureOverride(context, availableSize.WithWidth(columns * column + Rounding));
        if (MinItemHeight == 0) return size; // not set: the cells are as high as their content

        var rows = (context.ItemCount + columns - 1) / columns;
        return size.WithHeight(rows * (MinItemHeight + MinRowSpacing) - MinRowSpacing);
    }
}
