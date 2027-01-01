using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// Keeps a page's scroll position on its view model, so coming back to the page (Back from a title) lands where the
/// viewer left it instead of at the top. The shell builds a new view each time a page is shown, except when the page
/// before it has the same kind of view (a title opened from another, Movies and Shows): that view gets the new page.
/// </summary>
internal sealed class ScrollMemory
{
    private readonly Control _view;
    private readonly ScrollViewer _scroller;
    private readonly bool _isRow;
    private bool _ready; // false until the saved position is back, so the layout's own scrolls are not saved

    /// <param name="isRow">The scroller is a row of cards on the page. It scrolls sideways and is remembered by its name.</param>
    public ScrollMemory(Control view, ScrollViewer scroller, bool isRow = false)
    {
        _view = view;
        _scroller = scroller;
        _isRow = isRow;
        view.AttachedToVisualTree += (_, _) => Restore();
        view.DataContextChanged += (_, _) =>
        {
            if (view.IsAttachedToVisualTree()) Restore();
        };
        view.DetachedFromVisualTree += (_, _) => _ready = false;
        scroller.ScrollChanged += (_, _) =>
        {
            if (!_ready || _view.DataContext is not PageViewModel page) return;

            if (_isRow) page.RowOffsets[_scroller.Name!] = _scroller.Offset.X;
            else page.ScrollOffset = _scroller.Offset.Y;
        };
    }

    private Vector Saved(PageViewModel page) =>
        !_isRow ? new Vector(0, page.ScrollOffset)
        : page.RowOffsets.TryGetValue(_scroller.Name!, out var x) ? new Vector(x, 0) : default;

    // The rows are laid out first, then the offset can be set. Before the page's first frame, or it is seen at the top first.
    private void Restore()
    {
        _ready = false;
        BeforeFrame.Post(() =>
        {
            if (_view.DataContext is PageViewModel page && Saved(page) != _scroller.Offset)
            {
                _view.UpdateLayout();
                _scroller.Offset = Saved(page);
            }

            _ready = true;
        });
    }
}
