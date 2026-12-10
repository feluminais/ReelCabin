using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Accounts;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// The modal dialog of the Sharing page. <see cref="Step"/> is what it shows: adding a person moves on from the question
/// to the invite in the same dialog. An invite exists nowhere else, so the page clears the step when the dialog closes.
/// </summary>
public sealed partial class SharingPanel : ObservableObject
{
    private bool _finished;

    /// <summary>Raised when a step is done, or the owner pressed a closing button.</summary>
    public event Action? CloseRequested;

    /// <summary>
    /// An <see cref="AddPersonStep"/>, <see cref="RenamePersonStep"/>, <see cref="SetPasswordStep"/>,
    /// <see cref="InviteStep"/>, <see cref="PairingStep"/> or <see cref="ActivityStep"/>.
    /// </summary>
    [ObservableProperty]
    public partial object? Step { get; set; }

    // A step that checks on something stops when another takes its place.
    partial void OnStepChanged(object? oldValue, object? newValue) => (oldValue as IDisposable)?.Dispose();

    /// <summary>
    /// Whether the owner's Close, Escape or X may go ahead. While a step runs the answer is no, since its result would be
    /// lost. An invite not copied gets one warning first, since it can't be shown again.
    /// </summary>
    public bool MayClose() => _finished || Step switch
    {
        AddPersonStep { IsBusy: true } or RenamePersonStep { IsBusy: true } or SetPasswordStep { IsBusy: true } => false,
        InviteStep invite => invite.MayClose(),
        _ => true,
    };

    /// <summary>The step is done, so nothing holds the panel open.</summary>
    public void Finish()
    {
        _finished = true;
        CloseRequested?.Invoke();
    }

    [RelayCommand]
    internal void Close() => CloseRequested?.Invoke();
}

/// <summary>Asks for a name and folders.</summary>
/// <param name="folders">The library's folders, none of them ticked.</param>
/// <param name="create">Makes the person. Says why not through <see cref="Message"/>.</param>
public sealed partial class AddPersonStep(IReadOnlyList<FolderChoice> folders, Func<AddPersonStep, Task> create) : ObservableObject
{
    public IReadOnlyList<FolderChoice> Folders { get; } = folders;

    public string AddLabel => IsBusy ? "Adding…" : "Add";

    public bool HasNoFolders => !AllFolders && Folders.Count == 0;

    /// <summary>The person is being added. The panel stays open meanwhile.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddLabel))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    public partial string Name { get; set; } = "";

    /// <summary>On, the person also gets folders added later.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoFolders))]
    public partial bool AllFolders { get; set; } = true;

    /// <summary>Why the last try did nothing. Null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; set; }

    public bool HasMessage => Message is not null;

    /// <summary>Null for all folders, or the ticked ones.</summary>
    internal IReadOnlyCollection<int>? ChosenFolders =>
        AllFolders ? null : Folders.Where(f => f.IsChecked).Select(f => f.Id).ToList();

    private bool CanCreate => !string.IsNullOrWhiteSpace(Name);

    partial void OnNameChanged(string value) => Message = null;

    // Stays pressable while it runs, since a disabled button would drop the focus. A second press does nothing.
    [RelayCommand(CanExecute = nameof(CanCreate), AllowConcurrentExecutions = true)]
    private async Task CreateAsync()
    {
        if (IsBusy) return;

        IsBusy = true;
        try
        {
            await create(this);
        }
        finally
        {
            IsBusy = false;
        }
    }
}

/// <summary>Asks for a new name for an account (owner or viewer).</summary>
public sealed partial class RenamePersonStep(string currentName, Func<RenamePersonStep, Task> save) : ObservableObject
{
    public string SaveLabel => IsBusy ? "Saving…" : "Save";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveLabel))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string Name { get; set; } = currentName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; set; }

    public bool HasMessage => Message is not null;

    private bool CanSave => !string.IsNullOrWhiteSpace(Name);

    partial void OnNameChanged(string value) => Message = null;

    [RelayCommand(CanExecute = nameof(CanSave), AllowConcurrentExecutions = true)]
    private async Task SaveAsync()
    {
        if (IsBusy) return;

        IsBusy = true;
        try
        {
            await save(this);
        }
        finally
        {
            IsBusy = false;
        }
    }
}

