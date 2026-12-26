using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// The player's row: one group at the left, one at the right. When both don't fit, controls leave one at a time in the order that
/// <see cref="OrderProperty"/> gives them. It measures them, because names and times differ in length.
/// </summary>
public sealed class RowPanel : Panel
{
    /// <summary>When it leaves: 1 first. 0 always stays. The same number leaves together.</summary>
    public static readonly AttachedProperty<int> OrderProperty = AvaloniaProperty.RegisterAttached<RowPanel, Control, int>("Order");

    /// <summary>It belongs to the group at the right.</summary>
    public static readonly AttachedProperty<bool> RightProperty = AvaloniaProperty.RegisterAttached<RowPanel, Control, bool>("Right");

    /// <summary>It gets shorter when its turn comes, and stays.</summary>
    public static readonly AttachedProperty<bool> ShortensProperty = AvaloniaProperty.RegisterAttached<RowPanel, Control, bool>("Shortens");

    private const double GroupGap = 20;
    private const double Gap = 2;

    private readonly HashSet<Control> _dropped = [];
    private List<Control> _told = [];

    static RowPanel() => AffectsParentMeasure<RowPanel>(OrderProperty, RightProperty, ShortensProperty);

    public RowPanel() => ClipToBounds = false;

    /// <summary>Another set of controls has no room now. After the layout.</summary>
    public event Action? DroppedChanged;

    public static int GetOrder(Control control) => control.GetValue(OrderProperty);

    public static void SetOrder(Control control, int value) => control.SetValue(OrderProperty, value);

    public static bool GetRight(Control control) => control.GetValue(RightProperty);

    public static void SetRight(Control control, bool value) => control.SetValue(RightProperty, value);

    public static bool GetShortens(Control control) => control.GetValue(ShortensProperty);

    public static void SetShortens(Control control, bool value) => control.SetValue(ShortensProperty, value);

    /// <summary>It would show if there were room.</summary>
    public bool IsDropped(Control control) => _dropped.Contains(control);

    /// <summary>The controls in view, from left to right.</summary>
    public IEnumerable<Control> InView => Children.Where(c => c.IsVisible && !_dropped.Contains(c));

    protected override Size MeasureOverride(Size availableSize)
    {
        _dropped.Clear();
        var room = new Size(double.PositiveInfinity, availableSize.Height);
        foreach (var child in Children) child.Measure(room);

        foreach (var turn in Children.Where(c => c.IsVisible && GetOrder(c) > 0).GroupBy(GetOrder).OrderBy(g => g.Key))
        {
            if (WidthOf(right: false) + WidthOf(right: true) + GroupGap <= availableSize.Width) break;
            foreach (var child in turn)
            {
                if (GetShortens(child)) child.Measure(new Size(Math.Max(0, child.DesiredSize.Width - 1), availableSize.Height));
                else _dropped.Add(child);
            }
        }

        if (!_dropped.SetEquals(_told))
        {
            _told = [.. _dropped];
            Dispatcher.UIThread.Post(() => DroppedChanged?.Invoke(), DispatcherPriority.Render);
        }

        var height = Children.Count == 0 ? 0 : Children.Max(c => c.DesiredSize.Height);
        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : WidthOf(false) + WidthOf(true) + GroupGap, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var x = 0.0;
        foreach (var child in InView.Where(c => !GetRight(c))) x = Place(child, x);
        x = finalSize.Width - WidthOf(right: true);
        foreach (var child in InView.Where(GetRight)) x = Place(child, x);

        // Out of sight and out of reach, without a change that would ask for another layout.
        foreach (var child in _dropped) child.Arrange(new Rect(new Point(-100_000, 0), child.DesiredSize));
        return finalSize;

        double Place(Control child, double at)
        {
            child.Arrange(new Rect(at, 0, child.DesiredSize.Width, finalSize.Height));
            return at + child.DesiredSize.Width + (child.DesiredSize.Width > 0 ? Gap : 0);
        }
    }

    private double WidthOf(bool right)
    {
        var widths = InView.Where(c => GetRight(c) == right && c.DesiredSize.Width > 0).Select(c => c.DesiredSize.Width).ToList();
        return widths.Count == 0 ? 0 : widths.Sum() + (widths.Count - 1) * Gap;
    }
}
