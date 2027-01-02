using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using ReelCabin.Addons;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Addons;

public enum AddonState
{
    Off,
    Starting,
    On,
    Failed,
}

/// <summary>One package in the addons folder.</summary>
/// <param name="Id">The module's id, or the file name of a package that has none of its own.</param>
/// <param name="Allowed">Someone agreed to run exactly this package. One that was only put in the folder waits for that.</param>
/// <param name="SizeBytes">On the disk, unpacked files included.</param>
public sealed record AddonInfo(
    string Id, string Name, string Version, string? Description, long SizeBytes, AddonState State, AddonProblem Problem, bool Allowed);

/// <summary>
/// The modules in the addons folder: adding, turning on and off, removing, and calling them. Each runs in its own
/// <see cref="AssemblyLoadContext"/> with the rights of the app. A module that is broken, does not start or throws from
/// one of its hooks is <see cref="AddonState.Failed"/>, and the app goes on without it.
/// </summary>
/// <remarks>
/// The folder holds the packages, <c>unpacked</c> with one folder for each version in use, <c>temp</c>, and <c>data</c> with
/// what the modules keep, which outlives them.
/// </remarks>
public sealed class AddonManager(string folder, SettingsStore settings, string appVersion, ActivityHub hub) : IAsyncDisposable
{
    private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _changing = new(1, 1);
    private readonly CancellationTokenSource _closing = new();
    private readonly Lock _gate = new();
    private List<Installed> _installed = [];
    private Task _stopping = Task.CompletedTask; // the modules that broke and have yet to end
    private bool _disposed;

    /// <summary>Raised off the lock, on any thread, when <see cref="All"/> changed.</summary>
    public event Action? Changed;

    /// <summary>Where packages go. It is made when the first one is added.</summary>
    public string Folder => folder;

    /// <summary>In the order of their file names.</summary>
    public IReadOnlyList<AddonInfo> All
    {
        get
        {
            lock (_gate) return [.. _installed.Select(one => one.ToInfo())];
        }
    }

    /// <summary>The running quality module, or null. Asked for at each use: it can go at any moment.</summary>
    public IQualityAddon? Quality => Running<IQualityAddon>();

    /// <summary>The running ratings module, or null. Another object after each start.</summary>
    public IRatingsAddon? Ratings => Running<IRatingsAddon>();

    /// <summary>The running module for other videos, or null.</summary>
    public IOtherMediaAddon? OtherMedia => Running<IOtherMediaAddon>();

    internal TimeSpan StartLimit { get; init; } = TimeSpan.FromSeconds(30);

    private string Unpacked => Path.Combine(folder, "unpacked");

    /// <summary>The module has kept something that stays when it is removed.</summary>
    public bool KeepsData(string id) => Directory.Exists(DataOf(id)) && Directory.EnumerateFileSystemEntries(DataOf(id)).Any();

    /// <summary>Finds the packages and starts those that are allowed and on. Never throws for a module's sake.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        await _changing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!Directory.Exists(folder)) return;

            var found = await Task.Run(Find, ct).ConfigureAwait(false);
            lock (_gate) _installed = found;
            DeleteUnusedFolders();
            RaiseChanged();

            foreach (var one in found.Where(one => one is { Problem: AddonProblem.None, Allowed: true, TurnedOff: false }))
            {
                if (File.Exists(MarkerOf(one)))
                {
                    // The app went down while this one was starting. Trying again by itself could keep it from ever opening.
                    Fail(one, AddonProblem.Crashed);
                    continue;
                }

                await RunAsync(one, ct).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"The addons folder could not be read: {e}");
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>Reads a package someone wants to add. Nothing of it runs.</summary>
    /// <exception cref="AddonPackageException">It can't be used here.</exception>
    public async Task<AddonPackage> ReadAsync(string path, CancellationToken ct)
    {
        var package = await Task.Run(() => AddonPackage.Read(path), ct).ConfigureAwait(false);
        return package.ProblemIn(appVersion) is var problem and not AddonProblem.None ? throw new AddonPackageException(problem) : package;
    }

