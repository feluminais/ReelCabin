using System.Net;
using System.Security.Cryptography;
using System.Text;
using ReelCabin.Core;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Addons;
using ReelCabin.Core.Credits;
using ReelCabin.Core.Identification;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Imdb;
using ReelCabin.Core.Metadata.Omdb;
using ReelCabin.Core.Metadata.Wikidata;
using ReelCabin.Core.Metadata.Tmdb;
using ReelCabin.Core.Party;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Probing;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Updates;
using ReelCabin.Desktop.Player;
using ReelCabin.Desktop.Remote;
using ReelCabin.Desktop.Sharing;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Server;
using Microsoft.Extensions.DependencyInjection;

namespace ReelCabin.Desktop;

/// <summary>Where the app keeps its data. <see cref="Default"/> follows <see cref="AppPaths"/> (and so REELCABIN_DATA_DIR).</summary>
/// <param name="ErrorLog">Where unhandled exceptions go. Next to the settings file when not given.</param>
public sealed record DataPaths(string Database, string Settings, string Images, string? ErrorLog = null)
{
    public static DataPaths Default => new(AppPaths.DatabasePath, AppPaths.SettingsPath, AppPaths.ImagesDir, AppPaths.ErrorLogPath);

    /// <summary>What the last look for a newer release found, next to the settings file.</summary>
    public string Updates => Path.Combine(Path.GetDirectoryName(Settings) ?? ".", "updates.json");

    /// <summary>The sharing server's certificate, next to the settings file.</summary>
    public string Certificate => Path.Combine(Path.GetDirectoryName(Settings) ?? ".", "certificate.bin");

    /// <summary>IMDb's ratings as loaded from its files, next to the settings file.</summary>
    public string ImdbData => Path.Combine(Path.GetDirectoryName(Settings) ?? ".", "imdb.db");

    /// <summary>Pictures chosen as posters, next to the settings file. Unlike the image cache, nothing here can be fetched again.</summary>
    public string Posters => Path.Combine(Path.GetDirectoryName(Settings) ?? ".", "posters");

    /// <summary>Pictures chosen for people, next to the settings file. Like <see cref="Posters"/>, nothing here can be fetched again.</summary>
    public string People => Path.Combine(Path.GetDirectoryName(Settings) ?? ".", "people");

    /// <summary>The modules added on the Addons page, next to the settings file.</summary>
    public string Addons => Path.Combine(Path.GetDirectoryName(Settings) ?? ".", "addons");

    /// <summary>
    /// A viewer's unsent progress, next to the settings file. It holds bare file ids that mean nothing on another server or
    /// to another account, so each pair has its own file. The name is a hash because an account name can be anything.
    /// </summary>
    public string Outbox(string fingerprint, string accountName)
    {
        var who = SHA256.HashData(Encoding.UTF8.GetBytes($"{fingerprint.ToUpperInvariant()}\n{accountName}"));
        return Path.Combine(Path.GetDirectoryName(Settings) ?? ".", $"pending-progress-{Convert.ToHexStringLower(who.AsSpan(0, 16))}.json");
    }
}

/// <summary>What the shell gets from the mode it runs in.</summary>
/// <param name="IdentifyPending">Starts identifying what is pending. The task ends with the queue.</param>
/// <param name="RescanAll">The palette's "Rescan library", or null when this PC has nothing to scan.</param>
/// <param name="Folders">The Folders page, or null when the folders are on someone else's PC.</param>
/// <param name="Sharing">The Sharing page, which only the owner's PC has.</param>
/// <param name="Addons">The Addons page, or null on a joined PC: addons work on the library's files, which are on the owner's.</param>
internal sealed record ShellParts(
    Func<Task> IdentifyPending, Func<Task>? RescanAll, FoldersViewModel? Folders, SharingViewModel? Sharing, AddonsViewModel? Addons);

/// <summary>
/// Builds the service graph. Every Core service is a singleton. Building and resolving starts nothing (no scan, no
/// network): <see cref="AppHost.Start"/> does that. Dispose the provider with <c>DisposeAsync</c>, because
/// <see cref="PlaybackService"/> is only async-disposable.
/// </summary>
public static class Composition
{
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(30);

    // A phone reads its whole list at once.
    private const int MaxSaved = 1_000;

    public static ServiceProvider Build() => Build(DataPaths.Default);

