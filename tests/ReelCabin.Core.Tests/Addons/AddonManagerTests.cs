using System.Text.Json.Nodes;
using ReelCabin.Addons;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Addons;
using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Tests.Addons;

public sealed class AddonManagerTests : IAsyncLifetime
{
    private readonly string _root = Directory.CreateTempSubdirectory("reelcabin-addons-").FullName;
    private readonly ActivityHub _hub = new(TimeProvider.System);
    private readonly SettingsStore _settings;
    private readonly List<AddonManager> _managers = [];

    public AddonManagerTests() => _settings = new SettingsStore(Path.Combine(_root, "settings.json"));

    private string Addons => Path.Combine(_root, "addons");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var manager in _managers) await manager.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Add_StartsTheModuleAndItsHooksAnswer()
    {
        var manager = await StartedAsync();

        await AddAsync(manager, Pack("ok"));

        var addon = Assert.Single(manager.All);
        Assert.Equal(("test", "Test module", "1.2.0", AddonState.On, AddonProblem.None),
            (addon.Id, addon.Name, addon.Version, addon.State, addon.Problem));
        Assert.True(addon.SizeBytes > 0);
        var source = await manager.Quality!.InspectAsync("film.mkv", Ct);
        Assert.Equal("720p", Assert.Single(source!.Choices).Id);
    }

    [Fact]
    public async Task NoModules_NoFolderAndNoQuality()
    {
        var manager = await StartedAsync();

        Assert.Empty(manager.All);
        Assert.Null(manager.Quality);
    }

    [Fact]
    public async Task AddedModule_StartsAgainNextTime()
    {
        var first = await StartedAsync();
        await AddAsync(first, Pack("ok"));
        await first.DisposeAsync();

        var second = await StartedAsync();

        Assert.Equal(AddonState.On, Assert.Single(second.All).State);
        Assert.NotNull(second.Quality);
    }

    [Fact]
    public async Task PackageDroppedIntoTheFolder_WaitsUntilItIsTurnedOn()
    {
        Directory.CreateDirectory(Addons);
        File.Move(Pack("ok"), Path.Combine(Addons, "dropped-in.rcmod"));

        var manager = await StartedAsync();

        var addon = Assert.Single(manager.All);
        Assert.Equal((AddonState.Off, false), (addon.State, addon.Allowed));
        Assert.Null(manager.Quality);

        await manager.TurnOnAsync(addon.Id, Ct);

        addon = Assert.Single(manager.All);
        Assert.Equal((AddonState.On, true), (addon.State, addon.Allowed));
    }

    [Fact]
    public async Task PackageSwappedForAnother_IsNotAllowedAnyMore()
    {
        var first = await StartedAsync();
        await AddAsync(first, Pack("ok"));
        await first.DisposeAsync();
        File.Move(Pack("known-problem"), Path.Combine(Addons, "test.rcmod"), overwrite: true);

        var second = await StartedAsync();

        var addon = Assert.Single(second.All);
        Assert.Equal((AddonState.Off, false), (addon.State, addon.Allowed));
    }

    [Fact]
    public async Task TurnOff_StopsItAndItStaysOff()
    {
        var first = await StartedAsync();
        await AddAsync(first, Pack("ok"));

        await first.TurnOffAsync("test", Ct);

        Assert.Equal((AddonState.Off, true), (Assert.Single(first.All).State, Assert.Single(first.All).Allowed));
        Assert.Null(first.Quality);
        Assert.True(File.Exists(Path.Combine(Addons, "temp", "stopped.txt")));

        var second = await StartedAsync();
        Assert.Equal(AddonState.Off, Assert.Single(second.All).State);
        await second.TurnOnAsync("test", Ct);
        Assert.NotNull(second.Quality);
    }

    [Fact]
    public async Task Remove_DeletesThePackageItsFilesAndItsSettings()
    {
        var manager = await StartedAsync();
        await AddAsync(manager, Pack("ok"));

        await manager.RemoveAsync("test", Ct);

        Assert.Empty(manager.All);
        Assert.Null(manager.Quality);
        Assert.False(File.Exists(Path.Combine(Addons, "test.rcmod")));
        Assert.Empty(Directory.GetDirectories(Path.Combine(Addons, "unpacked")));
        Assert.False(_settings.Load().Addons?.ContainsKey("test") ?? false);
    }

    [Fact]
    public async Task AddAgain_ReplacesTheRunningOne()
    {
        var manager = await StartedAsync();
        await AddAsync(manager, Pack("ok"));

        await AddAsync(manager, Pack("ok", manifest => manifest["version"] = "1.3.0"));

        Assert.Equal(("1.3.0", AddonState.On), (Assert.Single(manager.All).Version, Assert.Single(manager.All).State));
        Assert.Single(Directory.GetDirectories(Path.Combine(Addons, "unpacked")));
    }

    [Fact]
    public async Task AddAgain_WhenTheOldFileCantBeReplaced_KeepsTheOldOneRunning()
    {
        var manager = await StartedAsync();
        await AddAsync(manager, Pack("ok"));
        var newer = Pack("ok", manifest => manifest["version"] = "1.3.0");
        await using (File.Open(Path.Combine(Addons, "test.rcmod"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAnyAsync<Exception>(() => AddAsync(manager, newer));
        }

        var addon = Assert.Single(manager.All);
        Assert.Equal(("1.2.0", AddonState.On), (addon.Version, addon.State));
        Assert.NotNull(await manager.Quality!.InspectAsync("film.mkv", Ct));

        await AddAsync(manager, newer);
        Assert.Equal("1.3.0", Assert.Single(manager.All).Version);
    }

    [Fact]
    public async Task Remove_WhenTheFileCantBeDeleted_LeavesItOff()
    {
        var manager = await StartedAsync();
        await AddAsync(manager, Pack("ok"));
        await using (File.Open(Path.Combine(Addons, "test.rcmod"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAnyAsync<Exception>(() => manager.RemoveAsync("test", Ct));
        }

        Assert.Equal(AddonState.Off, Assert.Single(manager.All).State);
        Assert.Null(manager.Quality);

        await manager.TurnOnAsync("test", Ct);
        Assert.NotNull(manager.Quality);
    }

    [Fact]
    public async Task Add_AFileThatChangedSinceItWasShown_IsRefused()
    {
        var manager = await StartedAsync();
        var path = Pack("ok");
        var shown = await manager.ReadAsync(path, Ct);
        File.Move(Pack("known-problem"), path, overwrite: true);

        var refused = await Assert.ThrowsAsync<AddonPackageException>(() => manager.AddAsync(shown, Ct));

        Assert.Equal(AddonProblem.Broken, refused.Problem);
        Assert.Empty(manager.All);
    }

    [Theory]
    [InlineData(AddonApi.Version + 1, AddonProblem.NeedsNewerApp)]
    [InlineData(AddonApi.Version - 1, AddonProblem.TooOld)]
    public async Task WrongApiVersion_FailsAndStartsNothing(int version, AddonProblem problem)
    {
        Drop(Pack("ok", manifest => manifest["apiVersion"] = version));

        var manager = await StartedAsync();

        Assert.Equal((AddonState.Failed, problem), (Assert.Single(manager.All).State, Assert.Single(manager.All).Problem));
        await manager.TurnOnAsync("test", Ct);
        Assert.Equal(AddonState.Failed, Assert.Single(manager.All).State);
        Assert.Null(manager.Quality);
    }

    [Theory]
    [InlineData("9.0.0", AddonState.Failed)]
    [InlineData("1.0.0", AddonState.Off)]
    public async Task MinAppVersion_IsCheckedAgainstTheApp(string wanted, AddonState state)
    {
        Drop(Pack("ok", manifest => manifest["minAppVersion"] = wanted));

        var manager = await StartedAsync();

        Assert.Equal(state, Assert.Single(manager.All).State);
    }

    [Theory]
    [InlineData("id", "../evil")]
    [InlineData("id", "Upper")]
    [InlineData("id", "con")]
    [InlineData("id", "")]
    [InlineData("name", "")]
    [InlineData("entryAssembly", "../evil.dll")]
    [InlineData("entryAssembly", "missing.dll")]
    [InlineData("version", "")]
    public async Task BadManifest_IsABrokenPackage(string field, string value)
    {
        var manager = await StartedAsync();
        var path = Pack("ok", manifest => manifest[field] = value);

        var refused = await Assert.ThrowsAsync<AddonPackageException>(() => manager.ReadAsync(path, Ct));

        Assert.Equal(AddonProblem.Broken, refused.Problem);
    }

    [Fact]
    public async Task NotAZip_FailsUnderItsFileName()
    {
        Directory.CreateDirectory(Addons);
        await File.WriteAllTextAsync(Path.Combine(Addons, "noise.rcmod"), "not a zip", Ct);

        var manager = await StartedAsync();

        var addon = Assert.Single(manager.All);
        Assert.Equal(("noise", AddonState.Failed, AddonProblem.Broken), (addon.Name, addon.State, addon.Problem));

        await manager.RemoveAsync(addon.Id, Ct);
        Assert.Empty(manager.All);
        Assert.False(File.Exists(Path.Combine(Addons, "noise.rcmod")));
    }

    [Theory]
    [InlineData("../escaped.txt")]
    [InlineData("inner/../../escaped.txt")]
    [InlineData("..\\escaped.txt")]
    [InlineData("/escaped.txt")]
    [InlineData("C:/escaped.txt")]
    [InlineData("C:escaped.txt")]
    [InlineData("file.txt:stream")]
    [InlineData("inner/./file.txt")]
    [InlineData("inner/nul.txt")]
    [InlineData("trailing./file.txt")]
    [InlineData("MANIFEST.json")] // the manifest again, in other letters
    public async Task APathThatDoesNotStayInTheFolder_FailsThePackage(string name)
    {
        var path = Pack("ok", extra: name);
        var manager = await StartedAsync();

        var refused = await Assert.ThrowsAsync<AddonPackageException>(async () => await manager.AddAsync(await manager.ReadAsync(path, Ct), Ct));

        Assert.Equal(AddonProblem.Broken, refused.Problem);
        Assert.Empty(Directory.GetFiles(_root, "escaped.txt", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(Path.GetPathRoot(_root)!, "escaped.txt")));
    }

    [Theory]
    [InlineData("throw-start")]
    [InlineData("hang-start")]
    public async Task AModuleThatDoesNotStart_IsFailedAndTheAppGoesOn(string behaviour)
    {
        var manager = await StartedAsync(startLimit: TimeSpan.FromMilliseconds(300));

        await AddAsync(manager, Pack(behaviour));

        Assert.Equal((AddonState.Failed, AddonProblem.Crashed), (Assert.Single(manager.All).State, Assert.Single(manager.All).Problem));
        Assert.Null(manager.Quality);
    }

    [Fact]
    public async Task AHookThatThrows_FailsTheModuleAndLooksBusyToTheCaller()
    {
        var manager = await StartedAsync();
        await AddAsync(manager, Pack("throw-inspect"));

        var failure = await Assert.ThrowsAsync<AddonException>(() => manager.Quality!.InspectAsync("film.mkv", Ct));

        Assert.Equal(AddonError.Unavailable, failure.Error);
        Assert.Equal((AddonState.Failed, AddonProblem.Crashed), (Assert.Single(manager.All).State, Assert.Single(manager.All).Problem));
        Assert.Null(manager.Quality);
        Assert.Contains(_hub.Recent, entry => entry.Message.Contains("Test module", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AStreamThatThrows_FailsTheModuleToo()
    {
        var manager = await StartedAsync();
        await AddAsync(manager, Pack("ok"));
        await using var stream = await manager.Quality!.OpenAsync(new QualityRequest("film.mkv", "720p", 0, null), Ct);

        await Assert.ThrowsAsync<AddonException>(() => stream.PartAsync(0, Ct));

        Assert.Equal(AddonState.Failed, Assert.Single(manager.All).State);
    }

    [Fact]
    public async Task Closing_WaitsForAFailedModuleToStop()
    {
        var manager = await StartedAsync();
        await AddAsync(manager, Pack("slow-stop"));
        await using var stream = await manager.Quality!.OpenAsync(new QualityRequest("film.mkv", "720p", 0, null), Ct);
        await Assert.ThrowsAsync<AddonException>(() => stream.PartAsync(0, Ct));

        await manager.DisposeAsync();

        Assert.True(File.Exists(Path.Combine(Addons, "temp", "stopped.txt")));
    }

    [Fact]
    public async Task ACopyThatThrowsWhenAskedForItsState_CountsAsFailed()
    {
        var manager = await StartedAsync();
        await AddAsync(manager, Pack("throw-copy-state"));
        await using var copy = await manager.Quality!.CopyAsync("film.mkv", "720p", Ct);

        Assert.Equal(SmallerCopyState.Failed, copy.State);

        Assert.Equal(AddonState.Failed, Assert.Single(manager.All).State);
    }

    [Fact]
    public async Task AProblemTheModuleKnows_LeavesItOn()
    {
        var manager = await StartedAsync();
        await AddAsync(manager, Pack("known-problem"));

        var failure = await Assert.ThrowsAsync<AddonException>(() => manager.Quality!.InspectAsync("film.mkv", Ct));

        Assert.Equal(AddonError.Unreadable, failure.Error);
        Assert.Equal(AddonState.On, Assert.Single(manager.All).State);
    }

    [Fact]
    public async Task AFailedModule_StartsAgainWhenTurnedOn()
    {
        var manager = await StartedAsync();
        await AddAsync(manager, Pack("throw-inspect"));
        await Assert.ThrowsAsync<AddonException>(() => manager.Quality!.InspectAsync("film.mkv", Ct));

        await manager.TurnOnAsync("test", Ct);

        Assert.Equal((AddonState.On, AddonProblem.None), (Assert.Single(manager.All).State, Assert.Single(manager.All).Problem));
    }

    [Fact]
    public async Task AModuleThatDoesNotStopCleanly_IsStillGone()
    {
        var manager = await StartedAsync();
        await AddAsync(manager, Pack("throw-dispose"));

        await manager.RemoveAsync("test", Ct);

        Assert.Empty(manager.All);
    }

    [Fact]
    public async Task AModuleThatTookTheAppDownWhileStarting_IsNotStartedAgainByItself()
    {
        var first = await StartedAsync();
        await AddAsync(first, Pack("ok"));
        await first.DisposeAsync();
        await File.WriteAllTextAsync(Path.Combine(Addons, "test.starting"), "", Ct); // as an app that went down leaves it

        var second = await StartedAsync();

        Assert.Equal((AddonState.Failed, AddonProblem.Crashed), (Assert.Single(second.All).State, Assert.Single(second.All).Problem));
        await second.TurnOnAsync("test", Ct);
        Assert.Equal(AddonState.On, Assert.Single(second.All).State);
        Assert.False(File.Exists(Path.Combine(Addons, "test.starting")));
    }

    [Fact]
    public async Task TwoPackagesOfOneModule_OnlyOneCounts()
    {
        Drop(Pack("ok"), "a.rcmod");
        Drop(Pack("ok", manifest => manifest["version"] = "2.0.0"), "b.rcmod");

        var manager = await StartedAsync();

        Assert.Equal([AddonProblem.None, AddonProblem.Duplicate], manager.All.Select(addon => addon.Problem));
        await manager.RemoveAsync(manager.All[1].Id, Ct);
        Assert.Equal("1.2.0", Assert.Single(manager.All).Version);
    }

    [Fact]
    public async Task TheModuleGetsItsOptionsAndAnEmptyTempFolder()
    {
        _settings.Update(saved => saved with
        {
            Addons = new Dictionary<string, AddonSettings>(StringComparer.Ordinal)
            {
                ["test"] = new() { Options = new Dictionary<string, string>(StringComparer.Ordinal) { ["greeting"] = "hello" } },
            },
        });
        var temp = Directory.CreateDirectory(Path.Combine(Addons, "temp", "test"));
        await File.WriteAllTextAsync(Path.Combine(temp.FullName, "from-last-time.txt"), "", Ct);
        var manager = await StartedAsync();

        await AddAsync(manager, Pack("ok"));

        Assert.Equal("hello"u8.ToArray(), manager.Quality!.SpeedTestData.ToArray());
        Assert.Equal(["left-behind.txt"], temp.GetFiles().Select(file => file.Name));
        Assert.Equal("hello", _settings.Load().Addons!["test"].Options!["greeting"]);
    }

    [Fact]
    public async Task Changed_IsRaisedForEveryStep()
    {
        var manager = await StartedAsync();
        var states = new List<AddonState?>();
        manager.Changed += () => states.Add(manager.All.SingleOrDefault()?.State);

        await AddAsync(manager, Pack("ok"));
        await manager.TurnOffAsync("test", Ct);

        Assert.Contains(AddonState.Starting, states);
        Assert.Contains(AddonState.On, states);
        Assert.Equal(AddonState.Off, states[^1]);
    }

    private async Task<AddonManager> StartedAsync(TimeSpan? startLimit = null)
    {
        var manager = new AddonManager(Addons, _settings, "1.5.0-beta", _hub) { StartLimit = startLimit ?? TimeSpan.FromSeconds(30) };
        _managers.Add(manager);
        await manager.StartAsync(Ct);
        return manager;
    }

    private static async Task AddAsync(AddonManager manager, string path) =>
        await manager.AddAsync(await manager.ReadAsync(path, Ct), Ct);

    private void Drop(string package, string name = "test.rcmod")
    {
        Directory.CreateDirectory(Addons);
        File.Move(package, Path.Combine(Addons, name));
    }

    private string Pack(string behaviour, Action<JsonObject>? edit = null, string? extra = null) => AddonPackages.Pack(_root, behaviour, edit, extra);
}
