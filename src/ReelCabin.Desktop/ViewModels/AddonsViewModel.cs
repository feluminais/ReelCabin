using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Addons;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>One addon as the Addons page shows it. The row stays the same object while its addon changes, so focus on its buttons stays.</summary>
public sealed class AddonItem : ObservableObject
{
    private AddonInfo _addon;

    public AddonItem(AddonInfo addon) => _addon = addon;

    public string Id => _addon.Id;

    public string Name => _addon.Name;

    public string? Description => _addon.Description;

    /// <summary>"1.2.0 · 128.0 MB · Enabled".</summary>
    public string Summary => string.Join(" · ", new[]
    {
        _addon.Version,
        _addon.SizeBytes > 0 ? MediaInfoViewModel.FormatSize(_addon.SizeBytes) : "",
        _addon.State switch
        {
            AddonState.On => "Enabled",
            AddonState.Starting => "Starting…",
            AddonState.Off => "Disabled",
            _ => "",
        },
    }.Where(part => part.Length > 0));

    /// <summary>Why it doesn't run, or null.</summary>
    public string? Problem => _addon.State == AddonState.Failed ? ProblemOf(_addon.Problem) : null;

    public bool IsAllowed => _addon.Allowed;

    public string Version => _addon.Version;

    /// <summary>It runs, or is about to, so the button turns it off.</summary>
    public bool IsOn => _addon.State is AddonState.On or AddonState.Starting;

    public string ToggleLabel => IsOn ? "Disable" : "Enable";

    /// <summary>Another package or another ReelCabin is needed, so there is nothing to turn on.</summary>
    public bool CanToggle => _addon.Problem is AddonProblem.None or AddonProblem.Crashed;

    internal void Refresh(AddonInfo addon)
    {
        if (addon == _addon) return;

        _addon = addon;
        OnPropertyChanged(string.Empty);
    }

    internal static string ProblemOf(AddonProblem problem) => problem switch
    {
        AddonProblem.NeedsNewerApp => "Needs a newer version of ReelCabin.",
        AddonProblem.TooOld => "Made for an older version of ReelCabin. Get a newer version of the addon.",
        AddonProblem.Duplicate => "Another file holds the same addon. Remove one of them.",
        AddonProblem.Crashed => "Stopped working. Choose Enable to start it again.",
        _ => "The file is damaged or isn't an addon.",
    };
}

/// <summary>
/// Addons: the modules in the addons folder, and add, enable, disable and remove. An addon has every right the app has,
/// so its first start asks, whether its file came through the page or was put in the folder by hand. Commands never
/// throw: a refusal or a failure shows as <see cref="Message"/>.
/// </summary>
public sealed partial class AddonsViewModel : PageViewModel
{
    private const string Trust = "It gets full access to this PC. Only use addons from people you trust.";

    private readonly AddonManager _addons;
    private readonly ActivityHub _hub;
    private readonly Func<Task<string?>> _pickFile;
    private readonly Func<ConfirmPrompt, bool, Task<bool>> _confirm;
    private readonly Action<string> _openFolder;
    private int _queued;

    /// <param name="pickFile">Asks for a package. Null when it was cancelled.</param>
    /// <param name="confirm">Asks a question. The flag marks an answer that can't be taken back.</param>
    /// <param name="openFolder">Shows a folder in File Explorer.</param>
    public AddonsViewModel(
        AddonManager addons, ActivityHub hub, Func<Task<string?>> pickFile, Func<ConfirmPrompt, bool, Task<bool>> confirm, Action<string> openFolder)
        : base("Addons")
    {
        _addons = addons;
        _hub = hub;
        _pickFile = pickFile;
        _confirm = confirm;
        _openFolder = openFolder;
        addons.Changed += QueueShow;
        Show();
    }

    public ObservableCollection<AddonItem> Addons { get; } = [];

    /// <summary>Why the last action did nothing. Null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    public bool ShowEmpty => Addons.Count == 0;

    // The list lives in memory and tells of its own changes, so a library change means nothing to it.
    public override bool RefreshesWhileHidden => false;

    public override void Opened()
    {
        Message = null;
        Show();
    }

    // The manager tells from any thread. One post shows however many changes came before it ran.
    private void QueueShow()
    {
        if (Interlocked.Exchange(ref _queued, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Volatile.Write(ref _queued, 0);
            Show();
        });
    }

    private void Show()
    {
        var shown = Addons.ToDictionary(item => item.Id);
        var items = _addons.All.Select(addon =>
        {
            if (!shown.TryGetValue(addon.Id, out var item)) return new AddonItem(addon);

            item.Refresh(addon);
            return item;
        }).ToList();
        CollectionSync.Sync(Addons, items);
        OnPropertyChanged(nameof(ShowEmpty));
    }

    [RelayCommand]
    private Task AddAsync() => ActAsync(async () =>
    {
        if (await _pickFile() is not { } path) return;

        var package = await _addons.ReadAsync(path, CancellationToken.None);
        var prompt = new ConfirmPrompt($"Add \"{package.Manifest.Name}\" {package.Manifest.Version}?", Trust, "Add");
        if (await _confirm(prompt, false)) await _addons.AddAsync(package, CancellationToken.None);
    });

    [RelayCommand]
    private Task ToggleAsync(AddonItem? item) => item is null ? Task.CompletedTask : ActAsync(async () =>
    {
        if (item.IsOn)
        {
            await _addons.TurnOffAsync(item.Id, CancellationToken.None);
            return;
        }

        if (!item.IsAllowed && !await _confirm(new ConfirmPrompt($"Enable \"{item.Name}\" {item.Version}?", Trust, "Enable"), false)) return;
        await _addons.TurnOnAsync(item.Id, CancellationToken.None);
    });

    [RelayCommand]
    private Task RemoveAsync(AddonItem? item) => item is null ? Task.CompletedTask : ActAsync(async () =>
    {
        var lost = _addons.KeepsData(item.Id)
            ? "The file and the addon's settings are deleted, but its data stays."
            : "The file and the addon's settings are deleted.";
        if (await _confirm(new ConfirmPrompt($"Remove \"{item.Name}\"?", lost, "Remove"), true))
            await _addons.RemoveAsync(item.Id, CancellationToken.None);
    });

    [RelayCommand]
    private Task OpenFolderAsync() => ActAsync(() => Task.Run(() =>
    {
        Directory.CreateDirectory(_addons.Folder);
        _openFolder(_addons.Folder);
    }));

    private async Task ActAsync(Func<Task> action)
    {
        Message = null;
        try
        {
            await action();
        }
        catch (AddonPackageException e)
        {
            Message = AddonItem.ProblemOf(e.Problem);
        }
        catch (Exception e)
        {
            _hub.Log(ActivityLevel.Error, $"Addon action failed: {e.Message}", BackgroundQuery.FailureHint);
            Message = "Something went wrong. See the status panel.";
        }

        Show();
    }
}