/// <summary>Asks for the owner's password, for signing in from another PC.</summary>
/// <param name="save">Saves it, and says why not through <see cref="Message"/>.</param>
public sealed partial class SetPasswordStep(Func<SetPasswordStep, Task> save) : ObservableObject
{
    public string Hint { get; } = string.Create(CultureInfo.InvariantCulture, $"For signing in from another PC. At least {Passwords.MinLength} characters.");

    public string SaveLabel => IsBusy ? "Saving…" : "Save";

    /// <summary>The password is being saved, which takes a moment. The panel stays open meanwhile.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveLabel))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string Password { get; set; } = "";

    [ObservableProperty]
    public partial string Repeat { get; set; } = "";

    /// <summary>Why the last try did nothing. Null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; set; }

    public bool HasMessage => Message is not null;

    // Stays pressable while it runs, since a disabled button would drop the focus. A second press does nothing.
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SaveAsync()
    {
        if (IsBusy) return;

        IsBusy = true;
        try
        {
            await save(this);
        }
        finally
        {
            IsBusy = false;
        }
    }
}

/// <summary>
/// Shows an invite, the one time it can be seen, as text and as a QR code. While it shows, it checks every few seconds
/// whether the invite is still live, and once a device has used it the code goes.
/// </summary>
public sealed partial class InviteStep : ObservableObject, IDisposable
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(2);

    private readonly Func<string, Task> _copy;
    private readonly Action? _nearby;
    private readonly Func<bool>? _isLive;
    private readonly ITimer? _check;
    private bool _copied;
    private bool _warned;
    private int _disposed;

    /// <param name="heading">Who it's for.</param>
    /// <param name="note">What to do with it.</param>
    /// <param name="invite">The invite.</param>
    /// <param name="copy">Puts text on the clipboard.</param>
    /// <param name="nearby">Moves on to a code for a device on this network, or null when none could join now.</param>
    /// <param name="isLive">Whether the invite can still be used. Called off the UI thread.</param>
    /// <param name="time">The timer of that check.</param>
    public InviteStep(string heading, string note, string invite, Func<string, Task> copy, Action? nearby = null,
        Func<bool>? isLive = null, TimeProvider? time = null)
    {
        Heading = heading;
        Note = note;
        Invite = invite;
        _copy = copy;
        _nearby = nearby;
        _isLive = isLive;
        if (isLive is not null) _check = (time ?? TimeProvider.System).CreateTimer(_ => Check(), null, CheckEvery, Timeout.InfiniteTimeSpan);
    }

    public string Heading { get; }

    public string Note { get; }

    public string Invite { get; }

    /// <summary>A device used the invite, so it and its code are no longer shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShown))]
    public partial bool IsUsed { get; private set; }

    public bool IsShown => !IsUsed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0) _check?.Dispose();
    }

    private void Check()
    {
        bool live;
        try
        {
            live = _isLive!();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            live = true; // The next check tries again.
        }

        if (live)
        {
            // One check at a time: the next is armed once this one is done.
            if (Volatile.Read(ref _disposed) == 0) _check!.Change(CheckEvery, Timeout.InfiniteTimeSpan);
            return;
        }

        Dispose();
        Dispatcher.UIThread.Post(() =>
        {
            IsUsed = true;
            Message = null;
            DoneLabel = "Done";
        });
    }

    [ObservableProperty]
    public partial string CopyLabel { get; private set; } = "Copy";

    [ObservableProperty]
    public partial string DoneLabel { get; private set; } = "Done";

    /// <summary>Why copying failed, or that the invite wasn't copied. Null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    public bool HasNearby => _nearby is not null;

    [RelayCommand]
    private void Nearby() => _nearby?.Invoke();

    /// <summary>The first try to close an invite that wasn't copied or used says so, and the next goes ahead.</summary>
    internal bool MayClose()
    {
        if (_copied || _warned || IsUsed) return true;

        _warned = true;
        Message = "You haven't copied this invite, and you won't see it again.";
        DoneLabel = "Close anyway";
        return false;
    }

    // The button stays pressable while this runs, since a disabled button would drop the focus.
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task CopyAsync()
    {
        Message = null;
        try
        {
            await _copy(Invite);
            _copied = true;
            CopyLabel = "Copied";
            DoneLabel = "Done";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Another program can hold the clipboard, and the text is right there to select.
            CopyLabel = "Copy";
            Message = "Couldn't copy. Select the text and press Ctrl+C.";
        }
    }
}