    /// <summary>
    /// Adds a package and starts it. Ask first: from here on its code has every right the app has. It takes the place of
    /// the same module's package.
    /// </summary>
    /// <param name="package">From <see cref="ReadAsync"/>. A file that changed since is refused.</param>
    /// <param name="ct">Stops waiting, not a module that has started.</param>
    /// <exception cref="AddonPackageException">The file changed, or does not unpack.</exception>
    /// <exception cref="IOException">The folder or the settings can't be written.</exception>
    public async Task AddAsync(AddonPackage package, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(package);

        await _changing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var id = package.Manifest.Id;
            var target = Path.Combine(folder, id + AddonPackage.Extension);
            Directory.CreateDirectory(folder);
            var copy = target + ".new";
            try
            {
                await Task.Run(() => File.Copy(package.Path, copy, overwrite: true), ct).ConfigureAwait(false);
                var copied = package with { Path = copy };
                await Task.Run(() => UnpackOnce(copied), ct).ConfigureAwait(false);

                var before = Named(id);
                var running = before.Find(old => old.State == AddonState.On);
                foreach (var old in before) await StopAsync(old).ConfigureAwait(false);
                try
                {
                    foreach (var old in before.Where(old => old.File != target)) File.Delete(old.File);
                    File.Move(copy, target, overwrite: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Something holds the old file, such as a virus scanner. The old one stays the one that is added.
                    if (running is not null) await RunAsync(running, ct).ConfigureAwait(false);
                    throw;
                }
            }
            finally
            {
                File.Delete(copy);
            }

            Remember(id, saved => saved with { Allowed = package.Sha256, Off = false });
            var added = new Installed(target, package with { Path = target }) { Allowed = true };
            lock (_gate)
            {
                _installed = [.. _installed.Where(one => one.Id != id && one.Package?.Manifest.Id != id).Append(added)
                    .OrderBy(one => one.File, StringComparer.OrdinalIgnoreCase)];
            }

            DeleteUnusedFolders();
            await RunAsync(added, ct).ConfigureAwait(false);
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>Starts a module that is off or failed. Ask first when it is not <see cref="AddonInfo.Allowed"/> yet.</summary>
    public async Task TurnOnAsync(string id, CancellationToken ct)
    {
        await _changing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (Get(id) is not { Package: { } package } one || one.State is AddonState.On) return;
            if (one.Problem is not (AddonProblem.None or AddonProblem.Crashed)) return;

            Remember(id, saved => saved with { Allowed = package.Sha256, Off = false });
            lock (_gate) (one.Allowed, one.TurnedOff) = (true, false);
            await RunAsync(one, ct).ConfigureAwait(false);
        }
        finally
        {
            _changing.Release();
        }
    }

    public async Task TurnOffAsync(string id, CancellationToken ct)
    {
        await _changing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Get(id) is not { } one) return;

            Remember(id, saved => saved with { Off = true });
            lock (_gate) one.TurnedOff = true;
            await StopAsync(one).ConfigureAwait(false);
            File.Delete(MarkerOf(one));
            Set(one, AddonState.Off, one.Problem == AddonProblem.Crashed ? AddonProblem.None : one.Problem);
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>Stops a module and deletes its package, its files and its settings. What it keeps in its data folder stays.</summary>
    public async Task RemoveAsync(string id, CancellationToken ct)
    {
        await _changing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Get(id) is not { } one) return;

            await StopAsync(one).ConfigureAwait(false);
            try
            {
                File.Delete(one.File);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // It stays, but it no longer runs.
                Set(one, one.State == AddonState.On ? AddonState.Off : one.State, one.Problem);
                throw;
            }

            File.Delete(MarkerOf(one));
            if (settings.Load().Addons?.ContainsKey(id) == true)
            {
                settings.Update(saved => saved with
                {
                    Addons = saved.Addons?.Where(pair => pair.Key != id).ToDictionary(StringComparer.Ordinal),
                });
            }

            lock (_gate) _installed = [.. _installed.Where(other => other != one)];
            DeleteUnusedFolders();
            RaiseChanged();
        }
        finally
        {
            _changing.Release();
        }
    }

    /// <summary>Stops every module. The next start of the app runs them again.</summary>
    public async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync().ConfigureAwait(false); // a module still starting gives up its turn
        await _changing.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _disposed = true;

            List<Installed> all;
            lock (_gate) all = _installed;
            await Task.WhenAll(all.Select(StopAsync)).ConfigureAwait(false);

            // Read only now: one that broke a moment ago is in it, and no other can join.
            Task stopping;
            lock (_gate) stopping = _stopping;
            await stopping.ConfigureAwait(false);
        }
        finally
        {
            _changing.Release();
        }
    }

    private List<Installed> Find()
    {
        var saved = settings.Load().Addons;
        var found = new List<Installed>();
        foreach (var file in Directory.GetFiles(folder, "*" + AddonPackage.Extension).Order(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var package = AddonPackage.Read(file);
                var one = new Installed(file, package) { Problem = package.ProblemIn(appVersion) };
                if (found.Exists(other => other.Id == package.Manifest.Id)) one.Problem = AddonProblem.Duplicate;
                else if (saved?.GetValueOrDefault(package.Manifest.Id) is { } known)
                    (one.Allowed, one.TurnedOff) = (known.Allowed == package.Sha256, known.Off);
                one.State = one.Problem == AddonProblem.None ? AddonState.Off : AddonState.Failed;
                found.Add(one);
            }
            catch (AddonPackageException e)
            {
                found.Add(new Installed(file, null) { State = AddonState.Failed, Problem = e.Problem });
            }
        }

        return found;
    }

    // Called with _changing held.
    private async Task RunAsync(Installed one, CancellationToken ct)
    {
        Set(one, AddonState.Starting, AddonProblem.None);
        var marker = MarkerOf(one);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, _closing.Token);
            limit.CancelAfter(StartLimit);
            await File.WriteAllTextAsync(marker, "", limit.Token).ConfigureAwait(false);

            // Off this thread and with a limit that does not rely on the module: it may block, or never answer.
            var starting = Task.Run(() => LoadAsync(one, limit.Token), CancellationToken.None);
            await starting.WaitAsync(limit.Token).ConfigureAwait(false);
            Set(one, AddonState.On, AddonProblem.None);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            await StopAsync(one).ConfigureAwait(false);
            if (ct.IsCancellationRequested || _closing.IsCancellationRequested)
            {
                Set(one, AddonState.Off, AddonProblem.None);
                return;
            }

            Trace.TraceWarning($"The module {one.Id} did not start: {e}");
            Fail(one, e is AddonPackageException broken ? broken.Problem : AddonProblem.Crashed);
        }
        finally
        {
            File.Delete(marker);
        }
    }

    private async Task LoadAsync(Installed one, CancellationToken ct)
    {
        var package = one.Package!;
        var home = UnpackOnce(package);
        var temp = Path.Combine(folder, "temp", one.Id);
        if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);

        var unpacked = new DirectoryInfo(home).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);
        var context = new ModuleContext(one.Id, home);
        lock (_gate) (one.Context, one.UnpackedBytes) = (context, unpacked);
        var entry = context.LoadFile(Path.Combine(home, package.Manifest.EntryAssembly));
        var type = entry.GetExportedTypes().SingleOrDefault(type => type.IsClass && !type.IsAbstract && type.IsAssignableTo(typeof(IAddon)))
            ?? throw new AddonPackageException(AddonProblem.Broken);
        var addon = (IAddon)Activator.CreateInstance(type)!;
        lock (_gate) one.Addon = addon;

        await addon.StartAsync(new Host(one.Id, home, temp, DataOf(one.Id), settings), ct).ConfigureAwait(false);
        List<AddonGuard> hooks = [];
        if (addon is IQualityAddon quality) hooks.Add(new GuardedQuality(quality, e => OnBroke(one, e)));
        if (addon is IRatingsAddon ratings) hooks.Add(new GuardedRatings(ratings, e => OnBroke(one, e)));
        if (addon is IOtherMediaAddon otherMedia) hooks.Add(new GuardedOtherMedia(otherMedia, e => OnBroke(one, e)));
        lock (_gate) one.Hooks = hooks;
    }

    private T? Running<T>() where T : class
    {
        lock (_gate) return _installed.Where(one => one.State == AddonState.On).SelectMany(one => one.Hooks).OfType<T>().FirstOrDefault();
    }

    // On whichever thread called the module. The state changes at once, and the module is stopped behind it.
    private void OnBroke(Installed one, Exception e)
    {
        Trace.TraceWarning($"The module {one.Id} failed: {e}");
        Fail(one, AddonProblem.Crashed);
        // It takes this run's parts before it returns, so one started right after is not stopped in its place.
        lock (_gate) _stopping = Task.WhenAll(_stopping, StopAsync(one));
    }

    private void Fail(Installed one, AddonProblem problem)
    {
        Set(one, AddonState.Failed, problem);
        hub.Log(ActivityLevel.Warning, $"{one.Name} stopped working", problem == AddonProblem.Crashed ? "Choose Enable on the Addons page." : null, $"addon:{one.Id}");
    }

    private void Set(Installed one, AddonState state, AddonProblem problem)
    {
        lock (_gate) (one.State, one.Problem) = (state, problem);
        if (state == AddonState.On) hub.Resolve($"addon:{one.Id}");
        RaiseChanged();
    }

    // The module gets a few seconds to end what it runs. Never throws.
    private async Task StopAsync(Installed one)
    {
        IAddon? addon;
        AssemblyLoadContext? context;
        lock (_gate)
        {
            (addon, context) = (one.Addon, one.Context);
            foreach (var hook in one.Hooks) hook.Close();
            (one.Addon, one.Context, one.Hooks) = (null, null, []);
        }

        try
        {
            if (addon is not null)
                await Task.Run(async () => await addon.DisposeAsync().ConfigureAwait(false)).WaitAsync(StopLimit).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The module {one.Id} did not stop cleanly: {e}");
        }

        context?.Unload();
    }

    private string UnpackOnce(AddonPackage package)
    {
        var home = HomeOf(package);
        if (Directory.Exists(home)) return home;

        Directory.CreateDirectory(Unpacked);
        package.Unpack(home);
        return home;
    }

    // Named after the content, so another version never lands in a folder that is still in use.
    private string HomeOf(AddonPackage package) => Path.Combine(Unpacked, $"{package.Manifest.Id}-{package.Sha256[..16]}");

    // What a module that has just stopped still holds open goes at the next start.
    private void DeleteUnusedFolders()
    {
        if (!Directory.Exists(Unpacked)) return;

        HashSet<string> used;
        lock (_gate)
        {
            used = _installed.Where(one => one.Package is not null).Select(one => HomeOf(one.Package!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        foreach (var unused in Directory.GetDirectories(Unpacked).Where(one => !used.Contains(one)))
        {
            try
            {
                Directory.Delete(unused, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceInformation($"An old module folder stays until the next start: {e.Message}");
            }
        }
    }

    private void Remember(string id, Func<AddonSettings, AddonSettings> change) => settings.Update(saved =>
    {
        var addons = saved.Addons?.ToDictionary(StringComparer.Ordinal) ?? new Dictionary<string, AddonSettings>(StringComparer.Ordinal);
        addons[id] = change(addons.GetValueOrDefault(id) ?? new AddonSettings());
        return saved with { Addons = addons };
    });

    private string DataOf(string id) => Path.Combine(folder, "data", id);

    private string MarkerOf(Installed one) => Path.Combine(folder, one.Id + ".starting");

    private Installed? Get(string id)
    {
        lock (_gate) return _installed.Find(one => one.Id == id);
    }

    private List<Installed> Named(string id)
    {
        lock (_gate) return _installed.FindAll(one => one.Package?.Manifest.Id == id);
    }

    private void RaiseChanged() => Changed?.Invoke();

    private sealed class Installed(string file, AddonPackage? package)
    {
        public string File => file;

        public AddonPackage? Package => package;

        // Set where the package is found. A duplicate goes by its file name, so both rows can be told apart.
        public string Id => package is null || Problem == AddonProblem.Duplicate ? Path.GetFileName(file) : package.Manifest.Id;

        public string Name => package?.Manifest.Name ?? Path.GetFileNameWithoutExtension(file);

        // The manager's lock guards everything below.
        public AddonState State { get; set; }

        public AddonProblem Problem { get; set; }

        public bool Allowed { get; set; }

        public bool TurnedOff { get; set; }

        // Known once it has run.
        public long UnpackedBytes { get; set; }

        public IAddon? Addon { get; set; }

        public AssemblyLoadContext? Context { get; set; }

        // What the app may call of it, each behind its guard.
        public IReadOnlyList<AddonGuard> Hooks { get; set; } = [];

        public AddonInfo ToInfo() => new(
            Id, Name, package?.Manifest.Version ?? "", package?.Manifest.Description, (package?.SizeBytes ?? 0) + UnpackedBytes, State, Problem, Allowed);
    }

    private sealed class Host(string id, string home, string temp, string data, SettingsStore settings) : IAddonHost
    {
        public string Folder => home;

        public string TempFolder => temp;

        public string DataFolder => data;

        public string? Option(string name) => settings.Load().Addons?.GetValueOrDefault(id)?.Options?.GetValueOrDefault(name);

        public void Log(string message) => Trace.TraceInformation($"[{id}] {message}");
    }

    /// <summary>
    /// One module's assemblies. They are read into memory, so nothing holds the files and a module can be replaced while
    /// the app runs. What the package doesn't bring comes from the app, the contracts always.
    /// </summary>
    private sealed class ModuleContext(string id, string home) : AssemblyLoadContext(id, isCollectible: true)
    {
        public Assembly LoadFile(string path)
        {
            using var file = File.OpenRead(path);
            return LoadFromStream(file);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name == typeof(IAddon).Assembly.GetName().Name) return typeof(IAddon).Assembly;

            var path = Path.Combine(home, assemblyName.Name + ".dll");
            return File.Exists(path) ? LoadFile(path) : null;
        }
    }
}
