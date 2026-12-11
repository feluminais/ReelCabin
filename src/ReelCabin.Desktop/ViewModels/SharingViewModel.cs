using System.Collections.ObjectModel;
using System.Data;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Sharing;
using ReelCabin.Server;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>What the Sharing page works with.</summary>
/// <param name="Controller">Turns sharing on and off and makes invites.</param>
/// <param name="Accounts">Every change to an account goes through this.</param>
/// <param name="People">Read only: the accounts.</param>
/// <param name="Devices">Read only: who is signed in where.</param>
/// <param name="Invites">Read, and cancelled when the certificate changes.</param>
/// <param name="Streams">Who is watching.</param>
/// <param name="Log">What happened.</param>
/// <param name="Guard">Which names are locked out.</param>
/// <param name="Library">The folders to choose from.</param>
/// <param name="Settings">The addresses and the port.</param>
/// <param name="StartWithWindows">The Start with Windows option.</param>
/// <param name="Hub">Where failures are logged.</param>
/// <param name="Time">The clock, and the page's timers.</param>
/// <param name="Pairing">The code a device on this network types to join.</param>
/// <param name="Firewall">Windows Firewall's rules for this app.</param>
public sealed record SharingServices(
    SharingController Controller,
    AccountService Accounts,
    AccountStore People,
    DeviceStore Devices,
    InviteStore Invites,
    StreamRegistry Streams,
    SharingLog Log,
    SignInGuard Guard,
    IOwnerLibrary Library,
    SettingsStore Settings,
    StartWithWindows StartWithWindows,
    ActivityHub Hub,
    TimeProvider Time,
    PairingCodes Pairing,
    IFirewall Firewall);

/// <summary>One answer to "Closing the window" on the Sharing page.</summary>
public sealed record CloseOption(CloseWhileSharing Value, string Label);

/// <summary>The page's seams to the windowing system, so a test needs no window.</summary>
/// <param name="Confirm">Asks the question with the given yes button, marked as dangerous when the last argument is true. True when the owner agreed.</param>
/// <param name="ShowPanel">Shows the modal panel and finishes when it has closed.</param>
/// <param name="Copy">Puts text on the clipboard.</param>
/// <param name="ShowGuide">Opens "Sharing security" in the guide, for a port.</param>
/// <param name="ConnectToServer">Opens the Connect dialog to join another shared library.</param>
/// <param name="SaveTextFile">Asks where to save a text file. Null when cancelled.</param>
public sealed record SharingDialogs(
    Func<string, string, bool, Task<bool>> Confirm,
    Func<SharingPanel, Task> ShowPanel,
    Func<string, Task> Copy,
    Func<int, Task> ShowGuide,
    Func<Task<string?>>? ConnectToServer = null,
    Func<string, string, Task<string?>>? SaveTextFile = null);

/// <summary>
/// The owner's page: the switch and its connection settings, who is watching, the people and their access, and the log.
/// Commands never throw, and everything that touches the disk runs off the UI thread. Owner actions run one at a time
/// and in order (see <see cref="InTurnAsync{T}(Func{T})"/>).
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "A semaphore whose wait handle is never taken holds nothing to release.")]
public sealed partial class SharingViewModel : PageViewModel
{
    public const string OffLine = "Sharing is off";

    private const int MostFailedAddresses = 5;
    private const int ActivityLimit = 50;
    private const string NoAddressPrompt = "Invites need an address. Join a network, or enter one here and save.";
    private const string ActionFailed = "That didn't work. See the status panel.";
    private const string Checking = "Checking…";

    private static readonly TimeSpan WatchingRefresh = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LogRefresh = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PageReload = TimeSpan.FromSeconds(5);

    private readonly SharingServices _s;
    private readonly SharingDialogs _dialogs;
    private readonly BackgroundQuery _query;
    private readonly UiThrottle _watching;
    private readonly UiThrottle _logged;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private SharingSettings _saved = new();
    private IReadOnlyList<string> _local = [];
    private IReadOnlyList<FolderRow> _folders = [];
    private ITimer? _reloadTimer;
    private volatile bool _open;
    private Task? _ahead;
    private int _statusQueued;
    private int _accessWrites;
    private int _closeWrites;
    private bool _acting;
    private bool _applying;
    private bool _fieldsFilled;
    private bool _checking;

    public SharingViewModel(SharingServices services, SharingDialogs dialogs)
        : base("Sharing")
    {
        _s = services;
        _dialogs = dialogs;
        _query = new BackgroundQuery(services.Hub, "the sharing page", () => LoadProblem = IsLoaded ? null : "Couldn't load this page. See the status panel.");
        _watching = new UiThrottle(services.Time, WatchingRefresh, RefreshWatching);
        _logged = new UiThrottle(services.Time, LogRefresh, () => _ = RefreshAsync());
        services.Controller.Changed += OnControllerChanged;
        services.Streams.Changed += OnStreamsChanged;
        services.Log.Changed += OnLogChanged;
        ApplyStatus();
    }

    /// <summary>Raised when the owner needs the Connection settings, so the view can bring them into sight.</summary>
    public event Action? ConnectionNeeded;

    /// <summary>
    /// Raised when a row went, along with any button of it that had the focus. Carries the row to fall back on, or null
    /// for a stream.
    /// </summary>
    public event Action<PersonRow?>? RowsRemoved;

    // ---- Join a shared library ----

    public bool CanConnectToServer => _dialogs.ConnectToServer is not null;

    /// <summary>Why the switch to a server didn't happen. Null when it went ahead.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConnectMessage))]
    public partial string? ConnectMessage { get; private set; }

    public bool HasConnectMessage => ConnectMessage is not null;

    [RelayCommand]
    private async Task ConnectToServerAsync()
    {
        if (_dialogs.ConnectToServer is { } connect) ConnectMessage = await connect();
    }

    // ---- The switch ----

    public string? ListeningWarning => AllowPublicNetworks
        ? "Anyone on a Public network can try to sign in."
        : null;

    public bool HasListeningWarning => ListeningWarning is not null;