/// <summary>
/// Shows the code a device on this network types to join, until it is used or ends. Making the step makes the code,
/// and disposing it ends a code nobody used, so none outlives the panel.
/// </summary>
public sealed partial class PairingStep : ObservableObject, IDisposable
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);

    private readonly PairingCodes _codes;
    private readonly int _userId;
    private readonly ITimer _countdown;
    private PairingTicket _ticket;
    private bool _disposed;

    /// <param name="codes">Where the code lives.</param>
    /// <param name="userId">Who the new device signs in as.</param>
    /// <param name="time">The countdown's timer.</param>
    public PairingStep(PairingCodes codes, int userId, TimeProvider time)
    {
        _codes = codes;
        _userId = userId;
        _ticket = codes.Start(userId);
        _countdown = time.CreateTimer(_ => Dispatcher.UIThread.Post(Refresh), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        codes.Changed += OnCodesChanged;
        Refresh();
    }

    /// <summary>The six digits, in two halves.</summary>
    [ObservableProperty]
    public partial string Code { get; private set; } = "";

    /// <summary>The time left, or what became of the code.</summary>
    [ObservableProperty]
    public partial string Status { get; private set; } = "";

    /// <summary>What explains <see cref="Status"/>, or what to do next.</summary>
    [ObservableProperty]
    public partial string Detail { get; private set; } = "";

    /// <summary>The code can still be typed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DoneLabel))]
    public partial bool IsWaiting { get; private set; }

    /// <summary>The code ended with nobody joining, so a new one makes sense.</summary>
    [ObservableProperty]
    public partial bool CanRenew { get; private set; }

    public string DoneLabel => IsWaiting ? "Cancel" : "Done";

    public void Dispose()
    {
        if (_disposed) return;

        _disposed = true;
        _codes.Changed -= OnCodesChanged;
        _countdown.Dispose();
        _codes.Stop(_ticket);
    }

    [RelayCommand]
    private void Renew()
    {
        if (_disposed) return;

        _ticket = _codes.Start(_userId);
        Refresh();
    }

    // Any thread.
    private void OnCodesChanged() => Dispatcher.UIThread.Post(Refresh);

    private void Refresh()
    {
        if (_disposed) return;

        var state = _codes.StateOf(_ticket);
        var left = TimeSpan.FromSeconds(Math.Ceiling(_codes.Left(_ticket).TotalSeconds));
        Code = $"{_ticket.Code[..3]} {_ticket.Code[3..]}";
        (Status, Detail) = state switch
        {
            PairingState.Waiting =>
                (string.Create(CultureInfo.InvariantCulture, $"Expires in {(int)left.TotalMinutes}:{left.Seconds:00}"), "The code works once."),
            PairingState.Paired => ("Code accepted", "Finish signing in on the other PC."),
            PairingState.Expired => ("Code expired", "A code lasts 10 minutes."),
            PairingState.TooManyTries => ("Too many wrong tries", "A code allows 3 tries."),
            _ => ("Code cancelled", "Sharing stopped, or the account changed."),
        };
        IsWaiting = state == PairingState.Waiting;
        CanRenew = state is not (PairingState.Waiting or PairingState.Paired);
        _countdown.Change(IsWaiting ? Tick : Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }
}

/// <summary>The full log, with an optional export action.</summary>
public sealed partial class ActivityStep : ObservableObject
{
    private readonly Func<Task<bool>>? _export;
    private bool _exporting;

    /// <param name="rows">Up to about 5,000 lines, newest first.</param>
    /// <param name="export">Saves the log to a file. True when saved, false when cancelled.</param>
    public ActivityStep(IReadOnlyList<SharingActivityRow> rows, Func<Task<bool>>? export = null)
    {
        Rows = rows;
        _export = export;
    }

    public IReadOnlyList<SharingActivityRow> Rows { get; }

    public bool HasNoRows => Rows.Count == 0;

    public bool CanExport => _export is not null && Rows.Count > 0;

    [ObservableProperty]
    public partial string ExportLabel { get; private set; } = "Export";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ExportAsync()
    {
        if (_export is null || _exporting) return;

        _exporting = true;
        Message = null;
        try
        {
            if (await _export()) ExportLabel = "Exported";
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            ExportLabel = "Export";
            Message = "Couldn't export the log.";
        }
        finally
        {
            _exporting = false;
        }
    }
}
