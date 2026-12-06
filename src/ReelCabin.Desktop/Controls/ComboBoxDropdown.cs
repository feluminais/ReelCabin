using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// Keeps every <see cref="ComboBox"/> popup calm in height and contained within its host window so long lists never
/// spill far outside small windows.
/// </summary>
public static class ComboBoxDropdown
{
    public const double DefaultMaxDropDownHeight = 240;

    private static readonly ConditionalWeakTable<ComboBox, DropdownState> States = new();
    private static readonly ConditionalWeakTable<Control, object> WheelGuardedPopups = new();
    private static readonly HashSet<ComboBox> OpenBoxes = [];
    private static bool _forwardingWheel;
    private static bool _installed;

    /// <summary>Registers class handlers on <see cref="ComboBox"/> once for the lifetime of the app.</summary>
    public static void Install()
    {
        if (_installed) return;
        _installed = true;

        InputElement.PointerPressedEvent.AddClassHandler<TopLevel>(OnTopLevelPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.PointerWheelChangedEvent.AddClassHandler<TopLevel>(OnTopLevelPointerWheelChanged, RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.PointerPressedEvent.AddClassHandler<ComboBox>(OnPointerPressed, RoutingStrategies.Tunnel);
        InputElement.PointerPressedEvent.AddClassHandler<ComboBoxItem>(OnItemPointerPressed, RoutingStrategies.Tunnel);
        InputElement.PointerReleasedEvent.AddClassHandler<ComboBoxItem>(OnItemPointerReleased, RoutingStrategies.Tunnel);
        InputElement.KeyDownEvent.AddClassHandler<ComboBox>(OnKeyDown, RoutingStrategies.Tunnel);
        ComboBox.IsDropDownOpenProperty.Changed.AddClassHandler<ComboBox>(OnDropDownOpenChanged);
    }

    private static bool IsRightPress(PointerPressedEventArgs e)
        => e.GetCurrentPoint(null).Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed;

    private static void OnTopLevelPointerPressed(TopLevel topLevel, PointerPressedEventArgs e)
    {
        if (!IsRightPress(e) || OpenBoxes.Count == 0) return;

        var anyClosed = false;
        foreach (var open in OpenBoxes.ToArray())
        {
            if (!open.IsDropDownOpen)
            {
                OpenBoxes.Remove(open);
                continue;
            }
            open.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
            anyClosed = true;
        }
        if (anyClosed) e.Handled = true;
    }

    private static void OnTopLevelPointerWheelChanged(TopLevel topLevel, PointerWheelEventArgs e)
    {
        if (_forwardingWheel || OpenBoxes.Count == 0) return;

        var pos = e.GetPosition(topLevel);
        var insidePopup = false;

        if (topLevel is PopupRoot)
        {
            if (new Rect(topLevel.Bounds.Size).Contains(pos)) insidePopup = true;
        }
        else
        {
            foreach (var open in OpenBoxes.ToArray())
            {
                if (!open.IsDropDownOpen)
                {
                    OpenBoxes.Remove(open);
                    continue;
                }
                if (FindPopup(open)?.Child is not Control child || !child.IsEffectivelyVisible) continue;
                if (e.Source is Visual src && (src == child || child.IsVisualAncestorOf(src)))
                {
                    insidePopup = true;
                    break;
                }
                if (child.TranslatePoint(default, topLevel) is { } origin && new Rect(origin, child.Bounds.Size).Contains(pos))
                {
                    insidePopup = true;
                    break;
                }
            }
        }

        if (insidePopup) return;

        TopLevel? ownerTop = null;
        Point ownerPt = default;
        if (topLevel is PopupRoot)
        {
            foreach (var open in OpenBoxes)
            {
                if (!open.IsDropDownOpen) continue;
                ownerTop = TopLevel.GetTopLevel(open);
                if (ownerTop is not null)
                {
                    ownerPt = ownerTop.PointToClient(topLevel.PointToScreen(pos));
                    break;
                }
            }
        }
        else
        {
            ownerTop = topLevel;
            ownerPt = pos;
        }

        var anyClosed = false;
        foreach (var open in OpenBoxes.ToArray())
        {
            if (!open.IsDropDownOpen)
            {
                OpenBoxes.Remove(open);
                continue;
            }
            open.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
            anyClosed = true;
        }
        if (!anyClosed) return;

        e.Handled = true;
        if (ownerTop is null) return;

        Interactive? target = ownerTop.InputHitTest(ownerPt) is Interactive hit && hit.GetType().Name != "LightDismissOverlayLayer"
            ? hit
            : ownerTop.GetVisualsAt(ownerPt).OfType<Interactive>().FirstOrDefault(v => v.GetType().Name != "LightDismissOverlayLayer");
        if (target is null) return;

        _forwardingWheel = true;
        try
        {
            target.RaiseEvent(new PointerWheelEventArgs(
                target,
                e.Pointer,
                ownerTop,
                ownerPt,
                e.Timestamp,
                e.GetCurrentPoint(ownerTop).Properties,
                e.KeyModifiers,
                e.Delta));
        }
        finally
        {
            _forwardingWheel = false;
        }
    }

    private static void OnPointerPressed(ComboBox box, PointerPressedEventArgs e)
    {
        if (IsRightPress(e))
        {
            if (box.IsDropDownOpen) box.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
            e.Handled = true;
            return;
        }
        if (!box.IsDropDownOpen) Prepare(box);
    }

    private static void OnItemPointerPressed(ComboBoxItem item, PointerPressedEventArgs e)
    {
        if (!IsRightPress(e)) return;

        var closed = false;
        foreach (var open in OpenBoxes.ToArray())
        {
            if (!open.IsDropDownOpen) continue;
            open.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
            closed = true;
        }
        if (closed) e.Handled = true;
    }

    private static void OnItemPointerReleased(ComboBoxItem item, PointerReleasedEventArgs e)
    {
        if (e.GetCurrentPoint(null).Properties.PointerUpdateKind == PointerUpdateKind.RightButtonReleased)
            e.Handled = true;
    }

    private static void OnKeyDown(ComboBox box, KeyEventArgs e)
    {
        if (!box.IsDropDownOpen && e.Key is Key.Space or Key.F4 or Key.Down or Key.Up or Key.Enter)
            Prepare(box);
    }

    private static void OnDropDownOpenChanged(ComboBox box, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            OpenBoxes.Add(box);
            Prepare(box);
        }
        else
        {
            OpenBoxes.Remove(box);
            if (States.TryGetValue(box, out var state)) state.Restore(box);
        }
    }

    internal static void Prepare(ComboBox box)
    {
        var state = States.GetOrCreateValue(box);
        state.CaptureIfNeeded(box);

        var cap = Math.Min(state.OriginalMaxDropDownHeight, DefaultMaxDropDownHeight);
        var popup = FindPopup(box);
        if (popup?.Child is Control popupChild)
        {
            foreach (var sv in popupChild.GetVisualDescendants().OfType<ScrollViewer>())
                ScrollViewer.SetIsScrollChainingEnabled(sv, false);
            if (!WheelGuardedPopups.TryGetValue(popupChild, out _))
            {
                WheelGuardedPopups.Add(popupChild, new object());
                popupChild.AddHandler(InputElement.PointerWheelChangedEvent, (_, wheel) => wheel.Handled = true, RoutingStrategies.Bubble);
            }
        }
        var top = TopLevel.GetTopLevel(box);

        if (top is Window window && window.Bounds.Height > 0 && box.TranslatePoint(default, window) is { } pos)
        {
            if (window.Bounds.Height >= 400)
            {
                var spaceBelow = window.Bounds.Height - (pos.Y + box.Bounds.Height) - 20;
                var spaceAbove = pos.Y - 48;
                if (spaceBelow >= Math.Min(cap, 150) || spaceBelow >= spaceAbove)
                {
                    if (popup is not null) popup.Placement = PlacementMode.BottomEdgeAlignedLeft;
                    box.SetCurrentValue(ComboBox.MaxDropDownHeightProperty, Math.Clamp(Math.Floor(spaceBelow), 96, cap));
                }
                else
                {
                    if (popup is not null) popup.Placement = PlacementMode.TopEdgeAlignedLeft;
                    box.SetCurrentValue(ComboBox.MaxDropDownHeightProperty, Math.Clamp(Math.Floor(spaceAbove), 96, cap));
                }

                if (popup is not null)
                {
                    popup.PlacementConstraintAdjustment =
                        PopupPositionerConstraintAdjustment.FlipY |
                        PopupPositionerConstraintAdjustment.SlideX |
                        PopupPositionerConstraintAdjustment.ResizeY;
                }
            }
            else
            {
                if (popup is not null) popup.Placement = PlacementMode.BottomEdgeAlignedLeft;
                box.SetCurrentValue(ComboBox.MaxDropDownHeightProperty, Math.Min(cap, 200));
            }

            return;
        }

        if (popup is not null) popup.Placement = PlacementMode.BottomEdgeAlignedLeft;
        box.SetCurrentValue(ComboBox.MaxDropDownHeightProperty, Math.Min(cap, 220));
    }

    private static Popup? FindPopup(ComboBox box)
    {
        box.ApplyTemplate();
        return box.GetVisualDescendants().OfType<Popup>().FirstOrDefault(p => p.Name == "PART_Popup");
    }

    private sealed class DropdownState
    {
        private bool _captured;
        private bool _hadLocalValue;

        public double OriginalMaxDropDownHeight { get; private set; } = DefaultMaxDropDownHeight;

        public void CaptureIfNeeded(ComboBox box)
        {
            if (_captured) return;
            _captured = true;
            _hadLocalValue = box.IsSet(ComboBox.MaxDropDownHeightProperty);
            OriginalMaxDropDownHeight = box.MaxDropDownHeight;
        }

        public void Restore(ComboBox box)
        {
            if (!_captured) return;
            _captured = false;
            if (_hadLocalValue)
                box.SetCurrentValue(ComboBox.MaxDropDownHeightProperty, OriginalMaxDropDownHeight);
            else
                box.ClearValue(ComboBox.MaxDropDownHeightProperty);
        }
    }
}
