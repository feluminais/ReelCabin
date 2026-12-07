using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>The Sharing page's modal panel. It shows the panel's step, and the focus starts on each step's first control.</summary>
public partial class SharingDialog : Window
{
    private readonly SharingPanel _panel;
    private PairingStep? _pairing;

    public SharingDialog()
        : this(new SharingPanel())
    {
    }

    public SharingDialog(SharingPanel panel)
    {
        InitializeComponent();
        DialogFrame.Apply(this, Title ?? "ReelCabin");
        _panel = panel;
        DataContext = panel;
        panel.CloseRequested += Close;
        panel.PropertyChanged += OnPanelChanged;
        Follow(panel.Step);
        Opened += (_, _) => FocusStep();
        // Only the owner's own close: the app quitting or the PC shutting down doesn't wait on a panel.
        Closing += (_, e) =>
        {
            if (e.CloseReason == WindowCloseReason.WindowClosing && !panel.MayClose()) e.Cancel = true;
        };
        Closed += (_, _) =>
        {
            panel.CloseRequested -= Close;
            panel.PropertyChanged -= OnPanelChanged;
            Follow(null);
        };
    }

    private void OnPanelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SharingPanel.Step)) return;

        Follow(_panel.Step);
        if (_panel.Step is not null) FocusStep();
    }

    private void Follow(object? step)
    {
        if (_pairing is not null) _pairing.PropertyChanged -= OnPairingChanged;
        _pairing = step as PairingStep;
        if (_pairing is not null) _pairing.PropertyChanged += OnPairingChanged;
        ApplySizing(step);
    }

    private void ApplySizing(object? step)
    {
        if (step is ActivityStep)
        {
            CanResize = true;
            SizeToContent = SizeToContent.Manual;
            MaxHeight = double.PositiveInfinity;
            MinWidth = 420;
            MinHeight = 320;
            Width = 720;
            Height = 560;
        }
        else
        {
            CanResize = false;
            SizeToContent = SizeToContent.Height;
            MaxHeight = 640;
            MinWidth = 0;
            MinHeight = 0;
            Width = 480;
            Height = double.NaN;
        }
    }

    // A code that ends or renews swaps the buttons. A focus left on one that went would be lost.
    private void OnPairingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PairingStep.CanRenew)) return;

        Dispatcher.UIThread.Post(() =>
        {
            UpdateLayout();
            if (FocusManager?.GetFocusedElement() is not InputElement { IsEffectivelyVisible: true } focused || ReferenceEquals(focused, Root))
                FocusStep();
        }, DispatcherPriority.Loaded);
    }

    private void OnRootPressed(object? sender, PointerPressedEventArgs e)
    {
        if (FocusManager?.GetFocusedElement() is TextBox) Root.Focus();
    }

    // The step's controls are built in the layout pass, so wait for it. Silent: no cue on code focus.
    private void FocusStep() => Dispatcher.UIThread.Post(() =>
    {
        UpdateLayout();
        this.GetVisualDescendants().OfType<InputElement>()
            .FirstOrDefault(c => c is { Focusable: true, IsTabStop: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true })
            ?.Focus();
    }, DispatcherPriority.Loaded);
}
