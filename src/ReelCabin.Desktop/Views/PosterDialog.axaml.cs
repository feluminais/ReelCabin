using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;
using SkiaSharp;

namespace ReelCabin.Desktop.Views;

/// <summary>
/// "Change poster": the posters to choose from, the Upload menu, and the way back to the default. A picture pasted
/// (any of Windows' paste commands) or dropped anywhere on the dialog is used, menu open or not. Escape, Backspace or a
/// click beside the menu closes it.
/// </summary>
public partial class PosterDialog : Window
{
    public PosterDialog()
    {
        InitializeComponent();
        DialogFrame.Apply(this, Title ?? "ReelCabin");
    }

    public PosterDialog(PosterPickerViewModel picker)
        : this()
    {
        DataContext = picker;
        if (Posters.Layout is UniformGridLayout layout)
        {
            layout.Bind(UniformGridLayout.MinItemWidthProperty, this.GetResourceObservable("PosterCellWidth"));
            layout.Bind(UniformGridLayout.MinItemHeightProperty, this.GetResourceObservable("PosterCellHeight"));
        }

        // As on the grid: a poster scrolled out of the repeater stops loading.
        Posters.ElementClearing += (_, e) => (e.Element as PosterHost)?.Park();
        Posters.ElementPrepared += (_, e) => (e.Element as PosterHost)?.Unpark();

        // Tunnelling, so Escape closes the menu before the Cancel button sees it and closes the dialog.
        AddHandler(KeyDownEvent, (_, e) => OnKey(picker, e), RoutingStrategies.Tunnel);

        // Paste also comes as a window message: the Paste key and paste buttons of some keyboards and mice
        // (WM_APPCOMMAND), and tools that send WM_PASTE, such as voice and accessibility tools.
        Win32Properties.CustomWndProcHookCallback pasteMessages = (_, msg, _, lParam, ref handled) =>
        {
            if (!IsPasteMessage(msg, lParam)) return IntPtr.Zero;

            Dispatcher.UIThread.Post(() => Paste(picker));
            handled = true;
            return msg == WmAppCommand ? 1 : IntPtr.Zero; // an app command answers TRUE when it was used
        };
        Win32Properties.AddWndProcHookCallback(this, pasteMessages);

        UploadBackdrop.PointerPressed += (_, e) =>
        {
            if (!ReferenceEquals(e.Source, UploadBackdrop)) return;

            picker.CloseUpload();
            e.Handled = true;
        };
        Root.AddHandler(DragDrop.DragOverEvent, (_, e) =>
            e.DragEffects = PictureInput.MayHold(e.DataTransfer) && !picker.IsBusy ? DragDropEffects.Copy : DragDropEffects.None);
        Root.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (!PictureInput.MayHold(e.DataTransfer)) return;

            // The drop's data is read before the handler returns. The picture is then made into a PNG off this thread.
            var dropped = PictureInput.FromDropAsync(e.DataTransfer);
            _ = picker.DropAsync(() => dropped, PlaceAsync);
            e.Handled = true;
        });

        // The menu takes focus while open and gives it back to what had it. Focus() with no arguments draws no focus cue.
        IInputElement? opener = null;
        PropertyChangedEventHandler moveFocus = (_, e) =>
        {
            if (e.PropertyName != nameof(PosterPickerViewModel.IsUploadOpen)) return;

            if (picker.IsUploadOpen)
            {
                opener = FocusManager?.GetFocusedElement();
                Dispatcher.UIThread.Post(() => FileButton.Focus());
                return;
            }

            var back = opener is Control { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true } control
                ? control
                : UploadButton;
            opener = null;
            Dispatcher.UIThread.Post(() => back.Focus());
        };
        picker.PropertyChanged += moveFocus;

        picker.CloseRequested += Close;
        Closed += (_, _) =>
        {
            Win32Properties.RemoveWndProcHookCallback(this, pasteMessages);
            picker.PropertyChanged -= moveFocus;
            picker.CloseRequested -= Close;
            picker.Close(); // closed from the title strip: stop looking for posters
        };
        Opened += (_, _) =>
        {
            CancelButton.Focus();
            _ = picker.LoadAsync();
        };
    }

    // The photo editor, as for a picked file: the poster it makes, or null when cancelled.
    private async Task<byte[]?> PlaceAsync(SKBitmap photo)
    {
        var editor = new PhotoEditorViewModel(photo);
        if (!await new PhotoEditorDialog(editor).ShowDialog<bool>(this)) return null;

        return await Task.Run(editor.ToPng);
    }

    private const uint WmPaste = 0x0302;
    private const uint WmAppCommand = 0x0319;
    private const int AppCommandPaste = 38;

    /// <summary>The window message is a paste command: WM_PASTE, or WM_APPCOMMAND with APPCOMMAND_PASTE.</summary>
    public static bool IsPasteMessage(uint msg, IntPtr lParam) =>
        msg == WmPaste || (msg == WmAppCommand && ((int)((long)lParam >> 16) & 0x0FFF) == AppCommandPaste);

    private void Paste(PosterPickerViewModel picker)
    {
        if (Clipboard is { } clipboard) _ = picker.PasteAsync(() => PictureInput.FromClipboardAsync(clipboard), PlaceAsync);
    }

    private void OnKey(PosterPickerViewModel picker, KeyEventArgs e)
    {
        // The system's paste keys: Ctrl+V and Shift+Insert on Windows.
        var paste = Avalonia.Application.Current?.PlatformSettings?.HotkeyConfiguration.Paste ?? [new KeyGesture(Key.V, KeyModifiers.Control)];
        if (paste.Any(g => g.Matches(e)))
        {
            Paste(picker);
            e.Handled = true;
        }
        else if (picker.IsUploadOpen && e.KeyModifiers == KeyModifiers.None && e.Key is Key.Escape or Key.Back)
        {
            picker.CloseUpload();
            e.Handled = true;
        }
    }
}