    /// <param name="overrides">Runs last, so a test can replace a registration (for instance a Connectivity that never
    /// touches the network).</param>
    /// <param name="restart">How this run starts over, or null when it can't.</param>
    public static ServiceProvider Build(DataPaths paths, Action<IServiceCollection>? overrides = null, AppRestart? restart = null)
    {
        var services = new ServiceCollection();

        AddBasics(services, paths, restart);
        services.AddSingleton(AppCapabilities.Local);
        services.AddSingleton(_ => new LibraryDatabase(paths.Database));

        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            return new Connectivity(
                Connectivity.ProbeFor(sp.GetRequiredService<HttpClient>(), () => AppHost.ServiceInUse(settings.Load())),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ActivityHub>());
        });
        services.AddSingleton(sp => new MetadataCacheStore(sp.GetRequiredService<LibraryDatabase>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<EpisodeRatingStore>();
        services.AddSingleton(sp => new ApiBudget(sp.GetRequiredService<LibraryDatabase>(), sp.GetRequiredService<TimeProvider>()));

        // One TmdbClient: its request pacing is per instance.
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            return new TmdbClient(
                sp.GetRequiredService<HttpClient>(),
                () => settings.Load().TmdbKey,
                sp.GetRequiredService<ActivityHub>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ApiBudget>());
        });
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            return new OmdbClient(
                sp.GetRequiredService<HttpClient>(),
                () => settings.Load().OmdbKey,
                sp.GetRequiredService<ActivityHub>(),
                sp.GetRequiredService<ApiBudget>(),
                sp.GetRequiredService<TimeProvider>());
        });

        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            return new WikidataClient(
                sp.GetRequiredService<HttpClient>(),
                () => settings.Load().Wikidata,
                sp.GetRequiredService<ActivityHub>(),
                sp.GetRequiredService<ApiBudget>(),
                sp.GetRequiredService<TimeProvider>());
        });

        services.AddSingleton(_ => new ImdbDataset(paths.ImdbData));

        // The sources a title is read from: TMDB, OMDb, then Wikidata. The first that is on and knows the title answers, and
        // the others fill what that answer lacks.
        services.AddSingleton<TitleIdStore>();
        services.AddSingleton(sp => new SourceAnswerStore(sp.GetRequiredService<LibraryDatabase>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new TitleAssembler(
            [sp.GetRequiredService<TmdbClient>(), sp.GetRequiredService<OmdbClient>(), sp.GetRequiredService<WikidataClient>()],
            sp.GetRequiredService<TitleIdStore>(),
            sp.GetRequiredService<SourceAnswerStore>(),
            kind => sp.GetRequiredService<SettingsStore>().Load().WantedFields(kind)));

        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            return new MetadataSources(
                sp.GetRequiredService<TmdbClient>(),
                sp.GetRequiredService<OmdbClient>(),
                () => settings.Load().HasTmdbKey,
                () => settings.Load().HasOmdbKey,
                sp.GetRequiredService<TitleAssembler>(),
                sp.GetRequiredService<TitleIdStore>(),
                sp.GetRequiredService<WikidataClient>(),
                () => settings.Load().Wikidata);
        });

        // What the app reads titles through: stored answers first, then the sources that are on. IMDb ratings are added
        // to TMDB's titles from IMDb's file when it is loaded, and from OMDb with an OMDb key.
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            var titles = sp.GetRequiredService<TitleStore>();
            return new MetadataCache(
                sp.GetRequiredService<MetadataSources>(),
                sp.GetRequiredService<MetadataCacheStore>(),
                (tmdbId, kind) => titles.ByTmdb(tmdbId, kind) is not null, // every title the app keeps, saved ones too
                () => settings.Load().LeadRating,
                new ImdbRatings(sp.GetRequiredService<ImdbDataset>(), sp.GetRequiredService<OmdbClient>(), () => settings.Load().HasOmdbKey),
                sp.GetRequiredService<TimeProvider>(),
                () => settings.Load().HasImdbRatings,
                sp.GetRequiredService<ActivityHub>(),
                sp.GetRequiredService<TitleAssembler>().Lacks);
        });
        services.AddSingleton<IMetadataProvider>(sp => sp.GetRequiredService<MetadataCache>());
        // The other posters of a title are looked at once, while choosing one, so they are not cached.
        services.AddSingleton<IPosterSource>(sp => new KeyedPosters(sp.GetRequiredService<TmdbClient>(), sp.GetRequiredService<TitleIdStore>()));
        services.AddSingleton(_ => new CustomPosters(paths.Posters));
        services.AddSingleton(sp => new ImageCache(
            sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<Connectivity>(), paths.Images,
            custom: sp.GetRequiredService<CustomPosters>(), hub: sp.GetRequiredService<ActivityHub>()));

        services.AddSingleton(sp =>
        {
            var images = sp.GetRequiredService<ImageCache>();
            return new PosterLoader(images.GetAsync);
        });
        services.AddSingleton<WorkPause>();
        services.AddSingleton(sp => new EpisodeFrames(Path.Combine(paths.Images, "frames"), pause: sp.GetRequiredService<WorkPause>()));

        services.AddSingleton(sp => new FolderStore(sp.GetRequiredService<LibraryDatabase>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new FileStore(sp.GetRequiredService<LibraryDatabase>()));
        services.AddSingleton(sp => new ProgressStore(sp.GetRequiredService<LibraryDatabase>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new TitleStore(sp.GetRequiredService<LibraryDatabase>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new WatchlistStore(sp.GetRequiredService<LibraryDatabase>(), sp.GetRequiredService<TimeProvider>()));

        services.AddSingleton(sp => new LibraryScanner(
            sp.GetRequiredService<LibraryDatabase>(), sp.GetRequiredService<ActivityHub>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new LibraryWatcher(
            sp.GetRequiredService<LibraryScanner>(), sp.GetRequiredService<FolderStore>(), sp.GetRequiredService<ActivityHub>(),
            time: sp.GetRequiredService<TimeProvider>(), pause: sp.GetRequiredService<WorkPause>()));

        services.AddSingleton<IFileProbe>(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            return new FfprobeFileProbe(
                () => FfprobeLocation.Resolve(settings.Load().FfprobePath, AppContext.BaseDirectory),
                sp.GetRequiredService<ActivityHub>());
        });
        services.AddSingleton<IMediaInfoProbe>(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            return new FfprobeMediaInfoProbe(() => FfprobeLocation.Resolve(settings.Load().FfprobePath, AppContext.BaseDirectory));
        });
        services.AddSingleton(sp => new TitleTracksStore(sp.GetRequiredService<LibraryDatabase>()));
        services.AddSingleton(sp => new IdentificationService(
            sp.GetRequiredService<LibraryDatabase>(),
            sp.GetRequiredService<IMetadataProvider>(),
            sp.GetRequiredService<IFileProbe>(),
            sp.GetRequiredService<Connectivity>(),
            sp.GetRequiredService<SettingsStore>(),
            sp.GetRequiredService<ActivityHub>(),
            sp.GetRequiredService<TimeProvider>(),
            () => sp.GetRequiredService<MetadataSources>().StandingInFor));
        services.AddSingleton(sp => new MetadataRefresher(
            sp.GetRequiredService<MetadataCache>(),
            sp.GetRequiredService<TitleStore>(),
            sp.GetRequiredService<Connectivity>(),
            sp.GetRequiredService<ActivityHub>(),
            sp.GetRequiredService<TimeProvider>()));

        services.AddSingleton(sp => new ImdbDataUpdater(
            sp.GetRequiredService<HttpClient>(),
            sp.GetRequiredService<ImdbDataset>(),
            sp.GetRequiredService<SettingsStore>(),
            sp.GetRequiredService<MetadataCache>(),
            sp.GetRequiredService<MetadataRefresher>(),
            sp.GetRequiredService<TimeProvider>()));

        services.AddSingleton(sp => new ImdbBackfill(
            sp.GetRequiredService<MetadataCache>(),
            sp.GetRequiredService<MetadataRefresher>(),
            sp.GetRequiredService<SettingsStore>(),
            sp.GetRequiredService<ActivityHub>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<WorkPause>()));

        services.AddSingleton(sp => new FilePosters(
            new FilePosterStore(sp.GetRequiredService<LibraryDatabase>()),
            sp.GetRequiredService<FileStore>(),
            sp.GetRequiredService<IFileProbe>(),
            sp.GetRequiredService<CustomPosters>(),
            PosterPhoto.FromPicture,
            sp.GetRequiredService<WorkPause>()));

        services.AddSingleton(sp => new FieldsBackfill(
            sp.GetRequiredService<MetadataCache>(),
            sp.GetRequiredService<TitleStore>(),
            sp.GetRequiredService<ActivityHub>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<WorkPause>()));

        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            return new MetadataRenewal(
                sp.GetRequiredService<MetadataCache>(),
                sp.GetRequiredService<MetadataCacheStore>(),
                sp.GetRequiredService<TitleStore>(),
                () => settings.Load().HasTmdbKey,
                sp.GetRequiredService<ActivityHub>(),
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<WorkPause>());
        });

        services.AddSingleton(sp => new SeasonsBackfill(
            sp.GetRequiredService<MetadataCache>(),
            sp.GetRequiredService<TitleStore>(),
            sp.GetRequiredService<ActivityHub>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<WorkPause>()));

        services.AddSingleton(sp => new CreditsStore(sp.GetRequiredService<LibraryDatabase>()));
        services.AddSingleton<ICreditsLookup>(sp => sp.GetRequiredService<CreditsStore>());
        services.AddSingleton(sp =>
        {
            var hub = sp.GetRequiredService<ActivityHub>();
            var playback = sp.GetRequiredService<PlaybackService>();
            var streams = sp.GetRequiredService<StreamRegistry>();
            return new CreditsBackfill(
                sp.GetRequiredService<CreditsStore>(),
                sp.GetRequiredService<SettingsStore>(),
                hub,
                () => playback.IsPlaying || streams.Current.Count > 0 || hub.Current.FolderScans.Count > 0,
                sp.GetRequiredService<TimeProvider>());
        });

        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            var cache = sp.GetRequiredService<MetadataCache>();
            var refresher = sp.GetRequiredService<MetadataRefresher>();
            return new TmdbLinkBackfill(
                sp.GetRequiredService<TitleAssembler>(),
                sp.GetRequiredService<TitleStore>(),
                cache.Stored,
                async (key, kind, ct) => (await refresher.RefreshAsync(key, kind, ct).ConfigureAwait(false)).State,
                () => settings.Load().HasTmdbKey,
                sp.GetRequiredService<ActivityHub>());
        });

        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            return new LocalLibrary(
                sp.GetRequiredService<LibraryDatabase>(),
                sp.GetRequiredService<IMetadataProvider>(),
                timeProvider: sp.GetRequiredService<TimeProvider>(),
                shareSnapshots: true,
                cache: sp.GetRequiredService<MetadataCacheStore>(),
                posters: sp.GetRequiredService<CustomPosters>(),
                archiveDeleted: () => settings.Load().ArchiveDeleted);
        });
        services.AddSingleton<ILibrary>(sp => sp.GetRequiredService<LocalLibrary>());
        services.AddSingleton<IOwnerLibrary>(sp => sp.GetRequiredService<LocalLibrary>());
        services.AddSingleton<IWatchlist>(sp =>
        {
            var images = sp.GetRequiredService<ImageCache>();
            var library = sp.GetRequiredService<LocalLibrary>();
            var settings = sp.GetRequiredService<SettingsStore>();

            // Read once and kept from each save: the rule is asked for on every read of the list.
            var removal = settings.Load().Saved;
            settings.Changed += changed =>
            {
                if (changed.Saved == removal) return;
                removal = changed.Saved;
                library.NotifyChanged();
            };
            return new Watchlist(
                sp.GetRequiredService<WatchlistStore>(),
                sp.GetRequiredService<MetadataCache>(),
                library,
                (path, ct) => images.GetAsync(path, PosterLoader.CardWidth, ct),
                () => removal);
        });
        services.AddSingleton<IFacetSearch>(sp => new LocalFacetSearch(
            sp.GetRequiredService<ILibrary>(), sp.GetRequiredService<IWatchlist>()));
        services.AddSingleton(sp => new RecentSearchStore(sp.GetRequiredService<LibraryDatabase>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ISearchService>(sp => new SearchService(
            sp.GetRequiredService<ILibrary>(),
            sp.GetRequiredService<IMetadataProvider>(),
            sp.GetRequiredService<Connectivity>(),
            sp.GetRequiredService<TitleStore>(),
            recents: sp.GetRequiredService<RecentSearchStore>(),
            refresher: sp.GetRequiredService<MetadataRefresher>(),
            watchlist: sp.GetRequiredService<IWatchlist>(),
            lead: () => sp.GetRequiredService<SettingsStore>().Load().PageLeadRating));

        services.AddSingleton(sp => new LocalPlaybackSource(
            sp.GetRequiredService<FileStore>(),
            sp.GetRequiredService<ProgressStore>(),
            sp.GetRequiredService<TitleTracksStore>(),
            sp.GetRequiredService<ICreditsLookup>()));
        services.AddSingleton<IPlaybackSource>(sp => sp.GetRequiredService<LocalPlaybackSource>());
        services.AddSingleton(_ => new BuiltInPlayers(AppContext.BaseDirectory));
        services.AddSingleton(sp => new PlaybackService(
            sp.GetRequiredService<LocalPlaybackSource>(),
            sp.GetRequiredService<LocalPlaybackSource>(),
            sp.GetRequiredService<PlayerDetector>(),
            sp.GetRequiredService<SettingsStore>(),
            sp.GetRequiredService<ActivityHub>(),
            (player, tracks) => player.Id == PlayerDetector.BuiltInId
                ? sp.GetRequiredService<BuiltInPlayers>().Create(tracks)
                : PlayerSessionFactory.Create(player, tracks, sp.GetRequiredService<FileStore>().PathByName),
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IPlaybackService>(sp => sp.GetRequiredService<PlaybackService>());
        services.AddSingleton(sp =>
        {
            var playback = sp.GetRequiredService<PlaybackService>();
            return new PlayerWatcher(
                sp.GetRequiredService<SettingsStore>(), playback.AttachAsync, () => playback.CurrentPlayer, hub: sp.GetRequiredService<ActivityHub>(),
                findByTitle: sp.GetRequiredService<FileStore>().PathByName);
        });

        services.AddSingleton(sp => new AddonManager(
            paths.Addons, sp.GetRequiredService<SettingsStore>(), AppVersion.Running, sp.GetRequiredService<ActivityHub>()));
        services.AddSingleton(sp => new PersonalRatings(
            sp.GetRequiredService<AddonManager>(), sp.GetRequiredService<ActivityHub>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new OtherMediaService(
            sp.GetRequiredService<AddonManager>(), sp.GetRequiredService<IOwnerLibrary>(), sp.GetRequiredService<ActivityHub>()));
        AddSharing(services, paths);

        services.AddSingleton(FolderRecheck.Default);
        services.AddSingleton<AppHost>();
        services.AddSingleton(sp => new FolderActions(
            sp.GetRequiredService<FolderStore>(),
            sp.GetRequiredService<LibraryWatcher>(),
            sp.GetRequiredService<AppHost>(),
            sp.GetRequiredService<LocalLibrary>(),
            sp.GetRequiredService<ActivityHub>()));
        services.AddSingleton<IFolderActions>(sp => sp.GetRequiredService<FolderActions>());

        services.AddSingleton(sp =>
        {
            var dialogs = sp.GetRequiredService<Dialogs>();
            return new SharingViewModel(
                new SharingServices(
                    sp.GetRequiredService<SharingController>(),
                    sp.GetRequiredService<AccountService>(),
                    sp.GetRequiredService<AccountStore>(),
                    sp.GetRequiredService<DeviceStore>(),
                    sp.GetRequiredService<InviteStore>(),
                    sp.GetRequiredService<StreamRegistry>(),
                    sp.GetRequiredService<SharingLog>(),
                    sp.GetRequiredService<SignInGuard>(),
                    sp.GetRequiredService<IOwnerLibrary>(),
                    sp.GetRequiredService<SettingsStore>(),
                    sp.GetRequiredService<StartWithWindows>(),
                    sp.GetRequiredService<ActivityHub>(),
                    sp.GetRequiredService<TimeProvider>(),
                    sp.GetRequiredService<PairingCodes>(),
                    sp.GetRequiredService<IFirewall>()),
                new SharingDialogs((question, yes, danger) => dialogs.ConfirmAsync(question, yes, danger), dialogs.ShowSharingPanelAsync,
                    dialogs.CopyAsync,
                    port =>
                    {
                        sp.GetRequiredService<GuideViewModel>().OpenSharing(port);
                        return Task.CompletedTask;
                    },
                    sp.GetRequiredService<ModeSwitch>().ConnectToServerAsync,
                    dialogs.PickSaveTextFileAsync));
        });

        services.AddSingleton(sp => new PlayerExitPrompt(
            sp.GetRequiredService<IPlaybackService>(), sp.GetRequiredService<Dialogs>().AskClosePlayerAsync,
            () => sp.GetRequiredService<BuiltInPlayers>().Current is not null));
        services.AddSingleton(sp =>
        {
            var dialogs = sp.GetRequiredService<Dialogs>();
            return new FoldersViewModel(
                sp.GetRequiredService<ILibrary>(),
                sp.GetRequiredService<IFolderActions>(),
                sp.GetRequiredService<ActivityHub>(),
                () => dialogs.PickFolderAsync("Choose folder"),
                prompt => dialogs.ConfirmAsync(prompt.Question, prompt.Yes, danger: true, detail: prompt.Detail),
                pickTarget: startIn => dialogs.PickFolderAsync("Move to", startIn),
                copy: dialogs.CopyAsync,
                titles: sp.GetRequiredService<TitleServices>); // later: they need the shell, which needs this page
        });
        services.AddSingleton(sp =>
        {
            var dialogs = sp.GetRequiredService<Dialogs>();
            return new AddonsViewModel(
                sp.GetRequiredService<AddonManager>(),
                sp.GetRequiredService<ActivityHub>(),
                dialogs.PickAddonAsync,
                (prompt, danger) => dialogs.ConfirmAsync(prompt.Question, prompt.Yes, danger, prompt.Detail),
                FileExplorer.Open);
        });
        services.AddSingleton(sp =>
        {
            var host = sp.GetRequiredService<AppHost>();
            return new ShellParts(
                () => Task.Run(host.IdentifyPendingAsync),
                sp.GetRequiredService<FolderActions>().RescanAllAsync,
                sp.GetRequiredService<FoldersViewModel>(),
                sp.GetRequiredService<SharingViewModel>(),
                sp.GetRequiredService<AddonsViewModel>());
        });
        services.AddSingleton(sp =>
        {
            var dialogs = sp.GetRequiredService<Dialogs>();
            return new ModeSwitch(
                sp.GetRequiredService<SettingsStore>(),
                sp.GetRequiredService<AppRestart>(),
                sp.GetRequiredService<ActivityHub>(),
                sp.GetRequiredService<StartWithWindows>(),
                dialogs.ShowConnectAsync,
                Environment.MachineName,
                question => dialogs.ConfirmAsync(question, "Connect"));
        });
        AddViewModels(services);
        overrides?.Invoke(services);

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    /// <summary>What every run of the app has, whoever's library it shows. Each adds its own <see cref="BuiltInPlayers"/>.</summary>
    internal static void AddBasics(IServiceCollection services, DataPaths paths, AppRestart? restart)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(restart ?? AppRestart.Unavailable);
        services.AddSingleton(sp => new ActivityHub(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp =>
        {
            var store = new SettingsStore(paths.Settings);
            // The hub is asked for when it happens: a file can turn corrupt at any read.
            store.CorruptKept += kept => SettingsNotice.LogReset(sp.GetRequiredService<ActivityHub>(), kept);
            return store;
        });
        services.AddSingleton<ISleepBlocker>(_ => new SleepBlocker());
        services.AddSingleton<KeepAwake>();
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<SettingsStore>();
            return new ErrorReporter(
                sp.GetRequiredService<ActivityHub>(),
                paths.ErrorLog ?? Path.Combine(Path.GetDirectoryName(paths.Settings) ?? ".", "error.log"),
                () => settings.Load().TmdbKey,
                omdbKey: () => settings.Load().OmdbKey);
        });
        services.AddSingleton(sp => PlayerDetector.CreateDefault(
            sp.GetRequiredService<ActivityHub>(), () => sp.GetRequiredService<BuiltInPlayers>().IsAvailable));
        // One client for TMDB, the connectivity probe, images and the release check. It is created by hand, not through
        // IHttpClientFactory, whose default logging would write request URLs (with api_key) to the log.
        services.AddSingleton(_ => CreateHttpClient());
        services.AddSingleton(_ => new PersonPictures(paths.People));
        services.AddSingleton(sp => new UpdateChecker(
            sp.GetRequiredService<HttpClient>(), sp.GetRequiredService<SettingsStore>(), sp.GetRequiredService<ActivityHub>(),
            paths.Updates, AppVersion.Running, sp.GetRequiredService<TimeProvider>()));
    }

    /// <summary>
    /// The shell and its pages. Each composition supplies <see cref="ILibrary"/>, <see cref="ISearchService"/>,
    /// <see cref="IPlaybackService"/>, <see cref="IPartyService"/>, <see cref="PosterLoader"/>, <see cref="AppCapabilities"/>
    /// and <see cref="ShellParts"/>.
    /// </summary>
    internal static void AddViewModels(IServiceCollection services)
    {
        services.AddSingleton<Dialogs>();
        services.AddSingleton(sp => new PartySession(
            sp.GetRequiredService<IPartyService>(), sp.GetRequiredService<IPlaybackService>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new PartyBarViewModel(
            sp.GetRequiredService<PartySession>(), sp.GetRequiredService<IPartyService>(), sp.GetRequiredService<ActivityHub>()));
        services.AddSingleton(sp => new PartyChatViewModel(
            sp.GetRequiredService<PartySession>(), sp.GetRequiredService<PartyBarViewModel>(), sp.GetRequiredService<SettingsStore>(),
            sp.GetRequiredService<ActivityHub>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp =>
        {
            var dialogs = sp.GetRequiredService<Dialogs>();
            var capabilities = sp.GetRequiredService<AppCapabilities>();
            return new SettingsViewModel(
                sp.GetRequiredService<SettingsStore>(),
                sp.GetRequiredService<PlayerDetector>(),
                sp.GetRequiredService<ActivityHub>(),
                dialogs.PickProgramAsync,
                dialogs.OpenUrl,
                capabilities,
                sp.GetService<AccountViewModel>(),
                // Asked for at the press: the guide is built on this page's view model.
                capabilities.Connection is null
                    ? () => sp.GetRequiredService<GuideViewModel>().OpenAt(GuidePage.Keys)
                    : null,
                sp.GetService<EpisodeRatingStore>() is { } edits && sp.GetService<MetadataCache>() is { } metadata
                    ? new EditedRatingsViewModel(edits, metadata, sp.GetRequiredService<ActivityHub>(),
                        () => sp.GetRequiredService<RatingSwitches>().Sources, sp.GetService<ImdbDataset>(),
                        sp.GetService<OmdbClient>(), sp.GetService<SourceAnswerStore>(), sp.GetRequiredService<UndoNoticeViewModel>())
                    : null,
                sp.GetService<AppHost>() is { } host ? host.RetryKeys : null,
                capabilities.Connection is null ? FollowChecks.ThisPc : null,
                sp.GetService<ImdbDataset>() is { } imdbData && sp.GetService<ImdbDataUpdater>() is { } imdbUpdater
                    ? new ImdbDataViewModel(imdbData, imdbUpdater, sp.GetRequiredService<ActivityHub>())
                    : null,
                capabilities.Connection is null ? sp.GetRequiredService<TmdbClient>().VerifyKeyAsync : null,
                capabilities.Connection is null ? sp.GetRequiredService<OmdbClient>().VerifyKeyAsync : null,
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<UndoNoticeViewModel>(),
                sp.GetService<PersonalRatings>());
        });
        services.AddSingleton(sp => new UndoNoticeViewModel(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<GuideViewModel>();
        services.AddSingleton(sp =>
        {
            var switches = new RatingSwitches(
                sp.GetRequiredService<SettingsStore>(), sp.GetService<PersonalRatings>()); // only this PC's own library has them
            var hub = sp.GetRequiredService<ActivityHub>();
            if (sp.GetService<ImdbDataUpdater>() is { } pack)
            {
                // Counts of missing IMDb scores were made before the pack changed: an open show counts again as its
                // graph reloads, and any other show when it is next opened.
                pack.RatingsChanged += () =>
                {
                    switches.NoteDataChanged();
                    hub.ResolveAll(key => key.StartsWith(EpisodeGraphViewModel.MissingKeyPrefix, StringComparison.Ordinal)
                        && key.EndsWith($":{RatingSource.Imdb}", StringComparison.Ordinal));
                };
            }

            if (sp.GetService<ImdbBackfill>() is { } backfill) backfill.RatingsChanged += switches.NoteDataChanged;
            return switches;
        });
        services.AddSingleton(sp =>
        {
            var dialogs = sp.GetRequiredService<Dialogs>();
            var settings = sp.GetRequiredService<SettingsStore>();
            var detector = sp.GetRequiredService<PlayerDetector>();
            return new PlaybackLauncher(sp.GetRequiredService<IPlaybackService>(), sp.GetRequiredService<ActivityHub>(),
                dialogs.AskFinishedAsync, async () =>
                {
                    var (players, saved) = await Task.Run(() =>
                    {
                        var saved = settings.Load();
                        var players = detector.Installed(saved).Where(p => PlayerSessionFactory.SupportsTrackPreferences(p.Id)).ToList();
                        return (players, saved);
                    });
                    return await dialogs.ChooseTracksAsync(players, saved.DefaultPlayerId, saved.PlaybackTracks ?? new());
                });
        });
        services.AddSingleton(sp =>
        {
            var dialogs = sp.GetRequiredService<Dialogs>();
            var detector = sp.GetRequiredService<PlayerDetector>();
            var settings = sp.GetRequiredService<SettingsStore>();
            var ratings = sp.GetRequiredService<RatingSwitches>();
            return new TitleServices(
                sp.GetRequiredService<ILibrary>(),
                sp.GetRequiredService<ISearchService>(),
                sp.GetRequiredService<ActivityHub>(),
                sp.GetRequiredService<PosterLoader>(),
                sp.GetRequiredService<PlaybackLauncher>(),
                () => detector.Resolve(settings.Load())?.Name,
                dialogs.ConfirmDeleteAsync,
                sp.GetRequiredService<ShellParts>().IdentifyPending)
            {
                Notice = sp.GetRequiredService<UndoNoticeViewModel>(),
                ConfirmUnmatched = dialogs.ConfirmUnmatchedAsync,
                ConfirmFolderMatch = dialogs.ConfirmFolderMatchAsync,
                ConfirmEpisodeRepair = dialogs.ConfirmEpisodeRepairAsync,
                Capabilities = sp.GetRequiredService<AppCapabilities>(),
                Players = () =>
                {
                    var current = settings.Load();
                    var chosen = detector.Resolve(current)?.Id;
                    return detector.Installed(current).Select(p => new PlayerChoice(p.Id, p.Name, p.Id == chosen, p.ExePath)).ToList();
                },
                Ratings = ratings,
                Looks = new ListLooks(settings),
                CollectionLooks = new CollectionLooks(settings),
                EpisodeRatings = sp.GetService<EpisodeRatingStore>(),
                LeadRating = () => ratings.PageLead,
                ShowCastEpisodeCount = () => settings.Load().ShowCastEpisodeCount,
                ShowSeriesEpisodeCounts = () => ratings.SeriesEpisodeCounts,
                ShowEpisodeFrames = () => settings.Load().ShowEpisodeFrames,
                PageFields = kind => settings.Load().TitlePage.Shown(kind),
                OpenSite = new SiteOpener(settings, dialogs.AskAsync, dialogs.OpenUrl, sp.GetRequiredService<ActivityHub>()).OpenAsync,
                TakeFrame = sp.GetService<EpisodeFrames>() is { } frames ? frames.GetAsync : null, // only this PC's own library has one
                TakeFrameAt = sp.GetService<EpisodeFrames>() is { } moments ? moments.GetAtAsync : null,
                ReadLength = VideoLength.ReadAsync,
                OtherMedia = sp.GetService<OtherMediaService>(),
                Owner = sp.GetService<IOwnerLibrary>(), // only this PC's own library takes edits
                Collections = sp.GetService<ICollectionLibrary>(),
                FillSeasons = sp.GetService<SeasonsBackfill>() is { } seasons // only this PC's own library has one
                    ? (titleId, tmdbId) => Task.Run(() => seasons.FillAsync(titleId, tmdbId, CancellationToken.None))
                    : null,
                Watchlist = sp.GetService<IWatchlist>(), // only this PC's own library has one
                PosterSource = sp.GetService<IPosterSource>(),
                People = new PersonPhotos(
                    sp.GetRequiredService<PosterLoader>(), sp.GetRequiredService<PersonPictures>(),
                    () => dialogs.PickImageAsync("Choose a picture"), dialogs.ShowMessageAsync, sp.GetRequiredService<ActivityHub>()),
                Party = sp.GetRequiredService<PartyBarViewModel>(),
                TitleTracks = sp.GetService<TitleTracksStore>(),
                MediaInfo = sp.GetService<IMediaInfoProbe>(),
                GlobalTracks = () => settings.Load().PlaybackTracks ?? new(),
                Confirm = prompt => dialogs.ConfirmAsync(prompt.Question, prompt.Yes, danger: true, detail: prompt.Detail),
                Dialogs = new CardDialogs(
                    dialogs.AskNameAsync,
                    (question, yes) => dialogs.ConfirmAsync(question, yes, danger: true),
                    dialogs.ChoosePosterAsync,
                    question => dialogs.ChooseMatchAsync(answer => new FixMatchPickerViewModel(
                        sp.GetRequiredService<ISearchService>(), sp.GetRequiredService<PosterLoader>(), sp.GetRequiredService<ActivityHub>(),
                        question, answer, ratings.Current)),
                    dialogs.ShowMessageAsync,
                    () => dialogs.PickImageAsync())
                {
                    ChooseEpisode = dialogs.ChooseEpisodeAsync,
                    EditTitleTracks = dialogs.EditTitleTracksAsync,
                    ShowMediaInfo = dialogs.ShowMediaInfoAsync,
                    ChooseCollectionPoster = dialogs.ChooseCollectionPosterAsync,
                    ChooseDrawing = dialogs.ChooseDrawingAsync,
                    SetAside = dialogs.AskSetAsideAsync,
                    AskFolderKind = dialogs.AskFolderKindAsync,
                    PickPicture = dialogs.PickPictureAsync,
                    EditCollectionLook = dialogs.EditCollectionLookAsync,
                    ViewPoster = dialogs.ViewPosterAsync,
                    PickSavePicture = dialogs.PickSavePictureAsync,
                    Rate = dialogs.Rate,
                },
            };
        });

        services.AddSingleton(sp => new PlayerModel(PartsOf(sp)));

        services.AddSingleton(sp => new StatusBarViewModel(
            sp.GetRequiredService<ActivityHub>(), sp.GetRequiredService<Dialogs>().OpenUrl, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new ActivityPanelViewModel(
            sp.GetRequiredService<ActivityHub>(), sp.GetRequiredService<Dialogs>().OpenUrl));
        services.AddSingleton(sp =>
        {
            var parts = sp.GetRequiredService<ShellParts>();
            var dialogs = sp.GetRequiredService<Dialogs>();
            var settingsPage = sp.GetRequiredService<SettingsViewModel>();
            // A viewer's searches and titles are answered with the owner's keys.
            var guide = sp.GetRequiredService<AppCapabilities>().Connection is null
                ? sp.GetRequiredService<GuideViewModel>()
                : null;
            return new MainWindowViewModel(
                sp.GetRequiredService<ILibrary>(),
                sp.GetRequiredService<StatusBarViewModel>(),
                sp.GetRequiredService<ActivityPanelViewModel>(),
                sp.GetRequiredService<ActivityHub>(),
                parts.Folders,
                settingsPage,
                sp.GetRequiredService<PosterLoader>(),
                sp.GetRequiredService<TitleServices>(),
                parts.RescanAll,
                sp.GetRequiredService<TimeProvider>(),
                parts.Sharing,
                sp.GetRequiredService<AppCapabilities>(),
                sp.GetService<ConnectionPanelViewModel>(),
                sp.GetService<IFacetSearch>(),
                guide,
                parts.Addons);
        });
    }

    private static PlayerParts PartsOf(IServiceProvider sp)
    {
        var titles = sp.GetRequiredService<TitleServices>();
        var (source, library) = (sp.GetRequiredService<IPlaybackSource>(), sp.GetRequiredService<ILibrary>());
        var (tracks, credits) = (sp.GetService<TitleTracksStore>(), sp.GetService<CreditsStore>());
        async Task<string?> StillAsync(int fileId, CancellationToken ct) =>
            titles.ShowEpisodeFrames() ? await titles.FrameOfFileAsync(fileId, ct) : null;

        return new PlayerParts(
            sp.GetRequiredService<SettingsStore>(), sp.GetRequiredService<IPlaybackService>(),
            sp.GetRequiredService<ActivityHub>(), sp.GetRequiredService<TimeProvider>())
        {
            Find = film => FilmFacts.Find(film, source, library) is { } facts
                ? facts with { HasOwnCredits = credits?.HasOwn(facts.FileId) == true }
                : null,
            Still = StillAsync,
            Cover = async (film, ct) => (film.EpisodeLine is null ? null : await StillAsync(film.FileId, ct))
                ?? (film.PosterPath is { } poster ? await titles.Posters.LoadAsync(poster, ct) : null),
            Previews = sp.GetService<IQualitySource>() is null ? sp.GetRequiredService<BuiltInPlayers>().Previews : null,
            OtherPlayers = () => titles.Players().Where(p => p.Id != PlayerDetector.BuiltInId).ToList(),
            UsualTracks = titles.GlobalTracks,
            KeepTracks = tracks is null ? null : (title, kept) =>
            {
                tracks.Set(title, kept);
                _ = titles.RefreshEditedTracksAsync();
            },
            Credits = credits,
            Party = sp.GetRequiredService<PartySession>(),
            People = sp.GetRequiredService<PartyBarViewModel>(),
            Chat = sp.GetRequiredService<PartyChatViewModel>(),
            Quality = sp.GetService<IQualitySource>(),
        };
    }

    // The controller asks for the server only when sharing first comes on, so a single-user run never builds it.
    private static void AddSharing(IServiceCollection services, DataPaths paths)
    {
        services.AddSingleton(sp => new AccountStore(sp.GetRequiredService<LibraryDatabase>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new DeviceStore(sp.GetRequiredService<LibraryDatabase>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new InviteStore(sp.GetRequiredService<LibraryDatabase>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new SharingLog(sp.GetRequiredService<LibraryDatabase>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new SignInGuard(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new AccountService(
            sp.GetRequiredService<LibraryDatabase>(),
            sp.GetRequiredService<AccountStore>(),
            sp.GetRequiredService<DeviceStore>(),
            sp.GetRequiredService<InviteStore>(),
            sp.GetRequiredService<SignInGuard>(),
            sp.GetRequiredService<SharingLog>()));

        services.AddSingleton(sp =>
        {
            var codes = new PairingCodes(sp.GetRequiredService<TimeProvider>());
            // A code for an account that was just disabled, removed or reset goes with it.
            sp.GetRequiredService<AccountService>().AccountClosed += codes.StopFor;
            return codes;
        });
        services.AddSingleton(_ => new CertificateStore(paths.Certificate));
        services.AddSingleton(sp => new StreamRegistry(sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<KeepAwake>()));
        services.AddSingleton(sp => new ViewerAccess(sp.GetRequiredService<LibraryDatabase>(), sp.GetRequiredService<LocalLibrary>()));
        services.AddSingleton(sp =>
        {
            var owner = sp.GetRequiredService<LocalLibrary>();
            var provider = sp.GetRequiredService<IMetadataProvider>();
            var connectivity = sp.GetRequiredService<Connectivity>();
            var titles = sp.GetRequiredService<TitleStore>();
            var access = sp.GetRequiredService<ViewerAccess>();
            var searches = new ViewerSearches(viewer => new SearchService(owner.ForViewer(viewer), provider, connectivity, titles, access, viewer));
            sp.GetRequiredService<AccountService>().AccountClosed += searches.Forget;
            return searches;
        });
        services.AddSingleton(sp => new SharedLibrary(
            sp.GetRequiredService<LocalLibrary>(),
            sp.GetRequiredService<ViewerAccess>(),
            sp.GetRequiredService<FileStore>(),
            sp.GetRequiredService<ProgressStore>(),
            sp.GetRequiredService<ViewerSearches>().For,
            sp.GetRequiredService<ImageCache>(),
            SavedLists(sp),
            new ImagePrefetch(
                sp.GetRequiredService<LocalLibrary>(),
                sp.GetRequiredService<TitleStore>(),
                sp.GetRequiredService<MetadataCacheStore>(),
                sp.GetRequiredService<ImageCache>(),
                sp.GetRequiredService<Connectivity>(),
                sp.GetRequiredService<TimeProvider>()),
            sp.GetRequiredService<IMediaInfoProbe>(),
            sp.GetRequiredService<CreditsStore>(),
            () => sp.GetRequiredService<AddonManager>().Quality));
        services.AddSingleton(sp =>
        {
            var owner = sp.GetRequiredService<LocalLibrary>();
            return new PartyHub(
                sp.GetRequiredService<ViewerAccess>(),
                (viewer, fileId) => owner.ForViewer(viewer).NextEpisodeFileAfter(fileId),
                sp.GetRequiredService<ProgressStore>().ResumeS,
                sp.GetRequiredService<TimeProvider>());
        });
        services.AddSingleton(sp => new SharingServer(
            sp.GetRequiredService<AccountService>(),
            sp.GetRequiredService<AccountStore>(),
            sp.GetRequiredService<DeviceStore>(),
            sp.GetRequiredService<SharedLibrary>(),
            sp.GetRequiredService<StreamRegistry>(),
            sp.GetRequiredService<SharingLog>(),
            sp.GetRequiredService<PairingCodes>(),
            sp.GetRequiredService<InviteStore>(),
            sp.GetRequiredService<PartyHub>(),
            time: sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new SharingController(
            sp.GetRequiredService<SettingsStore>(),
            sp.GetRequiredService<CertificateStore>(),
            sp.GetRequiredService<InviteStore>(),
            sp.GetRequiredService<StreamRegistry>(),
            sp.GetRequiredService<ActivityHub>(),
            sp.GetRequiredService<ViewerSearches>(),
            sp.GetRequiredService<SharingServer>,
            time: sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ITrayReason>(sp => new SharingTrayReason(sp.GetRequiredService<SharingController>()));
        // The owner watches together through this PC's own rooms, which the server's guests share while sharing is on.
        services.AddSingleton<IPartyService>(sp =>
        {
            var sharing = sp.GetRequiredService<SharingController>();
            var accounts = sp.GetRequiredService<AccountStore>();
            return new LocalPartyService(
                sp.GetRequiredService<PartyHub>(),
                () => sharing.Status == SharingStatus.On,
                () => accounts.Get(LibraryDatabase.OwnerId)?.Name ?? Environment.UserName);
        });

        services.AddSingleton<IRunKey, RegistryRunKey>();
        services.AddSingleton<IFirewall>(_ => new WindowsFirewall(Environment.ProcessPath ?? ""));
        services.AddSingleton(sp => new StartWithWindows(
            sp.GetRequiredService<SettingsStore>(),
            sp.GetRequiredService<IRunKey>(),
            Environment.ProcessPath ?? "",
            sp.GetRequiredService<ActivityHub>()));
    }

    // Each account's own list. The rule that takes titles off by themselves is the owner's setting, for the owner's list.
    private static Func<Viewer, Watchlist> SavedLists(IServiceProvider services)
    {
        var db = services.GetRequiredService<LibraryDatabase>();
        var time = services.GetRequiredService<TimeProvider>();
        var cache = services.GetRequiredService<MetadataCache>();
        var owner = services.GetRequiredService<LocalLibrary>();
        var settings = services.GetRequiredService<SettingsStore>();
        return viewer => new Watchlist(
            new WatchlistStore(db, time, viewer.UserId),
            cache,
            owner.ForViewer(viewer),
            removal: viewer.IsOwner ? () => settings.Load().Saved : null,
            limit: MaxSaved);
    }

    private static HttpClient CreateHttpClient()
    {
        var http = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        {
            Timeout = HttpTimeout,
            // A reply read whole into memory (TMDB, OMDb) stops here. The default is 2 GB. Downloads are streamed.
            MaxResponseContentBufferSize = 32 * 1024 * 1024,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(AppAgent.Name);
        return http;
    }
}