    /// <summary>The saved choice to accept connections over networks Windows calls Public.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ListeningWarning), nameof(HasListeningWarning), nameof(FirewallProblem), nameof(FirewallFix),
        nameof(HasFirewallProblem))]
    public partial bool AllowPublicNetworks { get; set; }

    // ---- The firewall ----

    /// <summary>The firewall's rules for this app as last read, or null before the first read or when it can't be read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FirewallProblem), nameof(FirewallFix), nameof(HasFirewallProblem))]
    public partial FirewallState? Firewall { get; private set; }

    /// <summary>What the firewall does that sharing doesn't want, or null when its rules fit.</summary>
    public string? FirewallProblem => FirewallIssue()?.Problem;

    /// <summary>The label of the button that changes the rules to fit.</summary>
    public string? FirewallFix => FirewallIssue()?.Fix;

    public bool HasFirewallProblem => FirewallIssue() is not null;

    [ObservableProperty]
    public partial string? FirewallMessage { get; private set; }

    // A missing rule only matters while sharing listens: turning sharing on adds one.
    private (string Problem, string Fix)? FirewallIssue()
    {
        if (Firewall is not { } state) return null;
        if (Shuts(state.Private)) return ("The firewall blocks ReelCabin on Private networks.", "Allow");
        if (AllowPublicNetworks && Shuts(state.Public)) return ("The firewall blocks ReelCabin on Public networks.", "Allow");
        if (!AllowPublicNetworks && state.Public == FirewallAccess.Allowed)
        {
            return ("The firewall lets ReelCabin in on Public networks.", "Private only");
        }

        return null;

        bool Shuts(FirewallAccess access) => access == FirewallAccess.Blocked || (access == FirewallAccess.NoRule && IsOn);
    }

    /// <summary>Reads the firewall's rules again, off the UI thread.</summary>
    public async Task RefreshFirewallAsync()
    {
        var state = await Task.Run(_s.Firewall.Read);
        Firewall = state;
        if (!HasFirewallProblem) FirewallMessage = null; // fixed some other way, as in Windows' own settings
    }

    [RelayCommand]
    private async Task FixFirewallAsync()
    {
        FirewallMessage = null;
        await AllowThroughFirewallAsync();
        await RefreshFirewallAsync();
    }

    // Asks Windows to let the app in on the networks sharing uses. Saying no to Windows' prompt leaves the rules as they were.
    private async Task AllowThroughFirewallAsync()
    {
        try
        {
            await Task.Run(() => _s.Firewall.AllowAsync(AllowPublicNetworks));
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Report(e, "Couldn't change the firewall rules.");
            FirewallMessage = ActionFailed;
        }
    }

    [RelayCommand]
    private void OpenFirewallSettings()
    {
        try
        {
            _s.Firewall.OpenSettings();
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Report(e, "Couldn't open the firewall settings.");
        }
    }

    /// <summary>Starts or stops sharing when the owner flips it. Follows the controller otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FirewallProblem), nameof(FirewallFix), nameof(HasFirewallProblem))]
    public partial bool IsOn { get; set; }

    [ObservableProperty]
    public partial string StatusLine { get; private set; } = OffLine;

    /// <summary>The address and who is watching, while on.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusDetail))]
    public partial string StatusDetail { get; private set; } = "";

    public bool HasStatusDetail => StatusDetail.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string? Problem { get; private set; }

    public bool HasProblem => Problem is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning))]
    public partial string? Warning { get; private set; }

    public bool HasWarning => Warning is not null;

    // ---- Connection ----

    [ObservableProperty]
    public partial bool IsConnectionOpen { get; set; }

    /// <summary>The address people connect to from outside. Typed text is left alone by reloads until it's saved.</summary>
    [ObservableProperty]
    public partial string PublicAddress { get; set; } = "";

    [ObservableProperty]
    public partial string HomeAddress { get; set; } = "";

    [ObservableProperty]
    public partial string ServerName { get; set; } = "";

    [ObservableProperty]
    public partial string PortText { get; set; } = "";

    public string ServerNameHint => $"{Environment.UserName}'s library";

    /// <summary>The option as saved. Changing it here writes the Run key.</summary>
    [ObservableProperty]
    public partial bool StartsWithWindows { get; set; }

    public static IReadOnlyList<CloseOption> CloseOptions { get; } =
    [
        new(CloseWhileSharing.Ask, "Ask"),
        new(CloseWhileSharing.HideToTray, "Hide to tray"),
        new(CloseWhileSharing.Quit, "Quit"),
    ];

    /// <summary>What closing the window does while sharing is on. "Don't ask again" in the close question sets it too.</summary>
    [ObservableProperty]
    public partial CloseOption SelectedClose { get; set; } = CloseOptions[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConnectionMessage))]
    public partial string? ConnectionMessage { get; private set; }

    public bool HasConnectionMessage => ConnectionMessage is not null;

    /// <summary>"Saved" from a save until a field changes, so the button itself shows that it worked.</summary>
    [ObservableProperty]
    public partial string SaveLabel { get; private set; } = "Save";

    [ObservableProperty]
    public partial IReadOnlyList<string> RouterSteps { get; private set; } = [];

    public string AddressNote => "If your public address changes, use a dynamic DNS name.";

    /// <summary>The addresses invites carry with nothing typed, or null off any network.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLocalAddressNote))]
    public partial string? LocalAddressNote { get; private set; }

    public bool HasLocalAddressNote => LocalAddressNote is not null;

    /// <summary>What Check connection found. Null until it's run.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCheckResult))]
    public partial string? CheckResult { get; private set; }

    public bool HasCheckResult => CheckResult is not null;

    // ---- Watching now ----

    public string NobodyWatching => "Nobody is watching.";

    public ObservableCollection<WatchingRow> Watching { get; } = [];

    public bool IsNobodyWatching => Watching.Count == 0;

    // ---- People ----

    /// <summary>Rows keep their objects across reloads (see <see cref="PersonRow"/>). The owner comes first.</summary>
    public ObservableCollection<PersonRow> People { get; } = [];

    /// <summary>True once the first load landed. What needs the data waits for it.</summary>
    [ObservableProperty]
    public partial bool IsLoaded { get; private set; }

    /// <summary>Why the page has no data, after a first load that failed. It tries again as it reopens.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLoadProblem))]
    public partial string? LoadProblem { get; private set; }

    public bool HasLoadProblem => LoadProblem is not null;

    /// <summary>What the last page-wide action came to, when that needs saying.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPeopleMessage))]
    public partial string? PeopleMessage { get; private set; }

    public bool HasPeopleMessage => PeopleMessage is not null;

    // ---- Activity ----

    public ObservableCollection<SharingActivityRow> Activity { get; } = [];

    public bool HasNoActivity => IsLoaded && Activity.Count == 0;

    public bool HasActivity => Activity.Count > 0;

    public bool CanExportActivity => _dialogs.SaveTextFile is not null && HasActivity;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActivityMessage))]
    public partial string? ActivityMessage { get; private set; }

    public bool HasActivityMessage => ActivityMessage is not null;

    /// <summary>How many files links keep from people, or null when none are.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLinksNote))]
    public partial string? LinksNote { get; private set; }

    public bool HasLinksNote => LinksNote is not null;

    /// <summary>Who has been getting passwords wrong in the last hour, or null when nobody has.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFailedSignIns))]
    public partial string? FailedSignInsText { get; private set; }

    public bool HasFailedSignIns => FailedSignInsText is not null;

    // The page reloads as it opens, so once it has loaded a library change only concerns it while it's open.
    public override bool RefreshesWhileHidden => false;

    // The reload in Opened lands after the page's first frame, so what that frame shows is what was loaded before.
    // One load at a time: a scan reports many library changes before the first load is in.
    public override Task LoadAheadAsync()
    {
        if (IsLoaded) return Task.CompletedTask;

        return _ahead is { IsCompleted: false } ? _ahead : _ahead = Task.WhenAll(RefreshAsync(), RefreshFirewallAsync());
    }

    // Any thread. Followed while the page is closed too, so it opens with the log as it is and no line lands after it.
    private void OnLogChanged()
    {
        if (IsLoaded) _logged.Request();
    }

    public override void Opened()
    {
        _open = true;
        PeopleMessage = null;
        RefreshWatching();
        _ = RefreshAsync();
        _ = RefreshFirewallAsync();
        ArmReload();
    }

    public override void Closed()
    {
        _open = false;
        _watching.Stop();
        _reloadTimer?.Dispose();
        _reloadTimer = null;
    }

    public override Task RefreshAsync()
    {
        var open = People.Where(row => row.IsOpen).Select(row => row.Id).ToList();
        return _query.RunAsync(() => ReadPage(open), Apply);
    }

    // ---- Loading ----

    // Thread pool.
    private PageData ReadPage(IReadOnlyList<int> openRows)
    {
        var accounts = _s.People.All();
        return new PageData(
            accounts,
            _s.Library.Folders(),
            _s.Guard.LockedNames(),
            _s.Guard.RecentFailures(MostFailedAddresses),
            _s.Invites.PendingCounts(),
            ReadActivity(accounts, ActivityLimit),
            openRows.ToDictionary(id => id, _s.Devices.ForUser),
            _s.Settings.Load().Sharing,
            _s.Library.FilesBehindLinks(),
            _s.Controller.LocalAddresses());
    }

    private List<(SharingLogEntry Entry, string? Name)> ReadActivity(IReadOnlyList<Account> accounts, int limit)
    {
        var names = accounts.ToDictionary(a => a.Id, a => a.Name);
        return _s.Log.Recent(limit).Select(e => (e, e.UserId is { } id ? names.GetValueOrDefault(id) : null)).ToList();
    }

    private void Apply(PageData data)
    {
        _folders = data.Folders;
        _saved = data.Sharing;
        _local = data.LocalAddresses;
        // The close question's "Don't ask again" can change it while the page is open. A read from before the
        // page's own change would put the old answer back.
        if (_closeWrites == 0) ShowClose(data.Sharing.CloseWindow);
        LocalAddressNote = _local.Count > 0 ? $"On your network: {string.Join(", ", _local)}" : null;
        RouterSteps = StepsFor(data.Sharing.Port);
        if (!_fieldsFilled) FillFields(data.Sharing);

        var removedNear = ApplyPeople(data);
        ApplyActivity(data);
        FailedSignInsText = FailuresLine(data.Failures);
        LinksNote = LinksLine(data.FilesBehindLinks);
        ApplyStatus();
        IsLoaded = true;
        LoadProblem = null;
        OnPropertyChanged(nameof(HasNoActivity));
        OnPropertyChanged(nameof(HasActivity));
        OnPropertyChanged(nameof(CanExportActivity));
        if (removedNear is { } near) RowsRemoved?.Invoke(near.Row);
    }

    // A null result means no row or device went.
    private RemovedRow? ApplyPeople(PageData data)
    {
        var locked = data.Locked.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var shown = People.ToDictionary(row => row.Id);
        PersonRow? invitesGone = null;
        var wanted = data.Accounts
            .OrderBy(a => a.Role == AccountRole.Owner ? 0 : 1)
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(account =>
            {
                var row = shown.GetValueOrDefault(account.Id) ?? new PersonRow(account.Id, account.Role);
                var hadInvites = row.HasPendingInvites;
                row.Apply(account, locked.Contains(account.Name), SeenText(account), data.PendingInvites.GetValueOrDefault(account.Id));
                if (hadInvites && !row.HasPendingInvites) invitesGone ??= row;
                return row;
            })
            .ToList();

        // Cancel invites hides with the last invite, and it may have had the focus.
        RemovedRow? removed = invitesGone is null ? null : new RemovedRow(invitesGone);
        var staying = wanted.ToHashSet();
        var firstGone = People.ToList().FindIndex(row => !staying.Contains(row));
        if (firstGone >= 0) removed ??= new RemovedRow(wanted.ElementAtOrDefault(firstGone) ?? wanted.LastOrDefault());
        CollectionSync.Sync(People, wanted);

        foreach (var row in wanted.Where(row => row is { Detail: not null, Account: not null }))
        {
            if (_accessWrites == 0) row.Detail!.ApplyAccess(row.Account!, data.Folders);
            if (data.Devices.TryGetValue(row.Id, out var devices) && row.Detail!.ApplyDevices(devices, DeviceText)) removed ??= new RemovedRow(row);
        }

        return removed;
    }

    private void ApplyActivity(PageData data)
    {
        var shown = Activity.ToDictionary(row => row.Id);
        CollectionSync.Sync(Activity, data.Activity.Select(e => shown.GetValueOrDefault(e.Entry.Id) ?? ActivityRow(e.Entry, e.Name)).ToList());
    }

    private void FillFields(SharingSettings saved)
    {
        _fieldsFilled = true;
        PublicAddress = saved.PublicAddress ?? "";
        HomeAddress = saved.HomeAddress ?? "";
        ServerName = saved.ServerName ?? "";
        PortText = saved.Port.ToString(CultureInfo.InvariantCulture);
        ConnectionMessage = null;

        _applying = true;
        StartsWithWindows = saved.StartWithWindows;
        AllowPublicNetworks = saved.AllowPublicNetworks;
        _applying = false;
    }

    private void ArmReload()
    {
        _reloadTimer?.Dispose();
        _reloadTimer = _s.Time.CreateTimer(_ => Dispatcher.UIThread.Post(OnReloadDue), null, PageReload, Timeout.InfiniteTimeSpan);
    }

    // Last seen, sign-ins and locks change with no event to say so. With sharing off, nothing can change them.
    private void OnReloadDue()
    {
        if (!_open) return;

        if (_s.Controller.Status == SharingStatus.On) _ = RefreshAsync();
        _ = RefreshFirewallAsync();
        ArmReload();
    }

    // ---- The switch and its status ----

    // Any thread, and more than once for one change.
    private void OnControllerChanged()
    {
        if (Interlocked.Exchange(ref _statusQueued, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Volatile.Write(ref _statusQueued, 0);
            ApplyStatus();
        });
    }

    private void ApplyStatus()
    {
        var controller = _s.Controller;
        var status = controller.Status;

        // A failed resume stays on in the settings, and showing it on is what lets the owner turn it off.
        _applying = true;
        IsOn = status is SharingStatus.On or SharingStatus.Starting || controller.ComesBackAtLaunch;
        _applying = false;

        StatusLine = status switch
        {
            SharingStatus.On => string.Create(CultureInfo.InvariantCulture, $"Sharing on port {controller.Port}"),
            SharingStatus.Starting => "Starting…",
            SharingStatus.Failed => "Sharing didn't start",
            _ => OffLine,
        };
        StatusDetail = status == SharingStatus.On ? $"{ShownAddress()} · {WatchingCount(controller.Watching)}"
            : controller.ComesBackAtLaunch ? "Sharing starts again at the next launch, unless you turn this off."
            : "";
        Problem = controller.Problem;
        Warning = controller.Warning;
    }

    private string ShownAddress() =>
        new[] { _saved.PublicAddress, _saved.HomeAddress, _local.Count > 0 ? _local[0] : null }.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a))
        ?? "No address yet";

    private static string WatchingCount(int count) =>
        count == 0 ? "Nobody watching" : string.Create(CultureInfo.InvariantCulture, $"{count} watching");

    // _applying marks the page following the controller. Anything else is the owner flipping the switch.
    partial void OnIsOnChanged(bool value)
    {
        if (!_applying) _ = FlipAsync(value);
    }

    private async Task FlipAsync(bool on)
    {
        try
        {
            if (!on && _s.Controller.Watching is > 0 and var watching &&
                !await _dialogs.Confirm(OffQuestion(watching), "Turn off", true))
            {
                ApplyStatus();
                return;
            }

            // With a rule in place before the server listens, Windows has nothing to ask.
            if (on && await Task.Run(_s.Firewall.Read) is { Private: FirewallAccess.NoRule }) await AllowThroughFirewallAsync();
            await _s.Controller.SetOnAsync(on);
        }
        catch (Exception e)
        {
            Report(e, "Couldn't change the sharing switch.");
        }

        ApplyStatus();
        await RefreshFirewallAsync();
    }

    private static string OffQuestion(int watching) => watching == 1
        ? "Turn sharing off and stop 1 stream?"
        : string.Create(CultureInfo.InvariantCulture, $"Turn sharing off and stop {watching} streams?");

    // ---- Sharing security ----

    [RelayCommand]
    private async Task ShowGuideAsync()
    {
        try
        {
            await _dialogs.ShowGuide(_saved.Port);
        }
        catch (Exception e)
        {
            Report(e, "Couldn't show how sharing works.");
        }
    }

    // ---- Connection ----

    // The switch reads on through a start and a failed resume, so "turn it on" would make no sense.
    private bool SwitchedOnButNotRunning => _s.Controller.Status == SharingStatus.Starting || _s.Controller.ComesBackAtLaunch;

    private bool HasAddress =>
        _local.Count > 0 || !string.IsNullOrWhiteSpace(_saved.PublicAddress) || !string.IsNullOrWhiteSpace(_saved.HomeAddress);

    partial void OnPublicAddressChanged(string value)
    {
        FieldEdited();
        ClearCheckResult();
    }

    partial void OnHomeAddressChanged(string value) => FieldEdited();

    partial void OnServerNameChanged(string value) => FieldEdited();

    partial void OnPortTextChanged(string value)
    {
        FieldEdited();
        ClearCheckResult();
    }

    private void FieldEdited()
    {
        ConnectionMessage = null;
        SaveLabel = "Save";
    }

    // A check under way keeps saying so, and drops its own answer when it ends.
    private void ClearCheckResult()
    {
        if (!_checking) CheckResult = null;
    }

    partial void OnAllowPublicNetworksChanged(bool value)
    {
        if (!_applying) _ = ChangeAllowPublicNetworksAsync(value);
    }

    private async Task ChangeAllowPublicNetworksAsync(bool allow)
    {
        ConnectionMessage = null;
        try
        {
            await _s.Controller.SetAllowPublicNetworksAsync(allow);
        }
        catch (Exception e)
        {
            Report(e, "Couldn't change the Public networks setting.");
            _applying = true;
            AllowPublicNetworks = !allow;
            _applying = false;
            ConnectionMessage = ActionFailed;
        }
    }

    partial void OnSelectedCloseChanged(CloseOption value)
    {
        if (!_applying) _ = ChangeCloseAsync(value.Value);
    }

    private async Task ChangeCloseAsync(CloseWhileSharing value)
    {
        ConnectionMessage = null;
        _closeWrites++;
        try
        {
            _saved = await InTurnAsync(() =>
            {
                _s.Settings.Update(s => s with { Sharing = s.Sharing with { CloseWindow = value } });
                return _s.Settings.Load().Sharing;
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Report(e, "Couldn't change what closing the window does.");
            ShowClose(_saved.CloseWindow);
            ConnectionMessage = ActionFailed;
        }
        finally
        {
            _closeWrites--;
        }
    }

    private void ShowClose(CloseWhileSharing value)
    {
        if (SelectedClose.Value == value) return;

        _applying = true;
        SelectedClose = CloseOptions.First(option => option.Value == value);
        _applying = false;
    }

    partial void OnStartsWithWindowsChanged(bool value)
    {
        if (!_applying) _ = ChangeStartWithWindowsAsync(value);
    }

    // Only the owner's change comes here. Writing the key to re-apply a value would, on a settings failure, undo it to the wrong one.
    private async Task ChangeStartWithWindowsAsync(bool on)
    {
        ConnectionMessage = null;
        bool changed;
        try
        {
            changed = await InTurnAsync(() => _s.StartWithWindows.Set(on));
        }
        catch (Exception e)
        {
            Report(e, "Couldn't change Start with Windows.");
            changed = false;
        }

        if (changed) return;

        _applying = true;
        StartsWithWindows = !on;
        _applying = false;
        ConnectionMessage = "Couldn't change Start with Windows. See the status panel.";
    }

    [RelayCommand]
    private void ToggleConnection() => IsConnectionOpen = !IsConnectionOpen;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task SaveConnectionAsync()
    {
        SaveLabel = "Save";
        if (!PortNumber.TryRead(PortText, out var port))
        {
            ConnectionMessage = PortNumber.Problem;
            return;
        }

        var publicAddress = NullIfBlank(PublicAddress);
        var homeAddress = NullIfBlank(HomeAddress);
        var serverName = NullIfBlank(ServerName);
        if (new[] { publicAddress, homeAddress }.OfType<string>().Any(address => !SharingController.IsUsableAddress(address)))
        {
            ConnectionMessage = "That address can't be used. Enter a name or IP address, like myhome.example.org.";
            return;
        }

        var nameChanged = !string.Equals(serverName, _saved.ServerName, StringComparison.Ordinal);
        try
        {
            _saved = await InTurnAsync(() =>
            {
                _s.Settings.Update(s => s with
                {
                    Sharing = s.Sharing with { PublicAddress = publicAddress, HomeAddress = homeAddress, ServerName = serverName, Port = port },
                });
                return _s.Settings.Load().Sharing;
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Report(e, "Couldn't save the connection settings.");
            ConnectionMessage = ActionFailed;
            return;
        }

        PublicAddress = publicAddress ?? "";
        HomeAddress = homeAddress ?? "";
        ServerName = serverName ?? "";
        PortText = port.ToString(CultureInfo.InvariantCulture);
        RouterSteps = StepsFor(port);
        ApplyStatus();
        ConnectionMessage = SavedNote(_s.Controller.Port is { } running && running != port, nameChanged && _s.Controller.Status == SharingStatus.On);
        SaveLabel = "Saved";
    }

    // The server took its port and name as it started.
    private static string? SavedNote(bool newPort, bool newName) => (newPort, newName) switch
    {
        (true, true) => "Restart sharing to use the new port and library name.",
        (true, false) => "Restart sharing to use the new port.",
        (false, true) => "Restart sharing to use the new library name.",
        _ => null,
    };

    private static string? NullIfBlank(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string[] StepsFor(int port) =>
    [
        "Give this PC a fixed address on your router (DHCP reservation).",
        string.Create(CultureInfo.InvariantCulture, $"Forward TCP port {port} to this PC."),
        "Enter your public address above.",
    ];

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task CheckConnectionAsync()
    {
        if (_checking) return;
        if (_s.Controller.Status != SharingStatus.On)
        {
            CheckResult = SwitchedOnButNotRunning ? "Sharing isn't running, so there's nothing to check." : "Turn sharing on first.";
            return;
        }

        // The check goes to the saved address, so it would say nothing about one that's only typed.
        if (!string.Equals(NullIfBlank(PublicAddress), _saved.PublicAddress, StringComparison.Ordinal) ||
            !string.Equals(PortText.Trim(), _saved.Port.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
        {
            CheckResult = "Save first.";
            return;
        }

        var checkedAddress = PublicAddress;
        var checkedPort = PortText;
        _checking = true;
        CheckResult = Checking;
        string? result;
        try
        {
            result = await Task.Run(() => _s.Controller.CheckConnectionAsync(CancellationToken.None)) switch
            {
                Sharing.CheckResult.Reachable => "Reached this PC. The port forward looks right.",
                Sharing.CheckResult.NoAddress => "Enter a public address first.",
                _ => "No answer. Your router may block this test. If a person's last seen time updates, it works.",
            };
        }
        catch (Exception e)
        {
            Report(e, "Check connection failed.");
            result = ActionFailed;
        }

        _checking = false;
        var sameFields = string.Equals(PublicAddress, checkedAddress, StringComparison.Ordinal) && string.Equals(PortText, checkedPort, StringComparison.Ordinal);
        CheckResult = sameFields ? result : null;
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ReplaceCertificateAsync() => ActAsync(null, async () =>
    {
        ConnectionMessage = null;
        if (!await _dialogs.Confirm(
                "Replace certificate? Everyone needs a new invite.",
                "Replace",
                true))
        {
            return;
        }

        // One turn, so an invite made meanwhile can't carry the old fingerprint or be swept up with the old ones.
        await _turn.WaitAsync();
        try
        {
            if (!await _s.Controller.ReplaceCertificateAsync()) return;

            await Task.Run(CancelPendingInvites);
        }
        finally
        {
            _turn.Release();
        }

        ConnectionMessage = "Certificate replaced. Everyone needs a new invite.";
    });

    // Thread pool. These invites carry the old fingerprint, so they would fail the client's pin.
    private void CancelPendingInvites()
    {
        foreach (var account in _s.People.All()) CancelInvitesOf(account.Id);
    }

    // ---- Watching now ----

    // Any thread, and as often as players report.
    private void OnStreamsChanged()
    {
        if (_open) _watching.Request();
    }

    private void RefreshWatching()
    {
        if (!_open) return;

        var sessions = _s.Streams.Current;
        var shown = Watching.ToDictionary(row => row.Id);
        var rows = sessions.Select(session =>
        {
            var row = shown.GetValueOrDefault(session.Id) ?? new WatchingRow(session);
            row.Apply(session);
            return row;
        }).ToList();
        var gone = shown.Count > rows.Count(row => shown.ContainsKey(row.Id));

        CollectionSync.Sync(Watching, rows);
        OnPropertyChanged(nameof(IsNobodyWatching));

        // Rates move with no event, so while there are rows the next refresh is always due.
        if (rows.Count > 0) _watching.Request();
        if (gone) RowsRemoved?.Invoke(null);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task StopAsync(WatchingRow? row)
    {
        if (row is null || row.Stopping) return;

        row.Stopping = true;
        try
        {
            await Task.Run(() =>
            {
                if (_s.Streams.Stop(row.Id)) _s.Log.Add(SharingEvent.StreamStopped, row.UserId, row.Title);
            });
        }
        catch (Exception e)
        {
            Report(e, "Couldn't stop the stream.");
        }

        RefreshWatching();
        await RefreshAsync();
    }

    // ---- People ----

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ToggleRowAsync(PersonRow? row)
    {
        if (row is null) return Task.CompletedTask;

        row.IsOpen = !row.IsOpen;
        row.Detail = row.IsOpen ? NewDetail(row) : null;
        if (!row.IsOpen) row.Message = null;
        return row.IsOpen ? RefreshAsync() : Task.CompletedTask;
    }

    private PersonDetail NewDetail(PersonRow row)
    {
        var detail = new PersonDetail(row, OnFoldersChosen, OnCanDownloadChosen);
        if (row.Account is { } account) detail.ApplyAccess(account, _folders);
        return detail;
    }

    // Applied at once, on each tick. A reload already under way read the old choice, so it's dropped.
    private void OnFoldersChosen(PersonDetail detail)
    {
        var folders = detail.ChosenFolders;
        _ = WriteAccessAsync(detail.Row, () => _s.Accounts.SetFolders(detail.Row.Id, folders), "Couldn't change the folders.");
    }

    private void OnCanDownloadChosen(PersonDetail detail)
    {
        var allowed = detail.CanDownload;
        _ = WriteAccessAsync(detail.Row, () => _s.Accounts.SetCanDownload(detail.Row.Id, allowed), "Couldn't change downloads.");
    }

    private async Task WriteAccessAsync(PersonRow row, Action write, string failure)
    {
        _query.Discard();
        _accessWrites++;
        try
        {
            await InTurnAsync(write);
        }
        catch (Exception e)
        {
            Report(e, failure);
            row.Message = ActionFailed;
        }

        if (--_accessWrites == 0) await RefreshAsync();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task AddPersonAsync() => ActAsync(null, async () =>
    {
        if (!HasAddress)
        {
            PointAtConnection();
            return;
        }

        var panel = new SharingPanel();
        var folders = _folders.Select(folder => new FolderChoice(folder, false)).ToList();
        panel.Step = new AddPersonStep(folders, step => CreatePersonAsync(panel, step));
        await ShowAsync(panel);
    });

    private async Task CreatePersonAsync(SharingPanel panel, AddPersonStep step)
    {
        var name = step.Name.Trim();
        var folders = step.ChosenFolders;
        step.Message = null;

        Account account;
        try
        {
            account = await InTurnAsync(() => _s.Accounts.AddPerson(name, folders));
        }
        catch (DuplicateNameException)
        {
            step.Message = $"{name} is already on the list.";
            return;
        }
        catch (Exception e)
        {
            Report(e, "Couldn't add the person.");
            step.Message = ActionFailed;
            return;
        }

        // The person exists now, so asking again could only say the name is taken.
        var invite = await TryInviteAsync(account.Id, why => PeopleMessage = $"{name} is added, but no invite was made. {why}");
        if (invite is null)
        {
            panel.Finish();
            return;
        }

        panel.Step = InviteFor(panel, account.Id, name, isOwner: false, invite);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task NearbyDeviceAsync(PersonRow? row) => row is not { CanInvite: true } ? Task.CompletedTask : ActAsync(row, async () =>
    {
        // A code is typed against a running server, and ends with it.
        if (_s.Controller.Status != SharingStatus.On)
        {
            row.Message = "Turn sharing on first.";
            return;
        }

        await ShowAsync(new SharingPanel { Step = NewPairing(row.Id) });
    });

    private PairingStep NewPairing(int userId) => new(_s.Pairing, userId, _s.Time);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task NewInviteAsync(PersonRow? row) => row is not { CanInvite: true } ? Task.CompletedTask : ActAsync(row, async () =>
    {
        if (!HasAddress)
        {
            PointAtConnection();
            return;
        }

        if (await TryInviteAsync(row.Id, why => row.Message = $"No invite was made. {why}") is { } invite) await ShowInviteAsync(row, invite);
    });

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ResetPasswordAsync(PersonRow? row) => row is not { CanResetPassword: true } ? Task.CompletedTask : ActAsync(row, async () =>
    {
        if (!HasAddress)
        {
            PointAtConnection();
            return;
        }

        var question = $"Reset {row.Name}'s password? Their devices sign out until they use the new invite.";
        if (!await _dialogs.Confirm(question, "Reset", true)) return;

        await InTurnAsync(() => _s.Accounts.ResetPassword(row.Id));

        // After the reset, which deletes invites.
        if (await TryInviteAsync(row.Id, why => row.Message = $"The password is reset, but no invite was made. {why}") is { } invite)
            await ShowInviteAsync(row, invite);
    });

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task RenameAsync(PersonRow? row) => row is null ? Task.CompletedTask : ActAsync(row, async () =>
    {
        var panel = new SharingPanel();
        panel.Step = new RenamePersonStep(row.Name, step => SaveRenameAsync(panel, row, step));
        await ShowAsync(panel);
    });

    private async Task SaveRenameAsync(SharingPanel panel, PersonRow row, RenamePersonStep step)
    {
        var name = step.Name.Trim();
        step.Message = null;
        try
        {
            await InTurnAsync(() => _s.Accounts.Rename(row.Id, name));
        }
        catch (DuplicateNameException)
        {
            step.Message = $"{name} is already on the list.";
            return;
        }
        catch (ArgumentException)
        {
            step.Message = "That name can't be used.";
            return;
        }
        catch (Exception e)
        {
            Report(e, "Couldn't rename the account.");
            step.Message = ActionFailed;
            return;
        }

        panel.Finish();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SetPasswordAsync(PersonRow? row) => row is not { IsOwner: true } ? Task.CompletedTask : ActAsync(row, async () =>
    {
        var panel = new SharingPanel();
        panel.Step = new SetPasswordStep(step => SavePasswordAsync(panel, row, step));
        await ShowAsync(panel);
    });

    private async Task SavePasswordAsync(SharingPanel panel, PersonRow row, SetPasswordStep step)
    {
        var password = step.Password;
        if (!string.Equals(password, step.Repeat, StringComparison.Ordinal))
        {
            step.Message = "The two passwords don't match.";
            return;
        }

        step.Message = null;
        try
        {
            await InTurnAsync(() => _s.Accounts.SetOwnerPassword(password));
        }
        catch (PasswordRefusedException e)
        {
            step.Message = e.Failure == RedeemFailure.PasswordTooEasy
                ? FailureText.EasyPassword
                : string.Create(CultureInfo.InvariantCulture, $"A password needs at least {Passwords.MinLength} characters.");
            return;
        }
        catch (Exception e)
        {
            Report(e, "Couldn't save the password.");
            step.Message = ActionFailed;
            return;
        }

        row.Message = "Password set.";
        panel.Finish();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ToggleDisabledAsync(PersonRow? row) => row is not { CanManage: true } ? Task.CompletedTask : ActAsync(row, async () =>
    {
        var disable = !row.IsDisabled;
        var question = $"Disable {row.Name}? They're signed out and their streams stop.";
        if (disable && !await _dialogs.Confirm(question, "Disable", true)) return;

        await InTurnAsync(() => _s.Accounts.Disable(row.Id, disable));
    });

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task RemoveAsync(PersonRow? row) => row is not { CanManage: true } ? Task.CompletedTask : ActAsync(row, async () =>
    {
        var question = $"Remove {row.Name}? Their watch progress and devices are deleted.";
        if (await _dialogs.Confirm(question, "Remove", true)) await InTurnAsync(() => _s.Accounts.Remove(row.Id));
    });

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task SignOutAsync(DeviceRow? device) =>
        device is null ? Task.CompletedTask : ActAsync(People.FirstOrDefault(row => row.Id == device.UserId), () => InTurnAsync(() => _s.Accounts.SignOutDevice(device.Id)));

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task CancelInvitesAsync(PersonRow? row)
    {
        if (row is null) return;

        await ActAsync(row, () => InTurnAsync(() => CancelInvitesOf(row.Id)));
        if (row.IsOwner) RowsRemoved?.Invoke(row);
    }

    // Thread pool.
    private void CancelInvitesOf(int userId)
    {
        foreach (var invite in _s.Invites.Pending(userId)) _s.Invites.Cancel(invite.Id);
    }

    private void PointAtConnection()
    {
        IsConnectionOpen = true;
        ConnectionMessage = NoAddressPrompt;
        ConnectionNeeded?.Invoke();
    }

    /// <returns>The invite, or null after saying through <paramref name="say"/> why there is none.</returns>
    private async Task<string?> TryInviteAsync(int userId, Action<string> say)
    {
        try
        {
            return await InTurnAsync(() => InviteReplacingOlder(userId));
        }
        catch (InvalidOperationException)
        {
            say("The address can't be used. Fix it under Connection, then use New invite.");
            PointAtConnection();
        }
        catch (CryptographicException)
        {
            say("The sharing certificate can't be read. Replace it under Connection, then use New invite.");
            IsConnectionOpen = true;
        }
        catch (Exception e)
        {
            Report(e, "Couldn't make the invite.");
            say(ActionFailed);
        }

        return null;
    }

    // Thread pool. The older ones go only once the new one exists, so a failure leaves them as they were.
    private string InviteReplacingOlder(int userId)
    {
        var older = _s.Invites.Pending(userId);
        var invite = _s.Controller.CreateInvite(userId);
        foreach (var pending in older) _s.Invites.Cancel(pending.Id);
        return invite;
    }

    private async Task ShowInviteAsync(PersonRow row, string invite)
    {
        var panel = new SharingPanel();
        panel.Step = InviteFor(panel, row.Id, row.Name, row.IsOwner, invite);
        await ShowAsync(panel);
    }

    private InviteStep InviteFor(SharingPanel panel, int userId, string name, bool isOwner, string invite)
    {
        Action? nearby = _s.Controller.Status == SharingStatus.On ? () => panel.Step = NewPairing(userId) : null;
        var life = "Works once, for 24 hours. Copy it now. It's shown only once.";
        if (SwitchedOnButNotRunning) life += " Sharing isn't running, so it won't work until sharing starts.";
        else if (_s.Controller.Status != SharingStatus.On) life += " Turn sharing on before it's used.";
        Func<bool>? isLive = InviteString.TryDecode(invite, out var payload) ? () => _s.Invites.Peek(payload.Code) is not null : null;
        return isOwner
            ? new InviteStep("Invite for your other device",
                $"Paste this into ReelCabin on your other PC or scan the code in the phone app. {life}",
                invite, _dialogs.Copy, nearby, isLive, _s.Time)
            : new InviteStep($"Invite for {name}",
                $"Send this to {name} or have them scan the code in the phone app. {life}",
                invite, _dialogs.Copy, nearby, isLive, _s.Time);
    }

    // An invite can't be read back, so it goes when the panel does.
    private async Task ShowAsync(SharingPanel panel)
    {
        try
        {
            await _dialogs.ShowPanel(panel);
        }
        finally
        {
            // A code on show ends with its panel.
            (panel.Step as IDisposable)?.Dispose();
            panel.Step = null;
        }
    }

    // ---- Activity ----

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ShowAllActivityAsync() => ActAsync(null, async () =>
    {
        var rows = await InTurnAsync(() => ReadActivity(_s.People.All(), SharingLog.Cap).Select(e => ActivityRow(e.Entry, e.Name)).ToList());
        await ShowAsync(new SharingPanel { Step = new ActivityStep(rows, _dialogs.SaveTextFile is null ? null : ExportLogAsync) });
    });

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ExportActivityAsync()
    {
        if (_acting || _dialogs.SaveTextFile is null) return;

        _acting = true;
        ActivityMessage = null;
        try
        {
            await ExportLogAsync();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            ActivityMessage = "Couldn't export the log.";
        }
        finally
        {
            _acting = false;
        }
    }

    private async Task<bool> ExportLogAsync()
    {
        if (_dialogs.SaveTextFile is null) return false;

        var today = Local(_s.Time.GetUtcNow().UtcDateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var path = await _dialogs.SaveTextFile("Export sharing log", $"reelcabin-sharing-log-{today}.txt");
        if (string.IsNullOrWhiteSpace(path)) return false;

        try
        {
            await InTurnAsync(() =>
            {
                var lines = ReadActivity(_s.People.All(), SharingLog.Cap)
                    .Select(e => FormatExportLine(e.Entry, e.Name))
                    .ToList();
                File.WriteAllLines(path, lines);
            });
            return true;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Report(e, "Couldn't export the sharing log.");
            throw;
        }
    }

    private string FormatExportLine(SharingLogEntry entry, string? name) =>
        $"{Local(entry.At).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}  {Words(entry, name)}";

    private SharingActivityRow ActivityRow(SharingLogEntry entry, string? name) => new(entry.Id, WhenText(entry.At), Words(entry, name));

    private static string? LinksLine(int files) => files switch
    {
        0 => null,
        1 => "1 file is behind a link and isn't shared. Add its real folder to share it.",
        _ => string.Create(
            CultureInfo.InvariantCulture,
            $"{files} files are behind links and aren't shared. Add their real folders to share them."),
    };

    private static string? FailuresLine(IReadOnlyList<FailedSignIns> failures) => failures.Count == 0
        ? null
        : "Wrong passwords in the last hour: "
          + string.Join(", ", failures.Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.Count} from {f.Address}{(f.Locked ? " (blocked)" : "")}")));

    private static string Words(SharingLogEntry entry, string? name)
    {
        var who = name ?? "Someone";
        var whose = name is null ? "Someone's" : $"{name}'s";
        return entry.Kind switch
        {
            SharingEvent.Joined => $"{who} joined on {entry.Detail}",
            SharingEvent.SignedIn => $"{who} signed in on {entry.Detail}",
            SharingEvent.SignInLocked when name is null => "A sign-in was locked after too many tries",
            SharingEvent.SignInLocked => $"{whose} sign-in was locked after too many tries",
            SharingEvent.StartedWatching => $"{who} started {entry.Detail}",
            SharingEvent.FinishedWatching => $"{who} finished {entry.Detail}",
            SharingEvent.StreamStopped => $"{whose} stream was stopped: {entry.Detail}",
            SharingEvent.SignedOut => $"{whose} {entry.Detail} was signed out",
            SharingEvent.NewAddress => $"{whose} {entry.Detail}",
            SharingEvent.Disabled => $"{who} was disabled",
            SharingEvent.PasswordReset => $"{whose} password was reset",
            SharingEvent.Removed => $"{entry.Detail} was removed",
            SharingEvent.WrongPairingCode => $"Wrong pairing code from {entry.Detail}",
            SharingEvent.Renamed => entry.Detail.Contains(" → ", StringComparison.Ordinal)
                ? entry.Detail.Replace(" → ", " was renamed to ", StringComparison.Ordinal)
                : $"{who} was renamed",
            _ => who,
        };
    }

    // ---- Times ----

    private DateTime Local(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), _s.Time.LocalTimeZone);

    private string WhenText(DateTime utc)
    {
        var when = Local(utc);
        var today = Local(_s.Time.GetUtcNow().UtcDateTime).Date;
        return when.ToString(when.Date == today ? "HH:mm" : "d MMM HH:mm", CultureInfo.InvariantCulture);
    }

    private string SeenText(Account account) => account switch
    {
        { LastSeen: { } at } => SeenAgo(at),
        { Role: AccountRole.Owner } => "This PC",
        { HasPassword: false } => "Hasn't joined yet",
        _ => "Not seen yet",
    };

    private string SeenAgo(DateTime utc) =>
        "Seen " + RelativeTime.Format(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)), _s.Time.GetUtcNow());

    private string DeviceText(Device device) =>
        device.LastAddress is { } address ? $"{DeviceSeen(device)} · {address}" : DeviceSeen(device);

    private string DeviceSeen(Device device) => device.LastSeen is { } at ? SeenAgo(at) : "Not seen yet";

    // ---- Running actions ----

    // One button action at a time: a second press while the first is on its way does nothing. The buttons stay enabled
    // meanwhile, since disabling the focused one would drop the focus.
    private async Task ActAsync(PersonRow? row, Func<Task> action)
    {
        if (_acting) return;

        _acting = true;
        PeopleMessage = null;
        if (row is not null) row.Message = null;
        try
        {
            await action();
        }
        catch (Exception e)
        {
            Report(e, "A sharing action failed.");
            if (row is not null) row.Message = ActionFailed;
            else PeopleMessage = ActionFailed;
        }
        finally
        {
            _acting = false;
        }

        await RefreshAsync();
    }

    // The owner's writes run off the UI thread in the order they were asked for: folder ticks must land in tick order,
    // and an invite must follow the reset before it.
    private async Task<T> InTurnAsync<T>(Func<T> work)
    {
        await _turn.WaitAsync();
        try
        {
            return await Task.Run(work);
        }
        finally
        {
            _turn.Release();
        }
    }

    private Task InTurnAsync(Action work) => InTurnAsync<object?>(() =>
    {
        work();
        return null;
    });

    // The type alone: a message can hold a path.
    private void Report(Exception e, string what)
    {
        Trace.TraceWarning($"{what} {e.GetType().Name}");
        _s.Hub.Log(ActivityLevel.Error, what, BackgroundQuery.FailureHint);
    }

    /// <param name="Row">Where the focus can go if it went with the row.</param>
    private readonly record struct RemovedRow(PersonRow? Row);

    private sealed record PageData(
        IReadOnlyList<Account> Accounts,
        IReadOnlyList<FolderRow> Folders,
        IReadOnlyList<string> Locked,
        IReadOnlyList<FailedSignIns> Failures,
        IReadOnlyDictionary<int, int> PendingInvites,
        List<(SharingLogEntry Entry, string? Name)> Activity,
        Dictionary<int, IReadOnlyList<Device>> Devices,
        SharingSettings Sharing,
        int FilesBehindLinks,
        IReadOnlyList<string> LocalAddresses);
}
