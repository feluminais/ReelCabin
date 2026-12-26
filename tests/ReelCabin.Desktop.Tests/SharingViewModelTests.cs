using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Avalonia.Headless.XUnit;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Library;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Desktop.Sharing;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Server;
using Microsoft.Extensions.DependencyInjection;

namespace ReelCabin.Desktop.Tests;

public sealed class SharingViewModelTests
{
    private const string Address = "media.example.org";

    /// <summary>Stands in for the owner at the dialogs.</summary>
    internal sealed class OwnerAtDialogs
    {
        public List<string> Asked { get; } = [];

        /// <summary>The yes buttons asked with the danger look.</summary>
        public List<string> Dangerous { get; } = [];

        public List<SharingPanel> Panels { get; } = [];

        /// <summary>The port each "Sharing security" was asked for with.</summary>
        public List<int> Guides { get; } = [];

        public bool Answer { get; set; } = true;

        public string? Copied { get; set; }

        public bool CopyFails { get; set; }

        /// <summary>What the owner does while a panel is open. The panel stays "open" until this ends.</summary>
        public Func<SharingPanel, Task>? InPanel { get; set; }

        public Func<Task<string?>>? ConnectToServer { get; set; }

        public Func<string, string, Task<string?>>? SaveTextFile { get; set; }

        public SharingDialogs Dialogs => new(
            (question, yes, danger) =>
            {
                Asked.Add(question);
                if (danger) Dangerous.Add(yes);
                return Task.FromResult(Answer);
            },
            async panel =>
            {
                Panels.Add(panel);
                if (InPanel is { } script) await script(panel);
            },
            text =>
            {
                if (CopyFails) throw new IOException("The clipboard is busy.");
                Copied = text;
                return Task.CompletedTask;
            },
            port =>
            {
                Guides.Add(port);
                return Task.CompletedTask;
            },
            ConnectToServer,
            SaveTextFile);
    }

    [AvaloniaFact]
    public async Task HowSharingWorks_IsAskedForWithTheSavedPort()
    {
        await using var world = new SharingWorld();
        var owner = new OwnerAtDialogs();
        var page = Open(world, owner);
        await Ui.WaitUntil(() => page.IsLoaded);

        await page.ShowGuideCommand.ExecuteAsync(null);

        Assert.Equal([world.Port], owner.Guides);
    }

    private static SharingViewModel Open(SharingWorld world, OwnerAtDialogs? owner = null, TimeProvider? clock = null)
    {
        var page = Build(world, owner, clock);
        page.Opened();
        return page;
    }

    internal static SharingViewModel Build(SharingWorld world, OwnerAtDialogs? owner = null, TimeProvider? clock = null, IOwnerLibrary? library = null)
    {
        world.OpenDatabase();
        var services = world.Services;
        return new SharingViewModel(
            new SharingServices(
                world.Sharing,
                world.Accounts,
                services.GetRequiredService<AccountStore>(),
                services.GetRequiredService<DeviceStore>(),
                services.GetRequiredService<InviteStore>(),
                world.Streams,
                services.GetRequiredService<SharingLog>(),
                services.GetRequiredService<SignInGuard>(),
                library ?? services.GetRequiredService<IOwnerLibrary>(),
                world.Settings,
                services.GetRequiredService<StartWithWindows>(),
                world.Hub,
                clock ?? TimeProvider.System,
                services.GetRequiredService<PairingCodes>(),
                world.Firewall),
            (owner ?? new OwnerAtDialogs()).Dialogs);
    }

    private static async Task<SharingViewModel> OpenLoaded(SharingWorld world, OwnerAtDialogs? owner = null, TimeProvider? clock = null)
    {
        var page = Open(world, owner, clock);
        await Ui.WaitUntil(() => page.IsLoaded);
        return page;
    }

    private static InviteStore Invites(SharingWorld world) => world.Services.GetRequiredService<InviteStore>();

    private static AccountStore People(SharingWorld world) => world.Services.GetRequiredService<AccountStore>();

    private static async Task<PersonRow> RowOf(SharingViewModel page, string name)
    {
        await page.RefreshAsync();
        return page.People.Single(row => row.Name == name);
    }

    private static async Task<PersonRow> OpenRow(SharingViewModel page, string name)
    {
        var row = await RowOf(page, name);
        await page.ToggleRowCommand.ExecuteAsync(row);
        return row;
    }

    // ---- The switch ----

    [AvaloniaFact]
    public async Task Switch_ReflectsController()
    {
        await using var world = new SharingWorld();
        var page = Open(world);
        Assert.False(page.IsOn);

        await world.Sharing.SetOnAsync(true);
        await Ui.WaitUntil(() => page.StatusLine.StartsWith("Sharing on", StringComparison.Ordinal));

        Assert.Equal($"Sharing on port {world.Port}", page.StatusLine);
    }

    [AvaloniaFact]
    public async Task Switch_TurnsSharingOnAndOff()
    {
        await using var world = new SharingWorld();
        var page = Open(world);

        page.IsOn = true;
        await Ui.WaitUntil(() => world.Sharing.Status == SharingStatus.On);

        page.IsOn = false;
        await Ui.WaitUntil(() => world.Sharing.Status == SharingStatus.Off);
        await Ui.WaitUntil(() => page.StatusLine == SharingViewModel.OffLine);
    }

    [AvaloniaFact]
    public async Task Off_SaysSharingIsOff()
    {
        await using var world = new SharingWorld();

        var page = Open(world);

        Assert.Equal("Sharing is off", page.StatusLine);
        Assert.False(page.HasProblem);
    }

    [AvaloniaFact]
    public async Task Failed_ShowsProblem()
    {
        await using var world = new SharingWorld();
        var page = Open(world);
        await File.WriteAllBytesAsync(world.Paths.Certificate, [1, 2, 3], TestContext.Current.CancellationToken);

        page.IsOn = true;
        await Ui.WaitUntil(() => page.HasProblem);

        Assert.Equal(world.Sharing.Problem, page.Problem);
        Assert.False(page.IsOn); // it isn't on, so the switch mustn't say so
    }

