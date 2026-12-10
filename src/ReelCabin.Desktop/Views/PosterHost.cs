using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>
/// Base of the views that show a <see cref="PosterItemViewModel"/>. An item looks for its poster only while its view is
/// shown: attached to a window, visible, and not parked in a panel's recycle pool. A panel that recycles views may keep
/// them in the tree (an <c>ItemsRepeater</c> pool, a hidden container), so leaving the tree is not the only signal.
/// The grid calls <see cref="Park"/>, <see cref="Unpark"/> and <see cref="SetOffScreen"/>.
/// <para>The right-click menu (also the Menu key and Shift+F10) is the item's, built each time it opens.</para>
/// </summary>
public abstract class PosterHost : UserControl
{
    private PosterItemViewModel? _watching;
    private bool _attached;
    private bool _parked;
    private bool _offScreen;

    protected PosterHost()
    {
        PropertyChanged += (_, e) =>
        {
            if (e.Property.Name == nameof(IsEffectivelyVisible)) Update();
        };

        var menu = new ContextMenu();
        ContextMenu = menu;
        // Tunnel, so the entries are in place before the menu opens. With none, nothing opens.
        AddHandler(ContextRequestedEvent, (_, e) =>
        {
            if (e.Handled) return;

            var entries = (DataContext as PosterItemViewModel)?.MenuEntries() ?? [];
            menu.ItemsSource = MenuViews.Items(entries);
            if (entries.Count == 0) e.Handled = true;
        }, RoutingStrategies.Tunnel);

        // Avalonia opens a menu for the Menu key. Shift+F10 is Windows' other way to ask, unless the platform's own list
        // of menu keys has it already.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || e.Key != Key.F10 || e.KeyModifiers != KeyModifiers.Shift || e.Source is not Control focused) return;
            if (Application.Current?.PlatformSettings?.HotkeyConfiguration.OpenContextMenu.Any(g => g.Matches(e)) == true) return;

            var request = new ContextRequestedEventArgs();
            focused.RaiseEvent(request);
            e.Handled = request.Handled;
        });
    }

    /// <summary>A copy that follows a drag: it shows the item's poster as found, and looks for none.</summary>
    public bool IsCopy { get; set; }

    private bool Shown => !IsCopy && _attached && !_parked && !_offScreen && IsEffectivelyVisible;

    /// <summary>The panel parked this view for reuse: cancel the poster request and let go of the bitmap.</summary>
    public void Park() => Set(ref _parked, true);

    /// <summary>The panel is showing this view again, for the card it now has.</summary>
    public void Unpark() => Set(ref _parked, false);

    /// <summary>
    /// The view is built but outside the scroll viewport (a panel may keep a view it realized earlier, such as the
    /// first one, until its position is recycled): same effect as <see cref="Park"/>.
    /// </summary>
    public void SetOffScreen(bool offScreen) => Set(ref _offScreen, offScreen);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        Update();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        Update();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Update(); // a recycled view gets another card
    }

    private void Set(ref bool flag, bool value)
    {
        if (flag == value) return;

        flag = value;
        var hidden = _parked || _offScreen;
        foreach (var image in this.GetVisualDescendants().OfType<PosterImage>()) image.Suspended = hidden;
        Update();
    }

    private void Update()
    {
        var item = Shown ? DataContext as PosterItemViewModel : null;
        if (ReferenceEquals(_watching, item)) return;

        _watching?.CancelPoster();
        _watching = item;
        item?.RequestPoster();
    }
}
