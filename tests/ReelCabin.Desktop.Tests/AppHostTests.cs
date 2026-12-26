using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Credits;
using ReelCabin.Core.Library;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;
using ReelCabin.Desktop.Sharing;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace ReelCabin.Desktop.Tests;

/// <summary>AppHost with the real services on a temp data folder. Nothing reaches the network: HTTP throws and the probe says offline.</summary>
public sealed class AppHostTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-host-").FullName;

    public void Dispose() => DeleteDataFolder(_dir);

    private static void DeleteDataFolder(string dir)
    {
        // Pooled connections keep library.db open, and a query the shell started may still be finishing.
        for (var attempt = 1; ; attempt++)
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(dir, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 50)
            {
                Thread.Sleep(20);
            }
        }
    }

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException("Tests don't use the network.");
    }

    /// <param name="watcherClock">The folder watcher's own clock. Null leaves the app's watcher as composed.</param>
    private ServiceProvider Build(
        string databasePath, TimeProvider? folderClock = null, TimeProvider? watcherClock = null) =>
        Compose(_dir, databasePath, folderClock, watcherClock);

    private static ServiceProvider Compose(
        string dir, string databasePath, TimeProvider? folderClock, TimeProvider? watcherClock) => Composition.Build(
        new DataPaths(databasePath, Path.Combine(dir, "settings.json"), Path.Combine(dir, "images")),
        services =>
        {
            if (folderClock is not null) services.AddSingleton(new FolderRecheck(folderClock, FolderRecheck.DefaultInterval));
            if (watcherClock is not null)
            {
                services.AddSingleton(sp => new LibraryWatcher(
                    sp.GetRequiredService<LibraryScanner>(), sp.GetRequiredService<FolderStore>(),
                    sp.GetRequiredService<ActivityHub>(), time: watcherClock));
            }

            services.AddSingleton(_ => new HttpClient(new NoNetwork()));
            services.AddSingleton(sp => new Connectivity(
                _ => Task.FromResult(false), TimeProvider.System, sp.GetRequiredService<ActivityHub>()));
            services.AddSingleton<IFirewall>(new FakeFirewall());
        });

    [AvaloniaFact]
    public async Task TheKeyStates_FollowTheKeys_AndOneKeyOfEitherIsEnough()
    {
        var services = Build(Path.Combine(_dir, "library.db"));
        var settings = services.GetRequiredService<SettingsStore>();
        var hub = services.GetRequiredService<ActivityHub>();
        settings.Save(new AppSettings { RatingSource = RatingSource.Imdb });
        var host = services.GetRequiredService<AppHost>();
        services.GetRequiredService<MainWindowViewModel>();
        host.Start();
        try
        {
            Assert.Equal(KeyState.Missing, hub.Current.KeyState); // no key at all
            Assert.Equal(KeyState.Ok, hub.Current.RatingsKeyState); // the OMDb key is optional

            settings.Update(s => s with { OmdbKey = "abc" });
            Assert.Equal(KeyState.Ok, hub.Current.KeyState); // titles can come from OMDb
            Assert.Equal(KeyState.Ok, hub.Current.RatingsKeyState); // assumed to work until OMDb says otherwise

            hub.SetRatingsKeyState(KeyState.Rejected);
            settings.Update(s => s with { OmdbKey = "abcd" });
            Assert.Equal(KeyState.Ok, hub.Current.RatingsKeyState); // a new key gets its own chance

            settings.Update(s => s with { OmdbKey = null });
            Assert.Equal(KeyState.Missing, hub.Current.KeyState);
            Assert.Equal(KeyState.Ok, hub.Current.RatingsKeyState);
        }
        finally
        {
            await host.StopAsync();
            await services.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task SavingARejectedKeyAgain_CountsItAsWorking_UntilItsServiceRejectsItAgain()
    {
        var services = Build(Path.Combine(_dir, "library.db"));
        services.GetRequiredService<SettingsStore>().Save(new AppSettings { TmdbKey = "abc", OmdbKey = "def" });
        var hub = services.GetRequiredService<ActivityHub>();

        await RunAsync(services, _ =>
        {
            hub.SetKeyState(KeyState.Rejected);
            hub.SetRatingsKeyState(KeyState.Rejected);

            // The same text, saved again: the key may have been activated since.
            services.GetRequiredService<SettingsViewModel>().SaveKeyCommand.Execute(null);

            Assert.Equal((KeyState.Ok, KeyState.Ok), (hub.Current.KeyState, hub.Current.RatingsKeyState));
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task ATmdbTitleAskedFor_WithOnlyAnOmdbKey_DoesNotTurnTheKeyWarningOn()
    {
        var services = Build(Path.Combine(_dir, "library.db"));
        services.GetRequiredService<SettingsStore>().Save(new AppSettings { OmdbKey = "def" });
        var hub = services.GetRequiredService<ActivityHub>();

        await RunAsync(services, async _ =>
        {
            // What the poster picker, an ongoing show's check and the facts backfill ask for a title with a TMDB id.
            var tmdb = services.GetRequiredService<ReelCabin.Core.Metadata.Tmdb.TmdbClient>();
            var refused = await Assert.ThrowsAsync<MetadataUnavailableException>(
                () => tmdb.GetPostersAsync(550, TitleKind.Movie, CancellationToken.None));

            Assert.Equal(new MetadataProblem(UnavailableReason.NoKey, ApiService.Tmdb), refused.Problem);
            Assert.Equal(KeyState.Ok, hub.Current.KeyState); // the OMDb key finds titles
            Assert.Null(services.GetRequiredService<StatusBarViewModel>().KeyProblem);
        });
    }

    /// <summary>
    /// Waits until the folder watcher has armed its quiet period, which shows that it heard of a change, then moves
    /// its clock by exactly that wait. The clock is the watcher's alone, so no other service arms a timer on it.
    /// </summary>
    private static async Task WatcherWaitsOutAsync(SteppedClock watcherClock)
    {
        await Ui.WaitUntil(() => watcherClock.Armed.Count > 0);
        watcherClock.Advance(watcherClock.Armed[0]);
    }

    /// <param name="beforeStartupEnds">Runs after Start and before waiting for startup, for a test that acts mid-startup.</param>
    private static async Task RunAsync(ServiceProvider services, Func<MainWindowViewModel, Task> check, Func<Task>? beforeStartupEnds = null)
    {
        var vm = services.GetRequiredService<MainWindowViewModel>();
        var host = services.GetRequiredService<AppHost>();
        host.Start();
        try
        {
            if (beforeStartupEnds is not null) await beforeStartupEnds();
            await host.Startup.WaitAsync(TimeSpan.FromSeconds(30));
            Dispatcher.UIThread.RunJobs();
            await check(vm);
        }
        finally
        {
            await host.StopAsync();
            await services.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task UnopenableDatabase_ShowsOnStatusBarAndHome_AndOpensActivity()
    {
        // A directory where library.db should be: SQLite can't open it.
        var database = Directory.CreateDirectory(Path.Combine(_dir, "library.db")).FullName;

        await RunAsync(Build(database), vm =>
        {
            Assert.Equal("Can't open the library", vm.StatusBar.LibraryProblem);
            Assert.Null(vm.StatusBar.Progress); // not "Up to date"
            var home = Assert.IsType<HomeViewModel>(vm.CurrentPage);
            Assert.True(home.ShowError);
            Assert.Contains(database, home.LibraryError);
            Assert.True(vm.IsActivityOpen);
            Assert.Contains(vm.Activity.Entries, e => e.IsError && e.Message.StartsWith("Can't open the library", StringComparison.Ordinal));
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task SavedProgress_TellsThePagesToReload()
    {
        var database = Path.Combine(_dir, "library.db");
        var library = Directory.CreateDirectory(Path.Combine(_dir, "Movies")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(library, "Movie.2020.mkv"), new byte[4096]);
        var services = Build(database);
        services.GetRequiredService<FolderStore>().Add(library);

        await RunAsync(services, _ =>
        {
            int fileId;
            using (var connection = services.GetRequiredService<LibraryDatabase>().Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT id FROM files";
                fileId = Convert.ToInt32(command.ExecuteScalar());
            }

            // Saving raises Changed on this thread. The background work that follows startup (the folder watcher,
            // identification) raises it on others, and on a slow machine some of that lands here too.
            var changes = 0;
            var thread = Environment.CurrentManagedThreadId;
            services.GetRequiredService<ILibrary>().Changed += () =>
            {
                if (Environment.CurrentManagedThreadId == thread) Interlocked.Increment(ref changes);
            };

            services.GetRequiredService<IPlaybackService>().AnswerFinished(fileId, finished: true);

            Assert.Equal(1, changes);
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task FolderThatComesBack_IsScannedAndWatchedAgain()
    {
        var clock = new ManualClock();
        var watcherClock = new SteppedClock();
        var movies = Path.Combine(_dir, "Movies"); // not there yet: the drive is unplugged
        var services = Build(Path.Combine(_dir, "library.db"), clock, watcherClock);
        services.GetRequiredService<FolderStore>().Add(movies);

        await RunAsync(services, async vm =>
        {
            var hub = services.GetRequiredService<ActivityHub>();
            var files = services.GetRequiredService<FileStore>();
            var folderId = services.GetRequiredService<FolderStore>().All().Single().Id;
            Assert.Equal(["Movies"], hub.Current.UnavailableFolders);

            Directory.CreateDirectory(movies);
            await File.WriteAllBytesAsync(Path.Combine(movies, "Heat.1995.mkv"), new byte[4096]);
            clock.Advance(FolderRecheck.DefaultInterval);

            await Ui.WaitUntil(() => hub.Current.UnavailableFolders.Count == 0 && files.ByFolder(folderId).Count == 1);

            // The watcher picked the folder up too. The recheck refreshes the watcher after its scan and only then
            // re-arms its timer, so a file written before that would never be seen.
            await Ui.WaitUntil(() => clock.PendingTimers == 1);
            await File.WriteAllBytesAsync(Path.Combine(movies, "Alien.1979.mkv"), new byte[4096]);
            await WatcherWaitsOutAsync(watcherClock);
            await Ui.WaitUntil(() => files.ByFolder(folderId).Count == 2);
        });
    }

    private static readonly string[] Named = ["Heat.1995.mkv", "Alien.1979.mkv"];

    /// <summary>A folder with two movies the library knows and has matched.</summary>
    private async Task<(ServiceProvider Services, string Folder)> TwoMovies(TimeProvider watcherClock)
    {
        var movies = Directory.CreateDirectory(Path.Combine(_dir, "Movies")).FullName;
        foreach (var name in Named) await File.WriteAllBytesAsync(Path.Combine(movies, name), new byte[4096 + name.Length]);
        var services = Build(Path.Combine(_dir, "library.db"), watcherClock: watcherClock);
        var folder = services.GetRequiredService<FolderStore>().Add(movies);
        await services.GetRequiredService<LibraryScanner>().ScanAsync(folder, CancellationToken.None);
        var titles = services.GetRequiredService<TitleStore>();
        var matches = new MatchStore(services.GetRequiredService<LibraryDatabase>());
        foreach (var file in services.GetRequiredService<FileStore>().ByFolder(folder.Id))
        {
            var name = file.RelPath.Split('.')[0];
            var title = titles.Upsert(new TitleDetails(name.Length, TitleKind.Movie, name, 1995, null, null, 8, null, 100, []));
            matches.SetMatch(file.Id, title, [], 1, "auto");
        }

        return (services, movies);
    }

    private static string[] ArchivedNames(ServiceProvider services) =>
        [.. services.GetRequiredService<LocalLibrary>().Archived(includeHidden: false).Select(t => t.Card.Name)];

    [AvaloniaFact]
    public async Task FileDeletedWhileTheAppWasClosed_TakesItsTitleToTheArchive_WithAnActivityLine()
    {
        var (services, movies) = await TwoMovies(new SteppedClock());
        File.Delete(Path.Combine(movies, "Heat.1995.mkv"));

        await RunAsync(services, _ =>
        {
            Assert.Equal(["Heat"], ArchivedNames(services));
            var line = Assert.Single(services.GetRequiredService<ActivityHub>().Recent, e => e.Message.Contains("Archive", StringComparison.Ordinal));
            Assert.Equal((ActivityLevel.Info, "Moved to Archive: Heat. Its files were deleted."), (line.Level, line.Message));
            Assert.StartsWith("title:", Assert.Single(line.Links!).Target, StringComparison.Ordinal);
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task FileDeletedWhileTheAppRuns_TakesItsTitleToTheArchive()
    {
        var watcherClock = new SteppedClock();
        var (services, movies) = await TwoMovies(watcherClock);

        await RunAsync(services, async _ =>
        {
            Assert.Empty(ArchivedNames(services));

            File.Delete(Path.Combine(movies, "Heat.1995.mkv"));
            await WatcherWaitsOutAsync(watcherClock);

            await Ui.WaitUntil(() => ArchivedNames(services).Length == 1);
        });
    }

    [AvaloniaFact]
    public async Task FolderThatIsNotThere_LeavesItsTitlesInTheLibrary()
    {
        var (services, movies) = await TwoMovies(new SteppedClock());
        Directory.Move(movies, movies + " unplugged");

        await RunAsync(services, _ =>
        {
            Assert.Empty(ArchivedNames(services));
            Assert.Equal(2, services.GetRequiredService<LocalLibrary>().Titles(TitleKind.Movie, TitleSort.Name, includeHidden: false).Count);
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task SettingOff_KeepsADeletedTitleInTheLibraryAsMissing()
    {
        var (services, movies) = await TwoMovies(new SteppedClock());
        services.GetRequiredService<SettingsStore>().Save(new AppSettings { ArchiveDeleted = false });
        File.Delete(Path.Combine(movies, "Heat.1995.mkv"));

        await RunAsync(services, _ =>
        {
            Assert.Empty(ArchivedNames(services));
            Assert.Equal(2, services.GetRequiredService<LocalLibrary>().Titles(TitleKind.Movie, TitleSort.Name, includeHidden: false).Count);
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task StartupScans_ShowTheFoldersInLineAsWaiting()
    {
        var movies = Directory.CreateDirectory(Path.Combine(_dir, "Movies")).FullName;
        var shows = Directory.CreateDirectory(Path.Combine(_dir, "Shows")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(movies, "Heat.1995.mkv"), new byte[4096]);
        var services = Build(Path.Combine(_dir, "library.db"));
        var store = services.GetRequiredService<FolderStore>();
        var first = store.Add(movies);
        var second = store.Add(shows);
        var hub = services.GetRequiredService<ActivityHub>();
        FolderScan? secondWhileFirstScans = null;
        hub.StatusChanged += s =>
        {
            if (s.ScanOf(first.Id)?.State == FolderScanState.Scanning) secondWhileFirstScans ??= s.ScanOf(second.Id);
        };

        await RunAsync(services, _ =>
        {
            Assert.Equal(FolderScanState.Waiting, secondWhileFirstScans?.State);
            Assert.Empty(hub.Current.FolderScans);
            return Task.CompletedTask;
        });
    }

    [AvaloniaFact]
    public async Task Startup_QueuesTheFolders_BeforeThePagesFirstLoad()
    {
        var movies = Directory.CreateDirectory(Path.Combine(_dir, "Movies")).FullName;
        var services = Build(Path.Combine(_dir, "library.db"));
        var folder = services.GetRequiredService<FolderStore>().Add(movies);
        var hub = services.GetRequiredService<ActivityHub>();
        var library = services.GetRequiredService<LocalLibrary>();
        FolderScan? atFirstLoad = null;
        var loads = 0;
        library.Changed += () =>
        {
            if (Interlocked.Increment(ref loads) == 1) atFirstLoad = hub.Current.ScanOf(folder.Id);
        };

        await RunAsync(services, _ =>
        {
            Assert.NotNull(atFirstLoad); // never "No videos found" before its first scan
            return Task.CompletedTask;
        });
    }

    /// <summary>Holds the first scan that starts, on the scanner's thread, until released.</summary>
    private sealed class FirstScanGate : IDisposable
    {
        private readonly ActivityHub _hub;
        private readonly ManualResetEventSlim _release = new();
        private int _held;

        public FirstScanGate(ActivityHub hub)
        {
            _hub = hub;
            hub.StatusChanged += Hold;
        }

        public ManualResetEventSlim Reached { get; } = new();

        public void Release() => _release.Set();

        public void Dispose()
        {
            _release.Set();
            _hub.StatusChanged -= Hold;
        }

        private void Hold(StatusSnapshot s)
        {
            if (!s.IsScanning || Interlocked.Exchange(ref _held, 1) == 1) return;
            Reached.Set();
            _release.Wait(TimeSpan.FromSeconds(10));
        }
    }

    [AvaloniaFact]
    public async Task ClosingDuringStartup_ReleasesTheFoldersStillInLine()
    {
        var movies = Directory.CreateDirectory(Path.Combine(_dir, "Movies")).FullName;
        var shows = Directory.CreateDirectory(Path.Combine(_dir, "Shows")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(movies, "Heat.1995.mkv"), new byte[4096]);
        var services = Build(Path.Combine(_dir, "library.db"));
        var store = services.GetRequiredService<FolderStore>();
        store.Add(movies);
        var second = store.Add(shows);
        var hub = services.GetRequiredService<ActivityHub>();
        var host = services.GetRequiredService<AppHost>();
        using var gate = new FirstScanGate(hub);
        _ = services.GetRequiredService<MainWindowViewModel>();

        host.Start();
        Assert.True(gate.Reached.Wait(TimeSpan.FromSeconds(10)), "startup never scanned");
        Assert.Equal(FolderScanState.Waiting, hub.Current.ScanOf(second.Id)?.State);
        var stop = host.StopAsync();
        gate.Release();
        await stop.WaitAsync(TimeSpan.FromSeconds(30));
        await services.DisposeAsync();

        Assert.Empty(hub.Current.FolderScans);
    }

    [AvaloniaFact]
    public async Task FolderDisabledWhileStartupScansAnother_IsNotScannedByStartup()
    {
        var movies = Directory.CreateDirectory(Path.Combine(_dir, "Movies")).FullName;
        var shows = Directory.CreateDirectory(Path.Combine(_dir, "Shows")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(shows, "Lost.S01E01.mkv"), new byte[4096]);
        var services = Build(Path.Combine(_dir, "library.db"));
        var store = services.GetRequiredService<FolderStore>();
        store.Add(movies);
        var second = store.Add(shows);
        var hub = services.GetRequiredService<ActivityHub>();
        using var gate = new FirstScanGate(hub);

        await RunAsync(services, _ =>
        {
            Assert.Empty(services.GetRequiredService<FileStore>().ByFolder(second.Id));
            Assert.Empty(hub.Current.FolderScans);
            return Task.CompletedTask;
        }, beforeStartupEnds: async () =>
        {
            Assert.True(gate.Reached.Wait(TimeSpan.FromSeconds(10)), "startup never scanned");
            var outcome = await services.GetRequiredService<IFolderActions>().SetEnabledAsync(second.Id, false);
            Assert.True(outcome.Ok);
            gate.Dispose();
        });
    }

    [AvaloniaFact]
    public async Task FailedWatcherRescan_TakesTheFolderRowOffScanning_AndSaysScanFailed()
    {
        var movies = Directory.CreateDirectory(Path.Combine(_dir, "Movies")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(movies, "Heat.1995.mkv"), new byte[4096]);
        var watcherClock = new SteppedClock();
        var services = Build(Path.Combine(_dir, "library.db"), watcherClock: watcherClock);
        var folder = services.GetRequiredService<FolderStore>().Add(movies);

        await RunAsync(services, async vm =>
        {
            vm.NavigateCommand.Execute(MainWindowViewModel.FoldersPage);
            var page = Assert.IsType<FoldersViewModel>(vm.CurrentPage);
            await Ui.WaitUntil(() => page.Folders.Count == 1 && page.Folders[0].Summary == "1 movie");
            // Every insert into files fails from now on, as a full disk would make it.
            using (var connection = services.GetRequiredService<LibraryDatabase>().Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "CREATE TRIGGER fail_scan BEFORE INSERT ON files BEGIN SELECT RAISE(ABORT, 'disk I/O error'); END;";
                command.ExecuteNonQuery();
            }

            using var gate = new FirstScanGate(services.GetRequiredService<ActivityHub>()); // holds the rescan once started
            await File.WriteAllBytesAsync(Path.Combine(movies, "Alien.1979.mkv"), new byte[4096]); // the watcher rescans
            await WatcherWaitsOutAsync(watcherClock);
            await Ui.WaitUntil(() => page.Folders[0].IsScanning);
            gate.Release();

            await Ui.WaitUntil(() => page.Folders[0].Summary == "Scan failed. Press Rescan library to try again.");
            Assert.False(page.Folders[0].IsScanning);
            Assert.Equal([folder.Id], services.GetRequiredService<ActivityHub>().Current.FailedScanIds);
            Assert.Equal("Scan failed: Movies", vm.StatusBar.FailedScans);
        });
    }

    [AvaloniaFact]
    public async Task FailedScan_IsPublishedWithItsFolderId_AndShowsOnStatusBar()
    {
        var database = Path.Combine(_dir, "library.db");
        var library = Directory.CreateDirectory(Path.Combine(_dir, "Movies")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(library, "Movie.2020.mkv"), new byte[4096]);
        var services = Build(database);

        var folder = services.GetRequiredService<FolderStore>().Add(library);
        // Every insert into files fails, as a full disk would make it.
        using (var connection = services.GetRequiredService<LibraryDatabase>().Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "CREATE TRIGGER fail_scan BEFORE INSERT ON files BEGIN SELECT RAISE(ABORT, 'disk I/O error'); END;";
            command.ExecuteNonQuery();
        }

        await RunAsync(services, vm =>
        {
            Assert.Equal([folder.Id], services.GetRequiredService<ActivityHub>().Current.FailedScanIds);
            Assert.Equal("Scan failed: Movies", vm.StatusBar.FailedScans);
            Assert.Null(vm.StatusBar.Progress);
            Assert.Null(vm.StatusBar.LibraryProblem);
            return Task.CompletedTask;
        });
    }
    [AvaloniaFact]
    public async Task Startup_CopiesTheLibrary_AndSaysSoWhenItCant()
    {
        await RunAsync(Build(Path.Combine(_dir, "library.db")), vm =>
        {
            Assert.True(File.Exists(Path.Combine(_dir, "library.weekly.bak")));
            Assert.DoesNotContain(vm.Activity.Entries, e => e.Message.StartsWith("Couldn't back up the library", StringComparison.Ordinal));
            return Task.CompletedTask;
        });

        // A folder where the copy goes: the copy fails, and the library still opens.
        var second = Directory.CreateDirectory(Path.Combine(_dir, "second")).FullName;
        Directory.CreateDirectory(Path.Combine(second, "library.weekly.bak.tmp"));
        await File.WriteAllTextAsync(Path.Combine(second, "library.weekly.bak.tmp", "in the way"), "");
        var services = Build(Path.Combine(second, "library.db"));
        var hub = services.GetRequiredService<ActivityHub>();
        await RunAsync(services, vm =>
        {
            var entry = Assert.Single(hub.Recent, e => e.Message.StartsWith("Couldn't back up the library: ", StringComparison.Ordinal));
            Assert.Equal(ActivityLevel.Warning, entry.Level);
            Assert.Equal($"Check that you can write to {second} and that its disk has free space, then restart ReelCabin.", entry.Hint);
            Assert.Null(Assert.IsType<HomeViewModel>(vm.CurrentPage).LibraryError);
            return Task.CompletedTask;
        });
    }

    // ---- A library that won't open ----

    [AvaloniaFact]
    public async Task ADamagedDatabase_GetsAdviceThatFitsIt_AndNamesTheBackup()
    {
        var database = Path.Combine(_dir, "library.db");
        await File.WriteAllTextAsync(database, new string('x', 4096));
        await File.WriteAllTextAsync(Path.Combine(_dir, "library.v9.bak"), "");

        await RunAsync(Build(database), vm =>
        {
            var hint = Assert.IsType<HomeViewModel>(vm.CurrentPage).LibraryError;
            Assert.Equal(
                $"The library file is damaged. To go back to the last copy, close ReelCabin and move library.db, library.db-wal and library.db-shm out of {_dir}, then copy library.v9.bak there as library.db. Changes made after that copy are lost.",
                hint);
            Assert.Contains(vm.Activity.Entries, e => e.IsError && e.Message.StartsWith("Can't open the library", StringComparison.Ordinal));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public void OpenHint_SaysWhatEachFailureNeeds()
    {
        var database = Path.Combine(_dir, "library.db");
        var backup = Path.Combine(_dir, "library.v9.bak");
        var moveOut = $"close ReelCabin and move library.db, library.db-wal and library.db-shm out of {_dir}";

        Assert.Equal(
            $"Make sure no other program is using {database} and that you can write to it, then restart ReelCabin.",
            AppHost.OpenHint(new LibraryProblem(LibraryProblemKind.Busy, null), database));
        Assert.Equal(
            $"The library file is damaged. To start a new library, {moveOut}. Folders and watched marks have to be set again.",
            AppHost.OpenHint(new LibraryProblem(LibraryProblemKind.Damaged, null), database));
        Assert.Equal(
            $"Couldn't copy the library before updating it. Free some space on the disk with {_dir}, check that you can write there, then restart ReelCabin.",
            AppHost.OpenHint(new LibraryProblem(LibraryProblemKind.BackupFailed, null), database));
        Assert.Equal(
            $"This version couldn't update the library, and the file is unchanged. Restart ReelCabin to try again. If it fails again, install the version you had before. A copy from before the update is library.v9.bak in {_dir}.",
            AppHost.OpenHint(new LibraryProblem(LibraryProblemKind.UpgradeFailed, backup), database));
        Assert.Equal(
            "A newer ReelCabin saved this library. Install the newest version to open it.",
            AppHost.OpenHint(new LibraryProblem(LibraryProblemKind.NewerThanApp, null), database));
        Assert.Equal(
            $"A newer ReelCabin saved this library. Install the newest version to open it. To stay on this version, {moveOut}, then copy library.v9.bak there as library.db. Changes the newer version made are lost.",
            AppHost.OpenHint(new LibraryProblem(LibraryProblemKind.NewerThanApp, backup), database));
    }

    // The check runs again by itself, so its failure is one entry that says so and leaves when a check works.
    [AvaloniaFact]
    public async Task ARecheckThatFails_IsOneEntry_ThatPointsAtRescan_AndLeavesWhenACheckWorks()
    {
        var clock = new ManualClock();
        var database = Path.Combine(_dir, "library.db");
        var services = Build(database, clock);

        await RunAsync(services, async _ =>
        {
            var hub = services.GetRequiredService<ActivityHub>();
            await Ui.WaitUntil(() => clock.PendingTimers == 1);
            Rename("folders", "folders_gone");

            clock.Advance(FolderRecheck.DefaultInterval);
            await Ui.WaitUntil(() => Failures().Count == 1 && clock.PendingTimers == 1);
            clock.Advance(FolderRecheck.DefaultInterval);
            await Ui.WaitUntil(() => clock.PendingTimers == 1);

            var entry = Assert.Single(Failures());
            Assert.Equal("The check repeats by itself. To scan now, press Rescan library in the status bar.", entry.Hint);

            Rename("folders_gone", "folders");
            clock.Advance(FolderRecheck.DefaultInterval);
            await Ui.WaitUntil(() => Failures().Count == 0);

            List<ActivityEntry> Failures() =>
                hub.Recent.Where(e => e.Message.StartsWith("Couldn't check the folders", StringComparison.Ordinal)).ToList();
        });

        void Rename(string from, string to)
        {
            using var connection = new SqliteConnection($"Data Source={database};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"ALTER TABLE {from} RENAME TO {to}";
            command.ExecuteNonQuery();
        }
    }

    [AvaloniaFact]
    public async Task Startup_GoesOnToTheTitlesTmdbAnsweredForLongAgo()
    {
        var services = Build(Path.Combine(_dir, "library.db"));
        services.GetRequiredService<SettingsStore>().Save(new AppSettings { TmdbKey = "tmdb" });
        var stored = services.GetRequiredService<MetadataCacheStore>();
        var gone = new TitleDetails(949, TitleKind.Movie, "Heat", 1995, null, null, null, null, 170, []);
        stored.PutTitle(CacheScope.Library, gone, DateTimeOffset.UtcNow.AddDays(-200), null); // no title of the library has it
        var host = services.GetRequiredService<AppHost>();
        host.Start();
        try
        {
            await Wait.UntilAsync(() => stored.GetTitle(CacheScope.Library, 949, TitleKind.Movie) is null, TimeSpan.FromSeconds(20));
        }
        finally
        {
            await host.StopAsync().WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken); // it waits a day between runs
            await services.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Startup_LooksForTheCreditsOfTheFilesItHas_AndClosingEndsTheSearch()
    {
        var (services, _) = await TwoMovies(new SteppedClock());
        var credits = services.GetRequiredService<CreditsStore>();
        var search = services.GetRequiredService<CreditsBackfill>();
        Assert.All(credits.Files(), f => Assert.True(f.Due));

        await RunAsync(services, async _ => await Ui.WaitUntil(() => credits.Files() is { Count: 2 } files && files.All(f => !f.Due)));

        Assert.True(search.WhenIdleAsync().IsCompleted);
    }

    // Saving an OMDb key is the moment the library's titles can get their IMDb ratings, so nothing else has to ask.
    [AvaloniaFact]
    public async Task AKeySavedInSettings_StartsFetchingTheImdbRatingsTheLibraryLacks()
    {
        var services = Build(Path.Combine(_dir, "library.db"));

        await RunAsync(services, async _ =>
        {
            var hub = services.GetRequiredService<ActivityHub>();
            services.GetRequiredService<MetadataCacheStore>().PutTitle(
                CacheScope.Library,
                new TitleDetails(949, TitleKind.Movie, "Heat", 1995, null, null, 7.9, null, 170, [], ImdbId: "tt0113277"),
                DateTimeOffset.UtcNow,
                imdbFetchedAt: null);
            services.GetRequiredService<SettingsStore>().Update(s => s with { TmdbKey = "tmdb", OmdbKey = "omdb" });

            services.GetRequiredService<AppHost>().RetryKeys();

            await Ui.WaitUntil(() => hub.Recent.Any(e => e.Message == "Fetching IMDb ratings." && e.Hint == "1 left to fetch."));
        });
    }

    // The app's watcher as composed, on the app's clock and its 2 s debounce, so one test runs it end to end.
    public sealed class RealWatcher : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-host-").FullName;

        public void Dispose() => DeleteDataFolder(_dir);

        private ServiceProvider Build(string databasePath, TimeProvider? folderClock = null) =>
            Compose(_dir, databasePath, folderClock, watcherClock: null);

        [AvaloniaFact]
        public async Task FolderThatCantBeReadAtItsTurn_IsSkipped_AndStartupCarriesOn()
        {
            var clock = new ManualClock();
            var first = Directory.CreateDirectory(Path.Combine(_dir, "First")).FullName;
            var broken = Directory.CreateDirectory(Path.Combine(_dir, "Broken")).FullName;
            var last = Directory.CreateDirectory(Path.Combine(_dir, "Last")).FullName;
            await File.WriteAllBytesAsync(Path.Combine(broken, "Lost.S01E01.mkv"), new byte[4096]);
            await File.WriteAllBytesAsync(Path.Combine(last, "Heat.1995.mkv"), new byte[4096]);
            var services = Build(Path.Combine(_dir, "library.db"), clock);
            var store = services.GetRequiredService<FolderStore>();
            store.Add(first);
            var brokenFolder = store.Add(broken);
            var lastFolder = store.Add(last);
            var hub = services.GetRequiredService<ActivityHub>();
            var db = services.GetRequiredService<LibraryDatabase>();
            void Sql(string sql)
            {
                using var connection = db.Open();
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }

            // While the first folder scans, the folders table goes away, so the next folder's turn can't read it. The
            // table comes back as soon as that failure is logged, so the folder after it can be read again.
            hub.EntryLogged += entry =>
            {
                if (entry.Message.StartsWith("Couldn't scan", StringComparison.Ordinal) && entry.Message.Contains("Broken"))
                    Sql("ALTER TABLE folders_away RENAME TO folders");
            };
            using var gate = new FirstScanGate(hub);
            var files = services.GetRequiredService<FileStore>();

            await RunAsync(services, async _ =>
            {
                Assert.Empty(files.ByFolder(brokenFolder.Id)); // skipped
                Assert.Single(files.ByFolder(lastFolder.Id)); // the others still scanned
                Assert.Contains(brokenFolder.Id, hub.Current.FailedScanIds);
                Assert.Empty(hub.Current.FolderScans);
                Assert.DoesNotContain(hub.Recent, e => e.Message.StartsWith("Library update stopped", StringComparison.Ordinal));
                Assert.Equal(1, clock.PendingTimers); // the recheck timer is armed

                await File.WriteAllBytesAsync(Path.Combine(last, "Alien.1979.mkv"), new byte[4096]);
                await Ui.WaitUntil(() => files.ByFolder(lastFolder.Id).Count == 2); // and the watcher runs
            }, beforeStartupEnds: () =>
            {
                Assert.True(gate.Reached.Wait(TimeSpan.FromSeconds(10)), "startup never scanned");
                Sql("ALTER TABLE folders RENAME TO folders_away");
                gate.Dispose();
                return Task.CompletedTask;
            });
        }
    }
}
