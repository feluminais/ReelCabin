using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using ReelCabin.Core.Addons;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Players;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop;

/// <summary>
/// The system dialogs the pages need: folder, program, addon and picture pickers, yes or no questions (including the delete confirmation and "did you finish?"), the dialogs of a card's menu, and the default browser.
/// The main window sets <see cref="Owner"/> once it exists. Until then (and in tests) every dialog answers "no".
/// </summary>
public sealed class Dialogs
{
    private static readonly FilePickerFileType Programs = new("Programs") { Patterns = ["*.exe"] };
    private static readonly FilePickerFileType Addons = new("Addons") { Patterns = ["*" + AddonPackage.Extension] };
    private static readonly FilePickerFileType Pictures = new("Pictures") { Patterns = ["*.jpg", "*.jpeg", "*.png", "*.webp", "*.bmp"] };
    private static readonly FilePickerFileType TextFiles = new("Text files") { Patterns = ["*.txt"] };

    // The dialog a file picker opens over, while one is open.
    private Window? _front;


    public Window? Owner { get; set; }

    /// <summary>The folder the user picked, or null when they cancelled.</summary>
    /// <param name="title">The dialog title.</param>
    /// <param name="startIn">The folder the picker opens in, when it exists. Null leaves it to the system.</param>
    public async Task<string?> PickFolderAsync(string title, string? startIn = null)
    {
        if (Owner?.StorageProvider is not { } storage) return null;

        var start = !string.IsNullOrWhiteSpace(startIn) ? await storage.TryGetFolderFromPathAsync(startIn) : null;
        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
    }

    /// <summary>The program (an .exe) the user picked, or null when they cancelled.</summary>
    public Task<string?> PickProgramAsync() => PickFileAsync("Choose a player", Programs);

    /// <summary>The addon file the user picked, or null when they cancelled.</summary>
    public Task<string?> PickAddonAsync() => PickFileAsync("Choose an addon", Addons);