    [AvaloniaFact]
    public async Task FailedResume_ShowsTheSwitchOn_SoItCanBeTurnedOff()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { On = true });
        var page = Open(world);
        await File.WriteAllBytesAsync(world.Paths.Certificate, [1, 2, 3], TestContext.Current.CancellationToken);

        await world.Sharing.ResumeAsync();
        await Ui.WaitUntil(() => page.HasProblem);

        Assert.Equal(SharingStatus.Failed, world.Sharing.Status);
        Assert.True(page.IsOn);
        Assert.True(world.Settings.Load().Sharing.On);

        page.IsOn = false;
        await Ui.WaitUntil(() => world.Sharing.Status == SharingStatus.Off);

        Assert.False(world.Settings.Load().Sharing.On); // the next launch stays off
        await Ui.WaitUntil(() => !page.IsOn);
        Assert.False(page.HasProblem);
    }

    [AvaloniaFact]
    public async Task Problem_ShowsWhileOn_AndWhileOff()
    {
        await using var world = new SharingWorld();
        var page = Open(world);
        await world.Sharing.SetOnAsync(true);

        // A file nobody else may open stops the certificate being saved.
        await using (File.Open(world.Paths.Certificate, FileMode.Open, FileAccess.Read, FileShare.None))
            await world.Sharing.ReplaceCertificateAsync();

        await Ui.WaitUntil(() => page.HasProblem);
        Assert.Equal(SharingStatus.On, world.Sharing.Status);
        Assert.Equal(world.Sharing.Problem, page.Problem);

        await world.Sharing.SetOnAsync(false);
        await using (File.Open(world.Paths.Certificate, FileMode.Open, FileAccess.Read, FileShare.None))
            await world.Sharing.ReplaceCertificateAsync();

        await Ui.WaitUntil(() => page.HasProblem);
        Assert.Equal(SharingStatus.Off, world.Sharing.Status);
    }

    [AvaloniaFact]
    public async Task PublicNetwork_ShowsWarning()
    {
        await using var world = new SharingWorld { OnPublicNetwork = true };
        var page = Open(world);

        await world.Sharing.SetOnAsync(true);
        await Ui.WaitUntil(() => page.HasWarning);

        Assert.Equal(world.Sharing.Warning, page.Warning);
    }

    [AvaloniaFact]
    public async Task PublicNetworks_AreOffUntilAllowed_AndTheWarningFollows()
    {
        await using var world = new SharingWorld();
        var page = await OpenLoaded(world);
        Assert.False(page.AllowPublicNetworks);
        Assert.False(page.HasListeningWarning);

        page.AllowPublicNetworks = true;

        await Ui.WaitUntil(() => world.Settings.Load().Sharing.AllowPublicNetworks);
        Assert.Equal("Anyone on a Public network can try to sign in.", page.ListeningWarning);
    }

    [AvaloniaFact]
    public async Task ClosingTheWindow_ShowsTheSavedAnswer_AndCanAskAgain()
    {
        await using var world = new SharingWorld();
        world.Settings.Update(s => s with { Sharing = s.Sharing with { CloseWindow = CloseWhileSharing.HideToTray } });
        var page = await OpenLoaded(world);
        Assert.Equal(CloseWhileSharing.HideToTray, page.SelectedClose.Value);

        page.SelectedClose = SharingViewModel.CloseOptions[0];

        await Ui.WaitUntil(() => world.Settings.Load().Sharing.CloseWindow == CloseWhileSharing.Ask);
    }

    [AvaloniaFact]
    public async Task Firewall_LettingPublicIn_OffersPrivateOnly_WhichFixesIt()
    {
        await using var world = new SharingWorld();
        world.Firewall.State = new FirewallState(FirewallAccess.Allowed, FirewallAccess.Allowed);
        var page = await OpenLoaded(world);
        await Ui.WaitUntil(() => page.HasFirewallProblem);

        Assert.Equal("The firewall lets ReelCabin in on Public networks.", page.FirewallProblem);
        Assert.Equal("Private only", page.FirewallFix);

        await page.FixFirewallCommand.ExecuteAsync(null);

        Assert.Equal([false], world.Firewall.Allowed);
        Assert.False(page.HasFirewallProblem);
    }

    [AvaloniaFact]
    public async Task Firewall_PublicAllowed_IsNoProblem_WhenThePageAllowsPublicNetworks()
    {
        await using var world = new SharingWorld();
        world.Firewall.State = new FirewallState(FirewallAccess.Allowed, FirewallAccess.Allowed);
        world.Settings.Update(s => s with { Sharing = s.Sharing with { AllowPublicNetworks = true } });
        var page = await OpenLoaded(world);
        await Ui.WaitUntil(() => page.Firewall is not null);

        Assert.False(page.HasFirewallProblem);
    }

    [AvaloniaFact]
    public async Task Firewall_BlockingPrivate_OffersAllow()
    {
        await using var world = new SharingWorld();
        world.Firewall.State = new FirewallState(FirewallAccess.Blocked, FirewallAccess.Blocked);
        var page = await OpenLoaded(world);
        await Ui.WaitUntil(() => page.HasFirewallProblem);

        Assert.Equal("The firewall blocks ReelCabin on Private networks.", page.FirewallProblem);
        Assert.Equal("Allow", page.FirewallFix);
    }

    [AvaloniaFact]
    public async Task Firewall_NoRule_IsAProblemOnlyWhileSharingIsOn()
    {
        await using var world = new SharingWorld();
        world.Firewall.State = new FirewallState(FirewallAccess.NoRule, FirewallAccess.NoRule);
        world.Firewall.Consents = false;
        var page = await OpenLoaded(world);
        await Ui.WaitUntil(() => page.Firewall is not null);
        Assert.False(page.HasFirewallProblem);

        page.IsOn = true;
        await Ui.WaitUntil(() => world.Sharing.Status == SharingStatus.On);

        await Ui.WaitUntil(() => page.HasFirewallProblem);
        Assert.Equal("The firewall blocks ReelCabin on Private networks.", page.FirewallProblem);
    }

    [AvaloniaFact]
    public async Task TurningOn_WithNoRule_AddsAPrivateRuleFirst()
    {
        await using var world = new SharingWorld();
        world.Firewall.State = new FirewallState(FirewallAccess.NoRule, FirewallAccess.NoRule);
        var page = await OpenLoaded(world);

        page.IsOn = true;
        await Ui.WaitUntil(() => world.Sharing.Status == SharingStatus.On);

        Assert.Equal([false], world.Firewall.Allowed);
        await Ui.WaitUntil(() => page.Firewall?.Private == FirewallAccess.Allowed);
        Assert.False(page.HasFirewallProblem);
    }

    [AvaloniaFact]
    public async Task TurningOn_WithARule_LeavesTheFirewallAlone()
    {
        await using var world = new SharingWorld();
        world.Firewall.State = new FirewallState(FirewallAccess.Allowed, FirewallAccess.Blocked);
        var page = await OpenLoaded(world);

        page.IsOn = true;
        await Ui.WaitUntil(() => world.Sharing.Status == SharingStatus.On);

        Assert.Empty(world.Firewall.Allowed);
    }

    [AvaloniaFact]
    public async Task Firewall_ChangeFails_SaysSoAndLogs()
    {
        await using var world = new SharingWorld();
        world.Firewall.State = new FirewallState(FirewallAccess.Blocked, FirewallAccess.NoRule);
        world.Firewall.Failure = new InvalidOperationException("netsh failed with exit code 1.");
        var page = await OpenLoaded(world);
        await Ui.WaitUntil(() => page.HasFirewallProblem);

        await page.FixFirewallCommand.ExecuteAsync(null);

        Assert.Equal("That didn't work. See the status panel.", page.FirewallMessage);
        Assert.Contains(world.Hub.Recent, e => e.Message == "Couldn't change the firewall rules.");
        Assert.True(page.HasFirewallProblem);

        world.Firewall.State = new FirewallState(FirewallAccess.Allowed, FirewallAccess.NoRule); // fixed in Windows' settings
        await page.RefreshFirewallAsync();

        Assert.Null(page.FirewallMessage);
    }

    [AvaloniaFact]
    public async Task OpenFirewallSettings_OpensThem()
    {
        await using var world = new SharingWorld();
        var page = await OpenLoaded(world);

        page.OpenFirewallSettingsCommand.Execute(null);

        Assert.Equal(1, world.Firewall.SettingsOpened);
    }

    [AvaloniaFact]
    public async Task On_ShowsTheAddressAndWhoIsWatching()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { PublicAddress = Address });
        var page = await OpenLoaded(world);
        await world.Sharing.SetOnAsync(true);
        await Ui.WaitUntil(() => page.StatusLine.StartsWith("Sharing on", StringComparison.Ordinal));

        world.OpenStream();

        await Ui.WaitUntil(() => page.StatusDetail.Contains("1 watching", StringComparison.Ordinal));
        Assert.Contains(Address, page.StatusDetail);
    }

    [AvaloniaTheory]
    [InlineData(0, null)]
    [InlineData(1, "1 file is behind a link")]
    [InlineData(3, "3 files are behind links")]
    public async Task FilesBehindLinks_AreCountedOnThePage(int files, string? expected)
    {
        await using var world = new SharingWorld();
        var page = Build(world, library: new FakeLibrary { LinkedFiles = files });
        page.Opened();
        await Ui.WaitUntil(() => page.IsLoaded);

        Assert.Equal(expected is not null, page.HasLinksNote);
        if (expected is not null) Assert.StartsWith(expected, page.LinksNote, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task TurningOff_WithSomeoneWatching_Asks()
    {
        await using var world = new SharingWorld();
        var owner = new OwnerAtDialogs { Answer = false };
        var page = Open(world, owner);
        await world.Sharing.SetOnAsync(true);
        await Ui.WaitUntil(() => page.StatusLine.StartsWith("Sharing on", StringComparison.Ordinal));
        world.OpenStream();

        page.IsOn = false;
        await Ui.WaitUntil(() => owner.Asked.Count == 1);
        await Ui.WaitUntil(() => page.StatusLine.StartsWith("Sharing on", StringComparison.Ordinal));

        Assert.Equal(SharingStatus.On, world.Sharing.Status);
        Assert.Contains("stop 1 stream", owner.Asked[0]);
    }

    // ---- Watching now ----

    [AvaloniaFact]
    public async Task WatchingNow_EmptyState()
    {
        await using var world = new SharingWorld();

        var page = Open(world);

        Assert.Empty(page.Watching);
        Assert.True(page.IsNobodyWatching);
        Assert.Equal("Nobody is watching.", page.NobodyWatching);
    }

    [AvaloniaFact]
    public async Task WatchingNow_UpdatesFromRegistry()
    {
        await using var world = new SharingWorld();
        var clock = new ManualClock();
        var page = Open(world, clock: clock);

        var lease = world.OpenStream();
        await Ui.WaitUntil(() => page.Watching.Count == 1);

        var row = page.Watching[0];
        Assert.False(page.IsNobodyWatching);
        Assert.Equal("Anna", row.Person);
        Assert.Equal("Phone", row.Device);
        Assert.Equal("Movie", row.Title);

        var session = world.Streams.Current[0];
        await Task.Run(() => world.Streams.Heartbeat(session.DeviceId, session.FileId, 725, 5400));
        clock.Advance(TimeSpan.FromSeconds(1)); // the page refreshes Watching now at most once a second
        await Ui.WaitUntil(() => row.Position == "12:05 of 1:30:00");

        world.Streams.Close(lease.Session);
        clock.Advance(TimeSpan.FromSeconds(1));
        await Ui.WaitUntil(() => page.Watching.Count == 0);
        Assert.True(page.IsNobodyWatching);
    }

    [AvaloniaFact]
    public async Task WatchingNow_ADownload_SaysDownloading()
    {
        await using var world = new SharingWorld();
        var page = Open(world);

        world.OpenStream(isDownload: true);

        await Ui.WaitUntil(() => page.Watching.Count == 1);
        Assert.Equal("Downloading", page.Watching[0].Position);
    }

    [AvaloniaFact]
    public async Task WatchingNow_ALowerQuality_NamesIt()
    {
        await using var world = new SharingWorld();
        var page = Open(world);

        world.OpenStream(quality: "720p");

        await Ui.WaitUntil(() => page.Watching.Count == 1);
        Assert.Equal("0:00 · 720p", page.Watching[0].Position);
    }

    [AvaloniaFact]
    public async Task WatchingNow_RegistryBurst_RefreshesOnceASecond()
    {
        await using var world = new SharingWorld();
        var clock = new ManualClock();
        var page = Open(world, clock: clock);
        world.OpenStream();
        await Ui.WaitUntil(() => page.Watching.Count == 1);
        var row = page.Watching[0];
        var session = world.Streams.Current[0];

        for (var position = 1; position <= 90; position++) world.Streams.Heartbeat(session.DeviceId, session.FileId, position, 0);
        Ui.Flush();
        Assert.Equal("0:00", row.Position); // nothing moves until the second is up

        clock.Advance(TimeSpan.FromSeconds(1));
        Ui.Flush();
        Assert.Equal("1:30", row.Position);
    }

    [AvaloniaFact]
    public async Task WatchingNow_SpeedMoves_WithNoEvent()
    {
        await using var world = new SharingWorld();
        var clock = new ManualClock();
        var page = Open(world, clock: clock);
        var lease = world.OpenStream();
        await Ui.WaitUntil(() => page.Watching.Count == 1);

        world.Streams.AddBytes(lease.Session, 1_000_000);
        clock.Advance(TimeSpan.FromSeconds(1));
        Ui.Flush();

        Assert.Equal("8.0 Mbit/s", page.Watching[0].Speed);
    }

    [AvaloniaFact]
    public async Task WatchingNow_StopsTicking_OnceThePageCloses()
    {
        await using var world = new SharingWorld();
        var clock = new ManualClock();
        var page = Open(world, clock: clock);
        world.OpenStream();
        await Ui.WaitUntil(() => page.Watching.Count == 1);

        page.Closed();
        clock.Advance(TimeSpan.FromSeconds(1));
        Ui.Flush();

        Assert.Equal(0, clock.PendingTimers);
    }

    [AvaloniaFact]
    public async Task Stop_CallsRegistry()
    {
        await using var world = new SharingWorld();
        var page = await OpenLoaded(world);
        world.OpenStream();
        await Ui.WaitUntil(() => page.Watching.Count == 1);

        await page.StopCommand.ExecuteAsync(page.Watching[0]);

        Assert.Empty(world.Streams.Current);
        await Ui.WaitUntil(() => page.Watching.Count == 0);
        await page.RefreshAsync();
        Assert.Contains(page.Activity, row => row.Text == "Anna's stream was stopped: Movie");
    }

    [AvaloniaFact]
    public async Task Stop_StreamAlreadyGone_LogsNothing()
    {
        await using var world = new SharingWorld();
        var page = await OpenLoaded(world);
        var lease = world.OpenStream();
        await Ui.WaitUntil(() => page.Watching.Count == 1);
        var row = page.Watching[0];
        world.Streams.Close(lease.Session);

        await page.StopCommand.ExecuteAsync(row);

        await page.RefreshAsync();
        Assert.DoesNotContain(page.Activity, line => line.Text.Contains("stopped", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Stop_SecondPress_LogsOnce()
    {
        await using var world = new SharingWorld();
        var page = await OpenLoaded(world);
        world.OpenStream();
        await Ui.WaitUntil(() => page.Watching.Count == 1);
        var row = page.Watching[0];

        await Task.WhenAll(page.StopCommand.ExecuteAsync(row), page.StopCommand.ExecuteAsync(row));

        await page.RefreshAsync();
        Assert.Single(page.Activity, line => line.Text.Contains("stopped", StringComparison.Ordinal));
    }

    // ---- This PC's own addresses ----

    [AvaloniaFact]
    public async Task OnANetwork_AnInviteNeedsNothingTyped_AndThePageShowsTheAddress()
    {
        await using var world = new SharingWorld();
        world.LocalAddresses = ["192.168.1.20", "10.0.0.5"];
        await world.Sharing.SetOnAsync(true);
        var owner = new OwnerAtDialogs();
        string? invite = null;
        owner.InPanel = async panel =>
        {
            var step = (AddPersonStep)panel.Step!;
            step.Name = "Anna";
            await step.CreateCommand.ExecuteAsync(null);
            invite = ((InviteStep)panel.Step!).Invite;
        };
        var page = await OpenLoaded(world, owner);

        Assert.Equal("On your network: 192.168.1.20, 10.0.0.5", page.LocalAddressNote);
        Assert.StartsWith("192.168.1.20 · ", page.StatusDetail, StringComparison.Ordinal);

        await page.AddPersonCommand.ExecuteAsync(null);

        Assert.StartsWith("mb1-", invite);
        Assert.False(page.IsConnectionOpen);
    }

    [AvaloniaFact]
    public async Task ATypedAddress_IsShownAheadOfThisPcsOwn()
    {
        await using var world = new SharingWorld();
        world.LocalAddresses = ["192.168.1.20"];
        world.SetSharing(s => s with { PublicAddress = Address });
        await world.Sharing.SetOnAsync(true);

        var page = await OpenLoaded(world);

        Assert.StartsWith($"{Address} · ", page.StatusDetail, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task OffAnyNetwork_ThePageShowsNoLocalAddress()
    {
        await using var world = new SharingWorld();

        var page = await OpenLoaded(world);

        Assert.Null(page.LocalAddressNote);
        Assert.False(page.HasLocalAddressNote);
    }

    // ---- People ----

    [AvaloniaFact]
    public async Task AddPerson_ShowsInviteOnce_WithCopy()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { PublicAddress = Address });
        string? invite = null;
        var owner = new OwnerAtDialogs();
        owner.InPanel = async panel =>
        {
            var step = Assert.IsType<AddPersonStep>(panel.Step);
            step.Name = "Anna";
            await step.CreateCommand.ExecuteAsync(null);

            var shown = Assert.IsType<InviteStep>(panel.Step);
            invite = shown.Invite;
            await shown.CopyCommand.ExecuteAsync(null);
            Assert.Equal("Copied", shown.CopyLabel);
        };
        var page = await OpenLoaded(world, owner);

        await page.AddPersonCommand.ExecuteAsync(null);

        Assert.StartsWith("mb1-", invite);
        Assert.Equal(invite, owner.Copied);
        var panel = Assert.Single(owner.Panels);
        Assert.Null(panel.Step); // the code exists in no other place, so it goes with the panel
        Assert.Contains(page.People, row => row.Name == "Anna");
    }

    [AvaloniaFact]
    public async Task AddPerson_CopyFails_SaysSo()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { PublicAddress = Address });
        string? said = null;
        var owner = new OwnerAtDialogs { CopyFails = true };
        owner.InPanel = async panel =>
        {
            var step = (AddPersonStep)panel.Step!;
            step.Name = "Anna";
            await step.CreateCommand.ExecuteAsync(null);
            var shown = (InviteStep)panel.Step!;
            await shown.CopyCommand.ExecuteAsync(null);
            said = shown.Message;
        };
        var page = await OpenLoaded(world, owner);

        await page.AddPersonCommand.ExecuteAsync(null);

        Assert.Contains("Ctrl+C", said);
    }

    [AvaloniaFact]
    public async Task AddPerson_WithChosenFolders_LimitsTheAccount()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { PublicAddress = Address });
        var movies = world.AddFolder("Movies");
        world.AddFolder("Shows");
        var owner = new OwnerAtDialogs();
        owner.InPanel = async panel =>
        {
            var step = (AddPersonStep)panel.Step!;
            step.Name = "Anna";
            step.AllFolders = false;
            step.Folders.Single(f => f.Id == movies).IsChecked = true;
            await step.CreateCommand.ExecuteAsync(null);
        };
        var page = await OpenLoaded(world, owner);

        await page.AddPersonCommand.ExecuteAsync(null);

        Assert.Equal([movies], People(world).ByName("Anna")!.FolderIds);
        Assert.Equal("1 folder", (await RowOf(page, "Anna")).Access);
    }

    [AvaloniaFact]
    public async Task AddPerson_DuplicateName_ShowsMessage()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { PublicAddress = Address });
        world.Accounts.AddPerson("Анна", null);
        string? said = null;
        var owner = new OwnerAtDialogs();
        owner.InPanel = async panel =>
        {
            var step = (AddPersonStep)panel.Step!;
            step.Name = "АННА";
            await step.CreateCommand.ExecuteAsync(null);
            said = step.Message;
            Assert.IsType<AddPersonStep>(panel.Step); // still asking, so another name can go in
        };
        var page = await OpenLoaded(world, owner);

        await page.AddPersonCommand.ExecuteAsync(null);

        Assert.Contains("АННА", said);
        Assert.Equal(2, People(world).All().Count);
    }

    [AvaloniaFact]
    public async Task AddPerson_WithNoAddress_PointsAtConnection()
    {
        await using var world = new SharingWorld();
        var owner = new OwnerAtDialogs();
        var page = await OpenLoaded(world, owner);
        var pointed = 0;
        page.ConnectionNeeded += () => pointed++;

        await page.AddPersonCommand.ExecuteAsync(null);

        Assert.True(page.IsConnectionOpen);
        Assert.Equal(1, pointed);
        Assert.Contains("address", page.ConnectionMessage);
        Assert.Empty(owner.Panels); // nothing asked for a name it couldn't use
        Assert.Single(People(world).All());
    }

    [AvaloniaFact]
    public async Task AddPerson_UnusableAddress_KeepsThePerson_AndPointsAtConnection()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { PublicAddress = "http://" });
        var owner = new OwnerAtDialogs();
        owner.InPanel = async panel =>
        {
            var step = (AddPersonStep)panel.Step!;
            step.Name = "Anna";
            await step.CreateCommand.ExecuteAsync(null);
        };
        var page = await OpenLoaded(world, owner);

        await page.AddPersonCommand.ExecuteAsync(null);

        Assert.Contains("New invite", page.PeopleMessage);
        Assert.True(page.IsConnectionOpen);
        Assert.NotNull(People(world).ByName("Anna"));
    }

    [AvaloniaFact]
    public async Task NewInvite_UnreadableCertificate_SaysSo()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { PublicAddress = Address });
        world.Accounts.AddPerson("Anna", null);
        await File.WriteAllBytesAsync(world.Paths.Certificate, [1, 2, 3], TestContext.Current.CancellationToken);
        var owner = new OwnerAtDialogs();
        var page = await OpenLoaded(world, owner);
        var row = await OpenRow(page, "Anna");

        await page.NewInviteCommand.ExecuteAsync(row);

        Assert.Contains("certificate", row.Message);
        Assert.Empty(owner.Panels);
    }

    [AvaloniaFact]
    public async Task Row_ShowsFolderSummary()
    {
        await using var world = new SharingWorld();
        var movies = world.AddFolder("Movies");
        var shows = world.AddFolder("Shows");
        world.Accounts.AddPerson("All", null);
        world.Accounts.AddPerson("One", [movies]);
        world.Accounts.AddPerson("Two", [movies, shows]);
        world.Accounts.AddPerson("None", []);

        var page = await OpenLoaded(world);

        Assert.Equal("All folders", (await RowOf(page, "All")).Access);
        Assert.Equal("1 folder", (await RowOf(page, "One")).Access);
        Assert.Equal("2 folders", (await RowOf(page, "Two")).Access);
        Assert.Equal("No folders", (await RowOf(page, "None")).Access);
    }

    [AvaloniaFact]
    public async Task Row_KeepsItsObject_AcrossARefresh()
    {
        await using var world = new SharingWorld();
        world.Accounts.AddPerson("Anna", null);
        var page = await OpenLoaded(world);
        var row = await RowOf(page, "Anna");

        world.Accounts.AddPerson("Boris", null);
        await page.RefreshAsync();

        Assert.Same(row, page.People.Single(r => r.Name == "Anna")); // a focused button in the row stays
        Assert.Equal(3, page.People.Count);
    }

    [AvaloniaFact]
    public async Task Row_NeverJoined_SaysSo_AndLastSeenFollowsTheAccount()
    {
        await using var world = new SharingWorld();
        var anna = world.Accounts.AddPerson("Anna", null);
        var page = await OpenLoaded(world);

        Assert.Equal("Hasn't joined yet", (await RowOf(page, "Anna")).Seen);

        People(world).Touch(anna.Id);

        Assert.Equal("Seen just now", (await RowOf(page, "Anna")).Seen);
    }

    [AvaloniaFact]
    public async Task Folders_Change_AppliesAtOnce()
    {
        await using var world = new SharingWorld();
        var movies = world.AddFolder("Movies");
        var shows = world.AddFolder("Shows");
        var anna = world.Accounts.AddPerson("Anna", null);
        var page = await OpenLoaded(world);
        var row = await OpenRow(page, "Anna");
        var changes = new List<int>();
        world.Accounts.AccessChanged += changes.Add;

        // Leaving "All folders" keeps what the person could see, so nothing vanishes until a folder is unticked.
        row.Detail!.AllFolders = false;
        await Ui.WaitUntil(() => People(world).Get(anna.Id)!.FolderIds is not null);
        Assert.Equal([movies, shows], People(world).Get(anna.Id)!.FolderIds);

        row.Detail.Folders.Single(f => f.Id == shows).IsChecked = false;
        await Ui.WaitUntil(() => People(world).Get(anna.Id)!.FolderIds is { Count: 1 });
        await Ui.WaitUntil(() => row.Access == "1 folder");

        Assert.Equal([movies], People(world).Get(anna.Id)!.FolderIds);
        Assert.Equal([anna.Id, anna.Id], changes); // through AccountService, so streams lose what the person lost

        row.Detail.AllFolders = true;
        await Ui.WaitUntil(() => People(world).Get(anna.Id)!.FolderIds is null);
    }

    [AvaloniaFact]
    public async Task Folders_QuickChanges_LandInOrder()
    {
        await using var world = new SharingWorld();
        var ids = Enumerable.Range(0, 6).Select(i => world.AddFolder($"Folder {i}")).ToList();
        var anna = world.Accounts.AddPerson("Anna", ids);
        var page = await OpenLoaded(world);
        var row = await OpenRow(page, "Anna");

        foreach (var folder in row.Detail!.Folders) folder.IsChecked = false;

        await Ui.WaitUntil(() => People(world).Get(anna.Id)!.FolderIds is { Count: 0 });
        await Ui.WaitUntil(() => row.Access == "No folders");
        Assert.All(row.Detail.Folders, folder => Assert.False(folder.IsChecked));
    }

    [AvaloniaFact]
    public async Task CanDownload_LoadsAndSaves()
    {
        await using var world = new SharingWorld();
        var anna = world.Accounts.AddPerson("Anna", null);
        var sam = world.Accounts.AddPerson("Sam", null);
        world.Accounts.SetCanDownload(sam.Id, false);
        var page = await OpenLoaded(world);
        var annaRow = await OpenRow(page, "Anna");
        var samRow = await OpenRow(page, "Sam");

        Assert.True(annaRow.Detail!.CanDownload);
        Assert.False(samRow.Detail!.CanDownload);

        annaRow.Detail.CanDownload = false;
        samRow.Detail.CanDownload = true;
        await Ui.WaitUntil(() => !People(world).Get(anna.Id)!.CanDownload && People(world).Get(sam.Id)!.CanDownload);

        await page.RefreshAsync();
        Assert.False(annaRow.Detail.CanDownload);
        Assert.True(samRow.Detail.CanDownload);
    }

    [AvaloniaFact]
    public async Task Remove_ConfirmNamesProgressLoss()
    {
        await using var world = new SharingWorld();
        var anna = world.Accounts.AddPerson("Anna", null);
        var owner = new OwnerAtDialogs { Answer = false };
        var page = await OpenLoaded(world, owner);
        var row = await OpenRow(page, "Anna");

        await page.RemoveCommand.ExecuteAsync(row);

        var question = Assert.Single(owner.Asked);
        Assert.Contains("Anna", question);
        Assert.Contains("progress", question);
        Assert.NotNull(People(world).Get(anna.Id));

        owner.Answer = true;
        await page.RemoveCommand.ExecuteAsync(row);

        Assert.Null(People(world).Get(anna.Id));
        Assert.DoesNotContain(page.People, r => r.Name == "Anna");
    }

    [AvaloniaFact]
    public async Task Remove_FocusedRow_NamesTheNextRow()
    {
        await using var world = new SharingWorld();
        world.Accounts.AddPerson("Anna", null);
        world.Accounts.AddPerson("Boris", null);
        var page = await OpenLoaded(world);
        var row = await OpenRow(page, "Anna");
        PersonRow? next = null;
        page.RowsRemoved += near => next = near;

        await page.RemoveCommand.ExecuteAsync(row);

        Assert.Equal("Boris", next?.Name);
    }

    [AvaloniaFact]
    public async Task Disable_Confirms()
    {
        await using var world = new SharingWorld();
        var anna = world.Accounts.AddPerson("Anna", null);
        var owner = new OwnerAtDialogs { Answer = false };
        var page = await OpenLoaded(world, owner);
        var row = await OpenRow(page, "Anna");
        Assert.Equal("Disable", row.DisableLabel);

        await page.ToggleDisabledCommand.ExecuteAsync(row);

        var question = Assert.Single(owner.Asked);
        Assert.Contains("Anna", question);
        Assert.Contains("signed out", question);
        Assert.False(People(world).Get(anna.Id)!.Disabled);

        owner.Answer = true;
        await page.ToggleDisabledCommand.ExecuteAsync(row);

        Assert.True(People(world).Get(anna.Id)!.Disabled);
        Assert.True(row.IsDisabled);
        Assert.Equal("Enable", row.DisableLabel);
        Assert.False(row.CanInvite); // an invite would fail for a disabled account

        await page.ToggleDisabledCommand.ExecuteAsync(row);

        Assert.False(People(world).Get(anna.Id)!.Disabled);
        Assert.Equal(2, owner.Asked.Count); // undoing the ban asks nothing
    }

    [AvaloniaFact]
    public async Task ResetPassword_ShowsNewInvite()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { HomeAddress = "192.168.1.20" });
        var device = world.NewDevice();
        Invites(world).Create(device.Device.UserId);
        var owner = new OwnerAtDialogs();
        var page = await OpenLoaded(world, owner);
        var row = await OpenRow(page, "Anna");

        await page.ResetPasswordCommand.ExecuteAsync(row);

        Assert.Contains("Anna", Assert.Single(owner.Asked));
        Assert.Single(owner.Panels);
        // The reset deletes invites, so the one it shows is made after it.
        Assert.Single(Invites(world).Pending(device.Device.UserId));
        Assert.Empty(world.Services.GetRequiredService<DeviceStore>().ForUser(device.Device.UserId));
    }

    [AvaloniaFact]
    public async Task ResetPassword_WithNoAddress_PointsAtConnection_BeforeResetting()
    {
        await using var world = new SharingWorld();
        var device = world.NewDevice();
        var owner = new OwnerAtDialogs();
        var page = await OpenLoaded(world, owner);
        var row = await OpenRow(page, "Anna");

        await page.ResetPasswordCommand.ExecuteAsync(row);

        Assert.True(page.IsConnectionOpen);
        Assert.Empty(owner.Asked);
        Assert.Single(world.Services.GetRequiredService<DeviceStore>().ForUser(device.Device.UserId));
    }

    [AvaloniaFact]
    public async Task NewInvite_ShowsInvite()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { PublicAddress = Address });
        var anna = world.Accounts.AddPerson("Anna", null);
        var owner = new OwnerAtDialogs();
        owner.InPanel = panel =>
        {
            Assert.StartsWith("mb1-", Assert.IsType<InviteStep>(panel.Step).Invite);
            return Task.CompletedTask;
        };
        var page = await OpenLoaded(world, owner);
        var row = await OpenRow(page, "Anna");

        await page.NewInviteCommand.ExecuteAsync(row);

        Assert.Single(owner.Panels);
        Assert.Single(Invites(world).Pending(anna.Id));
    }

    [AvaloniaFact]
    public async Task NewInvite_ReplacesOlderPendingInvites()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { PublicAddress = Address });
        var anna = world.Accounts.AddPerson("Anna", null);
        var older = Invites(world).Create(anna.Id);
        Invites(world).Create(anna.Id);
        var page = await OpenLoaded(world);
        var row = await OpenRow(page, "Anna");

        await page.NewInviteCommand.ExecuteAsync(row);

        Assert.Single(Invites(world).Pending(anna.Id));
        Assert.Null(Invites(world).Peek(older));
    }

    [AvaloniaFact]
    public async Task NewInvite_Fails_KeepsOlderInvites()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { PublicAddress = "http://" });
        var anna = world.Accounts.AddPerson("Anna", null);
        Invites(world).Create(anna.Id);
        var page = await OpenLoaded(world);
        var row = await OpenRow(page, "Anna");

        await page.NewInviteCommand.ExecuteAsync(row);

        Assert.Single(Invites(world).Pending(anna.Id));
    }

    [AvaloniaFact]
    public async Task NewInvite_WithNoAddress_PointsAtConnection()
    {
        await using var world = new SharingWorld();
        var anna = world.Accounts.AddPerson("Anna", null);
        var owner = new OwnerAtDialogs();
        var page = await OpenLoaded(world, owner);
        var row = await OpenRow(page, "Anna");

        await page.NewInviteCommand.ExecuteAsync(row);

        Assert.True(page.IsConnectionOpen);
        Assert.Empty(owner.Panels);
        Assert.Empty(Invites(world).Pending(anna.Id));
    }

    [AvaloniaFact]
    public async Task Invite_WithSharingOff_SaysItWaitsForSharing_AndNotOnceItsOn()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { PublicAddress = Address });
        world.Accounts.AddPerson("Anna", null);
        string? note = null;
        var owner = new OwnerAtDialogs();
        owner.InPanel = panel =>
        {
            note = ((InviteStep)panel.Step!).Note;
            return Task.CompletedTask;
        };
        var page = await OpenLoaded(world, owner);
        var row = await OpenRow(page, "Anna");

        await page.NewInviteCommand.ExecuteAsync(row);
        Assert.Contains("Turn sharing on", note);

        await world.Sharing.SetOnAsync(true);
        await page.NewInviteCommand.ExecuteAsync(row);
        Assert.DoesNotContain("Turn sharing on", note);
    }

    [AvaloniaFact]
    public async Task Row_ShowsPendingInvites_AndCancelClearsThem_OnEveryRow()
    {
        await using var world = new SharingWorld();
        var anna = world.Accounts.AddPerson("Anna", null);
        Invites(world).Create(anna.Id);
        Invites(world).Create(anna.Id);
        Invites(world).Create(LibraryDatabase.OwnerId);
        var page = await OpenLoaded(world);
        var row = await OpenRow(page, "Anna");
        var ownerRow = page.People[0];

        Assert.Equal("2 invites pending", row.PendingInvites);
        Assert.Equal("1 invite pending", ownerRow.PendingInvites);

        await page.CancelInvitesCommand.ExecuteAsync(row);
        await page.CancelInvitesCommand.ExecuteAsync(ownerRow);

        Assert.Empty(Invites(world).Pending(anna.Id));
        Assert.Empty(Invites(world).Pending(LibraryDatabase.OwnerId));
        Assert.False(row.HasPendingInvites);
        Assert.False(ownerRow.HasPendingInvites);
    }

    [AvaloniaFact]
    public async Task Row_ClosingClearsItsMessage()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { PublicAddress = "http://" });
        world.Accounts.AddPerson("Anna", null);
        var page = await OpenLoaded(world);
        var row = await OpenRow(page, "Anna");
        await page.NewInviteCommand.ExecuteAsync(row);
        Assert.True(row.HasMessage);

        await page.ToggleRowCommand.ExecuteAsync(row);

        Assert.False(row.HasMessage);
    }

    [AvaloniaFact]
    public async Task OwnerRow_ListsTheirDevices_AndSignsThemOut()
    {
        await using var world = new SharingWorld();
        var devices = world.Services.GetRequiredService<DeviceStore>();
        var page = await OpenLoaded(world);
        await page.ToggleRowCommand.ExecuteAsync(page.People[0]);
        var row = page.People[0];
        await Ui.WaitUntil(() => row.Detail!.DevicesLoaded);
        Assert.False(row.Detail!.ShowsDevices); // none, so nothing to list
        Assert.False(row.Detail.HasNoDevices);

        devices.Issue(LibraryDatabase.OwnerId, "Laptop", "198.51.100.2");
        await page.RefreshAsync();
        Assert.True(row.Detail.ShowsDevices);

        await page.SignOutCommand.ExecuteAsync(row.Detail.Devices[0]);

        Assert.Empty(devices.ForUser(LibraryDatabase.OwnerId));
        Assert.False(row.Detail.ShowsDevices);
    }

    [AvaloniaFact]
    public async Task OwnerRow_HasNoDisableRemoveFoldersOrReset()
    {
        await using var world = new SharingWorld();
        world.Accounts.AddPerson("Anna", null);
        var owner = new OwnerAtDialogs();
        var page = await OpenLoaded(world, owner);
        var row = page.People[0];

        Assert.True(row.IsOwner); // listed first, whatever the names sort to
        Assert.False(row.CanManage);
        Assert.False(row.CanResetPassword);
        Assert.True(row.CanInvite);

        await page.ToggleDisabledCommand.ExecuteAsync(row);
        await page.RemoveCommand.ExecuteAsync(row);
        await page.ResetPasswordCommand.ExecuteAsync(row);

        Assert.Empty(owner.Asked);
        Assert.NotNull(People(world).Get(LibraryDatabase.OwnerId));
        Assert.True(page.People.Single(r => r.Name == "Anna").CanManage);
    }

    [AvaloniaFact]
    public void AddStep_StaysOpenWhileItRuns_AndSaysSo()
    {
        var running = new TaskCompletionSource();
        var panel = new SharingPanel();
        var step = new AddPersonStep([], _ => running.Task) { Name = "Anna" };
        panel.Step = step;

        var create = step.CreateCommand.ExecuteAsync(null);

        Assert.Equal("Adding…", step.AddLabel);
        Assert.False(panel.MayClose());

        running.SetResult();
        create.GetAwaiter().GetResult();

        Assert.Equal("Add", step.AddLabel);
        Assert.True(panel.MayClose());
    }

    [AvaloniaFact]
    public void PasswordStep_StaysOpenWhileItRuns_AndSaysSo()
    {
        var running = new TaskCompletionSource();
        var panel = new SharingPanel();
        var step = new SetPasswordStep(_ => running.Task);
        panel.Step = step;

        var save = step.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Saving…", step.SaveLabel);
        Assert.False(panel.MayClose());

        running.SetResult();
        save.GetAwaiter().GetResult();

        Assert.True(panel.MayClose());
    }

    [AvaloniaFact]
    public async Task Invite_NotCopied_WarnsOnce_ThenCloses()
    {
        var panel = new SharingPanel { Step = new InviteStep("Invite for Anna", "Send this.", "mb1-x", _ => Task.CompletedTask) };
        var step = (InviteStep)panel.Step;

        Assert.False(panel.MayClose());
        Assert.Contains("won't see it again", step.Message);
        Assert.Equal("Close anyway", step.DoneLabel);
        Assert.True(panel.MayClose());

        var copied = new SharingPanel { Step = new InviteStep("Invite for Anna", "Send this.", "mb1-x", _ => Task.CompletedTask) };
        await ((InviteStep)copied.Step).CopyCommand.ExecuteAsync(null);

        Assert.True(copied.MayClose());
    }

    [AvaloniaFact]
    public void Invite_OnceUsed_HidesItsCode_AndClosesWithoutWarning()
    {
        var clock = new ManualClock();
        var live = true;
        var step = new InviteStep("Invite for Anna", "Send this.", "mb1-x", _ => Task.CompletedTask, null, () => live, clock);
        var panel = new SharingPanel { Step = step };

        clock.Advance(TimeSpan.FromSeconds(2));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(step.IsShown);

        live = false;
        clock.Advance(TimeSpan.FromSeconds(2));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        Assert.True(step.IsUsed);
        Assert.False(step.IsShown);
        Assert.Equal(0, clock.PendingTimers);
        Assert.True(panel.MayClose());
    }

    [AvaloniaFact]
    public void Invite_ReplacedByAnotherStep_StopsChecking()
    {
        var clock = new ManualClock();
        var panel = new SharingPanel { Step = new InviteStep("Invite for Anna", "Send this.", "mb1-x", _ => Task.CompletedTask, null, () => true, clock) };
        Assert.Equal(1, clock.PendingTimers);

        panel.Step = null;

        Assert.Equal(0, clock.PendingTimers);
    }

    [AvaloniaFact]
    public async Task Invite_UsedByADevice_IsUsedUp_AndItsStepSaysSo()
    {
        await using var world = new SharingWorld();
        world.LocalAddresses = ["192.168.1.20"];
        await world.Sharing.SetOnAsync(true);
        var clock = new ManualClock();
        var owner = new OwnerAtDialogs();
        InviteStep? shown = null;
        owner.InPanel = async panel =>
        {
            var step = (AddPersonStep)panel.Step!;
            step.Name = "Anna";
            await step.CreateCommand.ExecuteAsync(null);
            shown = (InviteStep)panel.Step!;
            Assert.True(InviteString.TryDecode(shown.Invite, out var payload));

            Assert.NotNull(Invites(world).Consume(payload.Code));
            Assert.Null(Invites(world).Consume(payload.Code)); // a second device gets nowhere

            clock.Advance(TimeSpan.FromSeconds(2)); // the step checks its invite every 2 s
            await Ui.WaitUntil(() => shown.IsUsed);
        };
        var page = await OpenLoaded(world, owner, clock);

        await page.AddPersonCommand.ExecuteAsync(null);

        Assert.NotNull(shown);
        Assert.True(shown.IsUsed);
    }

    [AvaloniaFact]
    public async Task Panel_FinishedByItsStep_ClosesWhileBusy()
    {
        var closed = 0;
        var panel = new SharingPanel();
        panel.CloseRequested += () => closed++;
        panel.Step = new AddPersonStep([], _ =>
        {
            panel.Finish();
            Assert.True(panel.MayClose());
            return Task.CompletedTask;
        }) { Name = "Anna" };

        await ((AddPersonStep)panel.Step).CreateCommand.ExecuteAsync(null);

        Assert.Equal(1, closed);
    }

    [AvaloniaFact]
    public async Task NoFolders_SaysSo_WhenLeavingAllFolders()
    {
        await using var world = new SharingWorld();
        world.Accounts.AddPerson("Anna", null);
        var page = await OpenLoaded(world);
        var row = await OpenRow(page, "Anna");
        Assert.False(row.Detail!.HasNoFolders);

        row.Detail.AllFolders = false;

        Assert.True(row.Detail.HasNoFolders);
        Assert.True(new AddPersonStep([], _ => Task.CompletedTask) { AllFolders = false }.HasNoFolders);
    }

    [AvaloniaFact]
    public async Task DangerousAnswers_AreMarked()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { PublicAddress = Address });
        world.Accounts.AddPerson("Anna", null);
        var owner = new OwnerAtDialogs();
        var page = await OpenLoaded(world, owner);
        var row = await OpenRow(page, "Anna");

        await page.ResetPasswordCommand.ExecuteAsync(row);
        await page.ToggleDisabledCommand.ExecuteAsync(row);
        await page.ToggleDisabledCommand.ExecuteAsync(row);
        await page.RemoveCommand.ExecuteAsync(row);
        await page.ReplaceCertificateCommand.ExecuteAsync(null);

        Assert.Equal(["Reset", "Disable", "Remove", "Replace"], owner.Dangerous);
    }

    [AvaloniaFact]
    public async Task LoadFails_SaysSo_AndAGoodLoadClearsIt()
    {
        await using var world = new SharingWorld();
        var library = new FakeLibrary { OnQuery = _ => throw new IOException("The disk is gone.") };
        var page = Build(world, library: library);

        page.Opened();
        await Ui.WaitUntil(() => page.HasLoadProblem);

        Assert.False(page.IsLoaded);
        Assert.Contains("Couldn't load", page.LoadProblem);

        library.OnQuery = null;
        page.Opened();
        await Ui.WaitUntil(() => page.IsLoaded);

        Assert.False(page.HasLoadProblem);
    }

    [AvaloniaFact]
    public async Task SetPassword_SavesTheOwnersPassword_RefusesAShortOne()
    {
        await using var world = new SharingWorld();
        var messages = new List<string?>();
        var owner = new OwnerAtDialogs();
        owner.InPanel = async panel =>
        {
            var step = Assert.IsType<SetPasswordStep>(panel.Step);
            step.Password = "short";
            step.Repeat = "short";
            await step.SaveCommand.ExecuteAsync(null);
            messages.Add(step.Message);

            step.Password = "long enough now";
            step.Repeat = "not the same";
            await step.SaveCommand.ExecuteAsync(null);
            messages.Add(step.Message);

            step.Password = "password123";
            step.Repeat = "password123";
            await step.SaveCommand.ExecuteAsync(null);
            messages.Add(step.Message);

            step.Password = "long enough now";
            step.Repeat = "long enough now";
            await step.SaveCommand.ExecuteAsync(null);
            messages.Add(step.Message);
        };
        var page = await OpenLoaded(world, owner);

        await page.SetPasswordCommand.ExecuteAsync(page.People[0]);

        Assert.Contains("10", messages[0]);
        Assert.Contains("match", messages[1]);
        Assert.Contains("easy to guess", messages[2]);
        Assert.Null(messages[3]);
        Assert.True(People(world).Get(LibraryDatabase.OwnerId)!.HasPassword);
    }

    [AvaloniaFact]
    public async Task SignOut_EndsThatDevice_AndKeepsTheOthers()
    {
        await using var world = new SharingWorld();
        var phone = world.NewDevice();
        var devices = world.Services.GetRequiredService<DeviceStore>();
        devices.Issue(phone.Device.UserId, "Laptop", "198.51.100.2");
        var page = await OpenLoaded(world);
        var row = await OpenRow(page, "Anna");
        await Ui.WaitUntil(() => row.Detail!.Devices.Count == 2);

        await page.SignOutCommand.ExecuteAsync(row.Detail!.Devices[0]);

        Assert.Equal(["Laptop"], devices.ForUser(phone.Device.UserId).Select(d => d.Name));
        await Ui.WaitUntil(() => row.Detail!.Devices.Count == 1);
    }

    [AvaloniaFact]
    public async Task WrongPasswords_ShowWithTheirAddresses()
    {
        await using var world = new SharingWorld();
        var guard = world.Services.GetRequiredService<SignInGuard>();
        guard.RecordFailure("anna", "203.0.113.5");
        guard.RecordFailure("boris", "203.0.113.5");
        guard.RecordFailure("carl", "198.51.100.7");

        var page = await OpenLoaded(world);

        Assert.True(page.HasFailedSignIns);
        Assert.Contains("2 from 203.0.113.5", page.FailedSignInsText, StringComparison.Ordinal);
        Assert.Contains("1 from 198.51.100.7", page.FailedSignInsText, StringComparison.Ordinal);
        Assert.DoesNotContain("anna", page.FailedSignInsText, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task NoWrongPasswords_ShowsNothing()
    {
        await using var world = new SharingWorld();

        var page = await OpenLoaded(world);

        Assert.False(page.HasFailedSignIns);
    }

    [AvaloniaFact]
    public async Task LockedName_Shows()
    {
        await using var world = new SharingWorld();
        world.Accounts.AddPerson("Anna", null);
        world.Accounts.AddPerson("Boris", null);
        var guard = world.Services.GetRequiredService<SignInGuard>();
        for (var i = 0; i < 5; i++)
        {
            guard.RecordFailure("anna", null);
            guard.RecordFailure("nobody-by-this-name", null);
        }

        var page = await OpenLoaded(world);

        Assert.True((await RowOf(page, "Anna")).IsLocked); // typed in any case
        Assert.False((await RowOf(page, "Boris")).IsLocked);
        Assert.Equal(3, page.People.Count); // a guess at a name that doesn't exist adds nothing
    }

    // ---- Activity ----

    [AvaloniaFact]
    public async Task Activity_ShowsLast50()
    {
        await using var world = new SharingWorld();
        world.OpenDatabase();
        var log = world.Services.GetRequiredService<SharingLog>();
        var anna = world.Accounts.AddPerson("Anna", null);
        for (var i = 0; i < 60; i++) log.Add(SharingEvent.SignedIn, anna.Id, string.Create(CultureInfo.InvariantCulture, $"Device {i}"));
        ActivityStep? all = null;
        var owner = new OwnerAtDialogs();
        owner.InPanel = panel =>
        {
            all = Assert.IsType<ActivityStep>(panel.Step);
            return Task.CompletedTask;
        };

        var page = await OpenLoaded(world, owner);

        Assert.Equal(50, page.Activity.Count);
        Assert.Equal("Anna signed in on Device 59", page.Activity[0].Text);

        await page.ShowAllActivityCommand.ExecuteAsync(null);

        Assert.Equal(60, all?.Rows.Count);
    }

    [AvaloniaFact]
    public async Task Activity_IsEmpty_SaysSo()
    {
        await using var world = new SharingWorld();

        var page = await OpenLoaded(world);

        Assert.True(page.HasNoActivity);
        Assert.False(page.HasActivity);
        Assert.False(page.CanExportActivity);
    }

    [AvaloniaFact]
    public async Task ExportActivity_WritesFullLogToChosenFile()
    {
        await using var world = new SharingWorld();
        world.OpenDatabase();
        var log = world.Services.GetRequiredService<SharingLog>();
        var anna = world.Accounts.AddPerson("Anna", null);
        for (var i = 0; i < 60; i++) log.Add(SharingEvent.SignedIn, anna.Id, string.Create(CultureInfo.InvariantCulture, $"Device {i}"));
        var path = Path.Combine(Path.GetTempPath(), $"reelcabin-log-{Guid.NewGuid():N}.txt");
        string? suggested = null;
        var owner = new OwnerAtDialogs
        {
            SaveTextFile = (_, name) =>
            {
                suggested = name;
                return Task.FromResult<string?>(path);
            },
        };

        try
        {
            var page = await OpenLoaded(world, owner);
            Assert.True(page.CanExportActivity);

            await page.ExportActivityCommand.ExecuteAsync(null);

            Assert.StartsWith("reelcabin-sharing-log-", suggested, StringComparison.Ordinal);
            Assert.EndsWith(".txt", suggested, StringComparison.Ordinal);
            Assert.Null(page.ActivityMessage);
            var lines = await File.ReadAllLinesAsync(path);
            Assert.Equal(60, lines.Length);
            Assert.EndsWith("  Anna signed in on Device 59", lines[0], StringComparison.Ordinal);
            Assert.EndsWith("  Anna signed in on Device 0", lines[^1], StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [AvaloniaFact]
    public async Task ExportActivity_Cancelled_WritesNothing()
    {
        await using var world = new SharingWorld();
        world.OpenDatabase();
        var log = world.Services.GetRequiredService<SharingLog>();
        var anna = world.Accounts.AddPerson("Anna", null);
        log.Add(SharingEvent.Joined, anna.Id, "Phone");
        var owner = new OwnerAtDialogs { SaveTextFile = (_, _) => Task.FromResult<string?>(null) };

        var page = await OpenLoaded(world, owner);
        await page.ExportActivityCommand.ExecuteAsync(null);

        Assert.Null(page.ActivityMessage);
    }

    [AvaloniaFact]
    public async Task ShowAllActivity_ExportCommand_SavesAndUpdatesLabel()
    {
        await using var world = new SharingWorld();
        world.OpenDatabase();
        var log = world.Services.GetRequiredService<SharingLog>();
        var anna = world.Accounts.AddPerson("Anna", null);
        log.Add(SharingEvent.Joined, anna.Id, "Phone");
        var path = Path.Combine(Path.GetTempPath(), $"reelcabin-full-log-{Guid.NewGuid():N}.txt");
        ActivityStep? step = null;
        var owner = new OwnerAtDialogs
        {
            SaveTextFile = (_, _) => Task.FromResult<string?>(path),
            InPanel = async panel =>
            {
                step = Assert.IsType<ActivityStep>(panel.Step);
                Assert.True(step.CanExport);
                Assert.Equal("Export", step.ExportLabel);
                await step.ExportCommand.ExecuteAsync(null);
            },
        };

        try
        {
            var page = await OpenLoaded(world, owner);
            await page.ShowAllActivityCommand.ExecuteAsync(null);

            Assert.Equal("Exported", step?.ExportLabel);
            Assert.Null(step?.Message);
            var lines = await File.ReadAllLinesAsync(path);
            Assert.Single(lines);
            Assert.EndsWith("  Anna joined on Phone", lines[0], StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [AvaloniaTheory]
    [InlineData(SharingEvent.Joined, "Phone", "Anna joined on Phone")]
    [InlineData(SharingEvent.SignedIn, "Phone", "Anna signed in on Phone")]
    [InlineData(SharingEvent.SignInLocked, "", "Anna's sign-in was locked after too many tries")]
    [InlineData(SharingEvent.StartedWatching, "Movie", "Anna started Movie")]
    [InlineData(SharingEvent.FinishedWatching, "Movie", "Anna finished Movie")]
    [InlineData(SharingEvent.StreamStopped, "Movie", "Anna's stream was stopped: Movie")]
    [InlineData(SharingEvent.SignedOut, "Phone", "Anna's Phone was signed out")]
    [InlineData(SharingEvent.NewAddress, "Phone connected from 203.0.113.5", "Anna's Phone connected from 203.0.113.5")]
    [InlineData(SharingEvent.Disabled, "", "Anna was disabled")]
    [InlineData(SharingEvent.PasswordReset, "", "Anna's password was reset")]
    public async Task Activity_SaysEachKindInPlainWords(SharingEvent kind, string detail, string words)
    {
        await using var world = new SharingWorld();
        world.OpenDatabase();
        var anna = world.Accounts.AddPerson("Anna", null);
        world.Services.GetRequiredService<SharingLog>().Add(kind, anna.Id, detail);

        var page = await OpenLoaded(world);

        Assert.Equal(words, Assert.Single(page.Activity).Text);
    }

    [AvaloniaFact]
    public async Task Activity_RemovedPerson_KeepsTheirName_FromTheEntry()
    {
        await using var world = new SharingWorld();
        world.OpenDatabase();
        var anna = world.Accounts.AddPerson("Anna", null);
        world.Accounts.Remove(anna.Id);

        var page = await OpenLoaded(world);

        Assert.Equal("Anna was removed", Assert.Single(page.Activity).Text);
    }

    [AvaloniaFact]
    public async Task Activity_LockedGuess_NamesNobody()
    {
        await using var world = new SharingWorld();
        world.OpenDatabase();
        world.Services.GetRequiredService<SharingLog>().Add(SharingEvent.SignInLocked, null, "");

        var page = await OpenLoaded(world);

        Assert.Equal("A sign-in was locked after too many tries", Assert.Single(page.Activity).Text);
    }

    // ---- Connection ----

    [AvaloniaFact]
    public async Task Connection_ShowsAndSavesTheSettings()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { PublicAddress = Address });
        var page = await OpenLoaded(world);
        Assert.Equal(Address, page.PublicAddress);
        Assert.Equal(world.Port.ToString(CultureInfo.InvariantCulture), page.PortText);

        page.HomeAddress = " 192.168.1.20 ";
        page.PublicAddress = "";
        page.ServerName = "The den";
        page.PortText = "48000";
        await page.SaveConnectionCommand.ExecuteAsync(null);

        var saved = world.Settings.Load().Sharing;
        Assert.Equal("192.168.1.20", saved.HomeAddress);
        Assert.Null(saved.PublicAddress);
        Assert.Equal("The den", saved.ServerName);
        Assert.Equal(48000, saved.Port);
        Assert.Equal("Saved", page.SaveLabel);
        Assert.Null(page.ConnectionMessage);

        page.ServerName = "The attic";
        Assert.Equal("Save", page.SaveLabel);
    }

    [AvaloniaFact]
    public async Task Connection_BadPort_IsRefused()
    {
        await using var world = new SharingWorld();
        var page = await OpenLoaded(world);

        page.PortText = "70000";
        await page.SaveConnectionCommand.ExecuteAsync(null);

        Assert.Equal(world.Port, world.Settings.Load().Sharing.Port);
        Assert.Contains("65535", page.ConnectionMessage);
    }

    [AvaloniaFact]
    public async Task Connection_NewPortWhileOn_SaysWhenItApplies()
    {
        await using var world = new SharingWorld();
        var page = await OpenLoaded(world);
        await world.Sharing.SetOnAsync(true);
        await Ui.WaitUntil(() => page.StatusLine.StartsWith("Sharing on", StringComparison.Ordinal));

        page.PortText = SharingWorld.FreePort().ToString(CultureInfo.InvariantCulture);
        await page.SaveConnectionCommand.ExecuteAsync(null);

        Assert.Equal("Restart sharing to use the new port.", page.ConnectionMessage);
        Assert.Equal($"Sharing on port {world.Port}", page.StatusLine); // the port in use, not the one saved
    }

    [AvaloniaFact]
    public async Task Connection_TypedText_SurvivesARefresh()
    {
        await using var world = new SharingWorld();
        var page = await OpenLoaded(world);

        page.PublicAddress = "half-typed.exa";
        await page.RefreshAsync();
        page.Opened();
        await page.RefreshAsync();

        Assert.Equal("half-typed.exa", page.PublicAddress);
    }

    [AvaloniaFact]
    public async Task Connection_StepsNameThePort()
    {
        await using var world = new SharingWorld();
        var page = await OpenLoaded(world);

        Assert.Contains(page.RouterSteps, step => step.Contains(world.Port.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Connection_UnusableAddress_IsRefused()
    {
        await using var world = new SharingWorld();
        var page = await OpenLoaded(world);

        page.PublicAddress = "http://";
        await page.SaveConnectionCommand.ExecuteAsync(null);

        Assert.Null(world.Settings.Load().Sharing.PublicAddress);
        Assert.Contains("can't be used", page.ConnectionMessage);
    }

    [AvaloniaFact]
    public async Task Connection_NewNameWhileOn_SaysWhenItApplies_AndWhileOffSaysNothing()
    {
        await using var world = new SharingWorld();
        var page = await OpenLoaded(world);

        page.ServerName = "The den";
        await page.SaveConnectionCommand.ExecuteAsync(null);
        Assert.Null(page.ConnectionMessage);

        await world.Sharing.SetOnAsync(true);
        await Ui.WaitUntil(() => page.StatusLine.StartsWith("Sharing on", StringComparison.Ordinal));
        page.ServerName = "The attic";
        await page.SaveConnectionCommand.ExecuteAsync(null);
        Assert.Contains("library name", page.ConnectionMessage);
        Assert.Contains("Restart sharing", page.ConnectionMessage);

        page.ServerName = "The cellar";
        page.PortText = SharingWorld.FreePort().ToString(CultureInfo.InvariantCulture);
        await page.SaveConnectionCommand.ExecuteAsync(null);
        Assert.Contains("port and library name", page.ConnectionMessage);
    }

    [AvaloniaFact]
    public async Task CheckConnection_UnsavedAddress_SaysSaveFirst_AndEditingClearsTheResult()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { PublicAddress = Address });
        var page = await OpenLoaded(world);
        await world.Sharing.SetOnAsync(true);
        await Ui.WaitUntil(() => page.StatusLine.StartsWith("Sharing on", StringComparison.Ordinal));

        page.PublicAddress = "other.example.org";
        await page.CheckConnectionCommand.ExecuteAsync(null);
        Assert.Equal("Save first.", page.CheckResult);

        page.PublicAddress = "another.example.org";
        Assert.Null(page.CheckResult);
    }

    [AvaloniaFact]
    public async Task FailedResume_CheckAndInvite_DontSayToTurnItOn()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { On = true, Port = 70000, HomeAddress = "192.168.1.20", PublicAddress = Address });
        world.Accounts.AddPerson("Anna", null);
        string? note = null;
        var owner = new OwnerAtDialogs();
        owner.InPanel = panel =>
        {
            note = ((InviteStep)panel.Step!).Note;
            return Task.CompletedTask;
        };
        var page = await OpenLoaded(world, owner);
        await world.Sharing.ResumeAsync();
        await Ui.WaitUntil(() => page.HasProblem);
        Assert.True(page.IsOn);

        await page.CheckConnectionCommand.ExecuteAsync(null);
        var row = await OpenRow(page, "Anna");
        await page.NewInviteCommand.ExecuteAsync(row);

        Assert.Contains("isn't running", page.CheckResult);
        Assert.DoesNotContain("Turn sharing on", page.CheckResult);
        Assert.Contains("isn't running", note);
        Assert.DoesNotContain("turn it on", note);
    }

    [AvaloniaFact]
    public async Task CheckConnection_SharingOff_SaysToTurnItOn()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { PublicAddress = Address });
        var page = await OpenLoaded(world);

        await page.CheckConnectionCommand.ExecuteAsync(null);

        Assert.Contains("Turn sharing on", page.CheckResult);
    }

    [AvaloniaFact]
    public async Task CheckConnection_NoAddress_SaysSo()
    {
        await using var world = new SharingWorld();
        var page = await OpenLoaded(world);
        await world.Sharing.SetOnAsync(true);
        await Ui.WaitUntil(() => page.StatusLine.StartsWith("Sharing on", StringComparison.Ordinal));

        await page.CheckConnectionCommand.ExecuteAsync(null);

        Assert.Contains("public address", page.CheckResult);
    }

    [AvaloniaFact]
    public async Task StartWithWindows_ShowsTheSavedValue_WithoutWritingIt()
    {
        await using var world = new SharingWorld();
        world.SetSharing(s => s with { StartWithWindows = true });

        var page = await OpenLoaded(world);

        Assert.True(page.StartsWithWindows);
        Assert.Null(world.RunKey.Command); // showing it must not write it
    }

    [AvaloniaFact]
    public async Task StartWithWindows_OwnersChange_IsWritten()
    {
        await using var world = new SharingWorld();
        var page = await OpenLoaded(world);

        page.StartsWithWindows = true;

        await Ui.WaitUntil(() => world.RunKey.Command is not null);
        await Ui.WaitUntil(() => world.Settings.Load().Sharing.StartWithWindows);
    }

    [AvaloniaFact]
    public async Task StartWithWindows_Refused_GoesBack_WithoutWritingAgain()
    {
        await using var world = new SharingWorld();
        world.RunKey.Refuses = true;
        var page = await OpenLoaded(world);

        page.StartsWithWindows = true;

        await Ui.WaitUntil(() => !page.StartsWithWindows);
        Assert.Contains("Start with Windows", page.ConnectionMessage);
        Assert.False(world.Settings.Load().Sharing.StartWithWindows);
    }

    [AvaloniaFact]
    public async Task ReplaceCertificate_WarnsAboutInvites()
    {
        await using var world = new SharingWorld();
        var owner = new OwnerAtDialogs { Answer = false };
        var page = await OpenLoaded(world, owner);
        var before = await ReadCertificate(world);

        await page.ReplaceCertificateCommand.ExecuteAsync(null);

        Assert.Contains("new invite", Assert.Single(owner.Asked));
        Assert.Equal(before, await ReadCertificate(world));
    }

    [AvaloniaFact]
    public async Task ReplaceCertificate_CancelsEveryPendingInvite()
    {
        await using var world = new SharingWorld();
        var anna = world.Accounts.AddPerson("Anna", null);
        var boris = world.Accounts.AddPerson("Boris", null);
        Invites(world).Create(anna.Id);
        Invites(world).Create(boris.Id);
        Invites(world).Create(LibraryDatabase.OwnerId);
        var page = await OpenLoaded(world);

        await page.ReplaceCertificateCommand.ExecuteAsync(null);

        Assert.Empty(Invites(world).Pending(anna.Id));
        Assert.Empty(Invites(world).Pending(boris.Id));
        Assert.Empty(Invites(world).Pending(LibraryDatabase.OwnerId));
        Assert.Contains("new invite", page.ConnectionMessage);
    }

    [AvaloniaFact]
    public async Task ReplaceCertificate_Failed_KeepsInvites()
    {
        await using var world = new SharingWorld();
        var anna = world.Accounts.AddPerson("Anna", null);
        Invites(world).Create(anna.Id);
        var page = await OpenLoaded(world);
        await ReadCertificate(world);

        await using (File.Open(world.Paths.Certificate, FileMode.Open, FileAccess.Read, FileShare.None))
            await page.ReplaceCertificateCommand.ExecuteAsync(null);

        await Ui.WaitUntil(() => page.HasProblem);
        Assert.Single(Invites(world).Pending(anna.Id));
    }

    [AvaloniaFact]
    public async Task ReplaceCertificate_RestartFails_StillCancelsInvites()
    {
        await using var world = new SharingWorld();
        var anna = world.Accounts.AddPerson("Anna", null);
        var page = await OpenLoaded(world);
        await world.Sharing.SetOnAsync(true);
        Invites(world).Create(anna.Id);
        world.SetSharing(s => s with { Port = 70000 }); // the restart can't bind
        await page.ReplaceCertificateCommand.ExecuteAsync(null);

        Assert.Equal(SharingStatus.Failed, world.Sharing.Status);
        Assert.Empty(Invites(world).Pending(anna.Id));
    }

    // ---- The reload ----

    [AvaloniaFact]
    public async Task Reload_RunsEvery5Seconds_WhileOpenAndOn()
    {
        await using var world = new SharingWorld();
        var clock = new ManualClock();
        var page = await OpenLoaded(world, clock: clock);
        await world.Sharing.SetOnAsync(true);

        world.Accounts.AddPerson("Anna", null);
        clock.Advance(TimeSpan.FromSeconds(5));

        await Ui.WaitUntil(() => page.People.Any(row => row.Name == "Anna"));

        world.Accounts.AddPerson("Boris", null); // the timer rearms itself
        clock.Advance(TimeSpan.FromSeconds(5));

        await Ui.WaitUntil(() => page.People.Any(row => row.Name == "Boris"));
    }

    [AvaloniaFact]
    public async Task Reload_Skipped_WhileSharingIsOff()
    {
        await using var world = new SharingWorld();
        var clock = new ManualClock();
        var page = await OpenLoaded(world, clock: clock);

        world.Accounts.AddPerson("Anna", null);
        clock.Advance(TimeSpan.FromSeconds(5));
        Ui.Flush();
        // A reload that should not happen has nothing to wait on, so it gets a moment to show itself.
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Ui.Flush();

        Assert.DoesNotContain(page.People, row => row.Name == "Anna");
        Assert.Equal(1, clock.PendingTimers); // still armed, for when sharing comes on
    }

    [AvaloniaFact]
    public async Task Reload_Stops_WhenThePageCloses()
    {
        await using var world = new SharingWorld();
        var clock = new ManualClock();
        var page = await OpenLoaded(world, clock: clock);
        await world.Sharing.SetOnAsync(true);

        page.Closed();
        world.Accounts.AddPerson("Anna", null);
        clock.Advance(TimeSpan.FromSeconds(5));
        Ui.Flush();
        // A reload that should not happen has nothing to wait on, so it gets a moment to show itself.
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Ui.Flush();

        Assert.DoesNotContain(page.People, row => row.Name == "Anna");
        Assert.Equal(0, clock.PendingTimers);
    }

    [AvaloniaFact]
    public async Task Rename_RenamesOwnerAndViewers_RejectsDuplicates_AndLogs()
    {
        await using var world = new SharingWorld();
        world.Accounts.AddPerson("Anna", null);
        world.Accounts.AddPerson("Boris", null);
        var owner = new OwnerAtDialogs();
        var page = await OpenLoaded(world, owner);

        // Owner renames self
        owner.InPanel = async panel =>
        {
            var step = (RenamePersonStep)panel.Step!;
            Assert.Equal(world.Services.GetRequiredService<AccountStore>().Get(LibraryDatabase.OwnerId)!.Name, step.Name);
            step.Name = "AndriiHost";
            await step.SaveCommand.ExecuteAsync(null);
        };
        await page.RenameCommand.ExecuteAsync(page.People.Single(p => p.IsOwner));
        Assert.Equal("AndriiHost", page.People.Single(p => p.IsOwner).Name);

        // Viewer rename rejects duplicate, then succeeds
        var annaRow = page.People.Single(p => p.Name == "Anna");
        owner.InPanel = async panel =>
        {
            var step = (RenamePersonStep)panel.Step!;
            step.Name = "BORIS";
            await step.SaveCommand.ExecuteAsync(null);
            Assert.Contains("BORIS", step.Message);

            step.Name = "Anastasia";
            await step.SaveCommand.ExecuteAsync(null);
        };
        await page.RenameCommand.ExecuteAsync(annaRow);
        Assert.Equal("Anastasia", page.People.Single(p => p.Id == annaRow.Id).Name);
        Assert.Contains(page.Activity, row => row.Text.Contains("Anna was renamed to Anastasia", StringComparison.Ordinal));
    }

    // Reading the certificate makes it if it isn't there yet.
    private static async Task<byte[]> ReadCertificate(SharingWorld world)
    {
        world.Services.GetRequiredService<CertificateStore>().LoadOrCreate().Dispose();
        return await File.ReadAllBytesAsync(world.Paths.Certificate, TestContext.Current.CancellationToken);
    }

    // The check makes its own HTTP handler, whose connect Windows takes about 2 s to give up on where nothing listens.
    public sealed class RealConnect
    {
        [AvaloniaFact]
        public async Task CheckConnection_EditWhileRunning_DropsTheResult_AndAllowsNoSecondCheck()
        {
            await using var world = new SharingWorld();
            var page = await OpenLoaded(world);
            await world.Sharing.SetOnAsync(true);
            await Ui.WaitUntil(() => page.StatusLine.StartsWith("Sharing on", StringComparison.Ordinal));

            // It takes the connection and never answers, so the check waits until the listener goes.
            var silent = new TcpListener(IPAddress.Loopback, 0);
            silent.Start();
            page.PublicAddress = $"127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}";
            await page.SaveConnectionCommand.ExecuteAsync(null);

            var check = page.CheckConnectionCommand.ExecuteAsync(null);
            Assert.Equal("Checking…", page.CheckResult);

            page.PublicAddress = "other.example.org";
            var second = page.CheckConnectionCommand.ExecuteAsync(null);

            Assert.True(second.IsCompleted);
            Assert.Equal("Checking…", page.CheckResult);

            silent.Stop();
            await check;

            Assert.Null(page.CheckResult); // it answered for an address no longer on screen
        }

        [AvaloniaFact]
        public async Task CheckConnection_Pass_And_NotConclusive()
        {
            await using var world = new SharingWorld();
            var page = await OpenLoaded(world);
            await world.Sharing.SetOnAsync(true);
            await Ui.WaitUntil(() => page.StatusLine.StartsWith("Sharing on", StringComparison.Ordinal));

            world.SetSharing(s => s with { PublicAddress = $"127.0.0.1:{world.Port}" });
            await page.CheckConnectionCommand.ExecuteAsync(null);
            Assert.Contains("looks right", page.CheckResult);

            world.SetSharing(s => s with { PublicAddress = $"127.0.0.1:{SharingWorld.FreePort()}" });
            await page.CheckConnectionCommand.ExecuteAsync(null);
            Assert.Contains("router may block", page.CheckResult);
        }
    }
}