    private async Task<string?> PickFileAsync(string title, FilePickerFileType type)
    {
        if (Owner?.StorageProvider is not { } storage) return null;

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [type],
        });
        return files.Count == 0 ? null : files[0].TryGetLocalPath();
    }

    /// <summary>Asks <paramref name="question"/> with two buttons. True when the user pressed <paramref name="yes"/>.</summary>
    /// <param name="question">What to ask.</param>
    /// <param name="yes">The button that goes ahead.</param>
    /// <param name="danger">The answer can't easily be undone, so the button looks like the Remove it answers for.</param>
    /// <param name="detail">A muted line under the question that explains it, or null.</param>
    public async Task<bool> ConfirmAsync(string question, string yes, bool danger = false, string? detail = null)
    {
        if (ShownOwner() is not { } owner) return false;

        var dialog = new Window
        {
            Title = "ReelCabin",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var accept = new Button { Content = yes, Classes = { danger ? "danger" : "accent" }, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
        accept.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(24, 4, 24, 24),
            Spacing = 20,
            Children =
            {
                new TextBlock { Text = question, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { cancel, accept },
                },
            },
        };
        if (detail is not null)
        {
            ((StackPanel)dialog.Content).Children.Insert(1,
                new TextBlock { Text = detail, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "muted" }, Margin = new Thickness(0, -12, 0, 0) });
        }

        DialogFrame.Apply(dialog, "ReelCabin");
        return await dialog.ShowDialog<bool>(owner);
    }

    /// <summary>Asks on window close while sharing is on, offering Hide to tray, Quit, or Cancel, and "Don't ask again".</summary>
    public async Task<Sharing.CloseAnswer> AskQuitOrTrayAsync(string question)
    {
        if (ShownOwner() is not { } owner) return new(Sharing.QuitAction.Cancel);

        var dialog = new Window
        {
            Title = "ReelCabin",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var tray = new Button { Content = "Hide to tray", Classes = { "accent" }, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true };
        var quit = new Button { Content = "Quit", MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
        var dontAsk = new CheckBox { Content = "Don't ask again", Margin = new Thickness(0, -8, 0, 0) };
        tray.Click += (_, _) => dialog.Close(new Sharing.CloseAnswer(Sharing.QuitAction.HideToTray, dontAsk.IsChecked == true));
        quit.Click += (_, _) => dialog.Close(new Sharing.CloseAnswer(Sharing.QuitAction.Quit, dontAsk.IsChecked == true));
        cancel.Click += (_, _) => dialog.Close(new Sharing.CloseAnswer(Sharing.QuitAction.Cancel));
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(24, 4, 24, 24),
            Spacing = 20,
            Children =
            {
                new TextBlock { Text = question, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                dontAsk,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { cancel, quit, tray },
                },
            },
        };

        DialogFrame.Apply(dialog, "ReelCabin");
        // The title bar's close button answers null.
        return await dialog.ShowDialog<Sharing.CloseAnswer?>(owner) ?? new(Sharing.QuitAction.Cancel);
    }

    /// <summary>Asks a question with Yes, No and "Don't ask again".</summary>
    /// <param name="question">What to ask.</param>
    /// <param name="detail">A muted line under it.</param>
    public async Task<AskedAnswer> AskAsync(string question, string detail)
    {
        if (ShownOwner() is not { } owner) return new(false);

        var dialog = new Window
        {
            Title = "ReelCabin",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var yes = new Button { Content = "Yes", Classes = { "accent" }, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true };
        var no = new Button { Content = "No", MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
        var dontAsk = new CheckBox { Content = "Don't ask again", Margin = new Thickness(0, -8, 0, 0) };
        yes.Click += (_, _) => dialog.Close(new AskedAnswer(true, dontAsk.IsChecked == true));
        no.Click += (_, _) => dialog.Close(new AskedAnswer(false));
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(24, 4, 24, 24),
            Spacing = 20,
            Children =
            {
                new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = question, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                        new TextBlock { Text = detail, Classes = { "muted" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    },
                },
                dontAsk,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { no, yes },
                },
            },
        };

        DialogFrame.Apply(dialog, "ReelCabin");
        // The title bar's close button answers null.
        return await dialog.ShowDialog<AskedAnswer?>(owner) ?? new(false);
    }

    /// <summary>
    /// Asked on exit while a file plays: true for "Close it", false for "Leave it playing" (also Enter, Escape, and
    /// no window).
    /// </summary>
    public async Task<bool> AskClosePlayerAsync(string player)
    {
        if (ShownOwner() is not { } owner) return false;

        var dialog = new Window
        {
            Title = "ReelCabin",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var leave = new Button { Content = "Leave it playing", Classes = { "accent" }, MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true, IsCancel = true };
        var close = new Button { Content = "Close it", MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center };
        leave.Click += (_, _) => dialog.Close(false);
        close.Click += (_, _) => dialog.Close(true);
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(24, 4, 24, 24),
            Spacing = 20,
            Children =
            {
                new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = $"Close {player} too?", TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                        new TextBlock
                        {
                            Text = "If it keeps playing, its position isn't saved.",
                            Classes = { "muted" },
                            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                        },
                    },
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { close, leave },
                },
            },
        };

        DialogFrame.Apply(dialog, "ReelCabin");
        return await dialog.ShowDialog<bool>(owner);
    }

    /// <summary>Asks for a name. Null when cancelled (or no window).</summary>
    public async Task<string?> AskNameAsync(NamePrompt prompt)
    {
        if (ShownOwner() is not { } owner) return null;

        return await new NameDialog(prompt).ShowDialog<string?>(owner);
    }

    /// <summary>"Rate": the stars and the number in a popup, which closes by itself.</summary>
    public void Rate(MyRatingViewModel rating)
    {
        if (ShownOwner() is { Content: Control page } owner) RatePopup.Show(owner, page, rating);
    }

    /// <summary>Shows "Change poster". Finishes when it has closed.</summary>
    public async Task ChoosePosterAsync(PosterPickerViewModel picker)
    {
        if (ShownOwner() is not { } owner) return;

        await ShowInFrontAsync(new PosterDialog(picker), owner);
    }

    // A file picker the dialog asks for opens over it.
    private async Task ShowInFrontAsync(Window dialog, Window owner)
    {
        _front = dialog;
        try
        {
            await dialog.ShowDialog(owner);
        }
        finally
        {
            _front = null;
        }
    }

    /// <summary>Shows a poster as large as the screen allows. Finishes when it has closed.</summary>
    public async Task ViewPosterAsync(PosterPicture poster)
    {
        if (ShownOwner() is not { } owner) return;

        var screen = owner.Screens.ScreenFromWindow(owner);
        await ShowInFrontAsync(new PosterViewerDialog(poster, screen is null ? owner.ClientSize : screen.WorkingArea.Size.ToSize(screen.Scaling)), owner);
    }

    /// <summary>Where the user chose to save a picture, or null when they cancelled.</summary>
    public async Task<string?> PickSavePictureAsync(string suggestedFileName)
    {
        if ((_front ?? ShownOwner()) is not { StorageProvider: { } storage }) return null;

        var extension = Path.GetExtension(suggestedFileName);
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save poster",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = extension.TrimStart('.'),
            FileTypeChoices = [new("Picture") { Patterns = ["*" + extension] }],
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    /// <summary>Shows "Choose poster from collection". Finishes when it has closed.</summary>
    public async Task ChooseCollectionPosterAsync(CollectionPosterPickerViewModel picker)
    {
        if (ShownOwner() is { } owner) await new CollectionPosterDialog(picker).ShowDialog(owner);
    }

    /// <summary>Shows "Choose drawing", or "Change picture". Finishes when it has closed.</summary>
    public async Task ChooseDrawingAsync(DrawingPickerViewModel picker)
    {
        if (ShownOwner() is { } owner) await ShowInFrontAsync(new DrawingDialog(picker), owner);
    }

    /// <summary>Asks what a folder holds that is being added. Null when cancelled.</summary>
    public async Task<FolderContents?> AskFolderKindAsync(string path) =>
        ShownOwner() is { } owner ? await new FolderKindDialog(path).ShowDialog<FolderContents?>(owner) : null;

    /// <summary>Asks which videos are no movies or shows and where to put them. Null when cancelled.</summary>
    public async Task<SetAsideAnswer?> AskSetAsideAsync(SetAsideViewModel question) =>
        ShownOwner() is { } owner ? await new SetAsideDialog { DataContext = question }.ShowDialog<SetAsideAnswer?>(owner) : null;

    /// <summary>Shows "Folder colour". True when the user pressed Save.</summary>
    public async Task<bool> EditCollectionLookAsync(CollectionLookViewModel look) =>
        ShownOwner() is { } owner && await new CollectionLookDialog(look).ShowDialog<bool>(owner);

    /// <summary>The "Fix match" window. What it was answered with, or null.</summary>
    public async Task<MatchAnswer?> ChooseMatchAsync(Func<Action<MatchAnswer?>, FixMatchPickerViewModel> search)
    {
        if (ShownOwner() is not { } owner) return null;

        return await new FixMatchDialog(search).ShowDialog<MatchAnswer?>(owner);
    }

    /// <summary>"Set episode" for one file. The episode and part picked, or null.</summary>
    public async Task<EpisodeAnswer?> ChooseEpisodeAsync(EpisodePickerViewModel picker)
    {
        if (ShownOwner() is not { } owner) return null;

        return await new EpisodeDialog(picker).ShowDialog<EpisodeAnswer?>(owner);
    }

    /// <summary>
    /// A picture the user picked and placed in the photo editor, as the PNG kept for a poster. Null when they
    /// cancelled either.
    /// </summary>
    /// <param name="title">The file picker's title.</param>
    /// <exception cref="InvalidDataException">The file is no picture.</exception>
    public async Task<byte[]?> PickImageAsync(string title = "Choose a poster")
    {
        if ((_front ?? ShownOwner()) is not { } owner || await PickPictureFileAsync(owner, title) is not { } path) return null;

        using var photo = await Task.Run(() => PosterImport.Load(path));
        var editor = new PhotoEditorViewModel(photo);
        if (!await new PhotoEditorDialog(editor).ShowDialog<bool>(owner)) return null;

        return await Task.Run(editor.ToPng);
    }

    /// <summary>The path of a picture on this PC. Null when none was picked.</summary>
    /// <exception cref="InvalidDataException">The file is no picture.</exception>
    public async Task<string?> PickPictureAsync()
    {
        if ((_front ?? ShownOwner()) is not { } owner || await PickPictureFileAsync(owner, "Choose a picture") is not { } path) return null;

        await Task.Run(() => PosterImport.Load(path).Dispose());
        return path;
    }

    private static async Task<string?> PickPictureFileAsync(Window owner, string title)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [Pictures],
        });
        if (files.Count == 0) return null;

        return files[0].TryGetLocalPath() ?? throw new InvalidDataException("Pick a picture saved on this PC.");
    }

    /// <summary>Says something. Finishes when the user has closed it.</summary>
    public async Task ShowMessageAsync(string message)
    {
        if (ShownOwner() is not { } owner) return;

        var dialog = new Window
        {
            Title = "ReelCabin",
            Width = 480,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var close = new Button { Content = "OK", MinWidth = 88, HorizontalContentAlignment = HorizontalAlignment.Center, Classes = { "accent" }, IsDefault = true, IsCancel = true };
        close.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(24, 4, 24, 24),
            Spacing = 20,
            Children =
            {
                // Many files can stay behind: the text scrolls inside its own box.
                new ScrollViewer
                {
                    MaxHeight = 320,
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                    Content = new SelectableTextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsTabStop = false },
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { close },
                },
            },
        };
        dialog.Opened += (_, _) => close.Focus();

        DialogFrame.Apply(dialog, "ReelCabin");
        await dialog.ShowDialog(owner);
    }

    /// <summary>Lists the files that would go to the Recycle Bin. True when the user pressed Delete.</summary>
    public async Task<bool> ConfirmDeleteAsync(DeletePreview preview)
    {
        if (ShownOwner() is not { } owner) return false;

        return await new ConfirmDeleteDialog(preview).ShowDialog<bool>(owner);
    }

    public async Task<UnmatchedChoice?> ConfirmUnmatchedAsync(ReviewItem item, int count)
    {
        if (ShownOwner() is not { } owner) return null;
        return await new ConfirmUnmatchedDialog(item, count).ShowDialog<UnmatchedChoice?>(owner);
    }

    /// <summary>Shows what a folder match would do. What the user chose to apply, or null.</summary>
    public async Task<FolderMatchProposal?> ConfirmFolderMatchAsync(FolderMatchProposal proposal)
    {
        if (ShownOwner() is not { } owner) return null;

        return await new ConfirmFolderMatchDialog(proposal).ShowDialog<FolderMatchProposal?>(owner);
    }

    /// <summary>Shows what "Check episodes" found. The model with the viewer's ticks once they chose to apply, or null.</summary>
    public async Task<ConfirmEpisodeRepairViewModel?> ConfirmEpisodeRepairAsync(ConfirmEpisodeRepairViewModel model)
    {
        if (ShownOwner() is not { } owner) return null;

        return await new ConfirmEpisodeRepairDialog(model).ShowDialog<ConfirmEpisodeRepairViewModel?>(owner);
    }

    /// <summary>"Did you finish ...?": true for Yes, false for No, null when the user closed it without answering.</summary>
    public async Task<bool?> AskFinishedAsync(string title)
    {
        if (ShownOwner() is not { } owner) return null;

        return await new FinishedPromptDialog(title).ShowDialog<bool?>(owner);
    }

    public async Task<TrackStart?> ChooseTracksAsync(IReadOnlyList<PlayerInfo> players, string? preferredPlayer, PlaybackTracks defaults)
    {
        if (players.Count == 0 || ShownOwner() is not { } owner) return null;

        return await new TrackPreferencesDialog(players, preferredPlayer, defaults).ShowDialog<TrackStart?>(owner);
    }

    public async Task<TitleTracksDialogResult?> EditTitleTracksAsync(TitleTracksViewModel model)
    {
        if (ShownOwner() is not { } owner) return null;

        return await new TitleTracksDialog(model).ShowDialog<TitleTracksDialogResult?>(owner);
    }

    public async Task ShowMediaInfoAsync(MediaInfoViewModel model)
    {
        if (ShownOwner() is not { } owner) return;

        await new MediaInfoDialog(model).ShowDialog(owner);
    }

    /// <summary>Where the user chose to save a text file, or null when they cancelled.</summary>
    public async Task<string?> PickSaveTextFileAsync(string title, string suggestedFileName)
    {
        if ((_front ?? ShownOwner()) is not { StorageProvider: { } storage }) return null;

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedFileName,
            DefaultExtension = "txt",
            FileTypeChoices = [TextFiles],
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    /// <summary>Shows a Sharing page panel. Finishes when it has closed.</summary>
    public async Task ShowSharingPanelAsync(SharingPanel panel)
    {
        if (ShownOwner() is not { } owner) return;

        var dialog = new SharingDialog(panel);
        _front = dialog;
        try
        {
            await dialog.ShowDialog(owner);
        }
        finally
        {
            _front = null;
        }
    }

    /// <summary>The Connect screen, over the shell. Finishes when it has closed. Success restarts the app.</summary>
    public async Task ShowConnectAsync(ConnectViewModel connect)
    {
        if (ShownOwner() is not { } owner) return;

        await new ConnectDialog(connect).ShowDialog(owner);
    }

    /// <summary>Puts text on the clipboard.</summary>
    public async Task CopyAsync(string text)
    {
        if (Owner?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
    }

    // The window may be hidden in the tray or never have opened, and a dialog can't open over a hidden owner.
    private Window? ShownOwner()
    {
        if (Owner is { IsVisible: false } hidden) hidden.Show();
        // A question that comes up while the guide is in use opens over it.
        return Owner?.OwnedWindows.OfType<GuideWindow>().FirstOrDefault(guide => guide is { IsVisible: true, IsActive: true })
            ?? Owner;
    }

    /// <summary>Opens a web address in the default browser. Only https addresses.</summary>
    public void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;

        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }
}
