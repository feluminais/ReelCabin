using System.Diagnostics;

namespace ReelCabin.Core.Players.BuiltIn;

/// <summary>
/// The app's own player: whether this PC can run it, and a new <see cref="BuiltInPlayer"/> for each film. One for the app.
/// </summary>
public sealed class BuiltInPlayers
{
    private readonly string _library;
    private readonly Func<string, bool> _fileExists;
    private readonly IReadOnlyDictionary<string, string>? _overrides;
    private readonly string _vulkan = Path.Combine(Environment.SystemDirectory, "vulkan-1.dll");
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<SubtitleFile>>>? _subtitlesOf;
    private volatile bool _broken;
    private volatile BuiltInPlayer? _current;

    /// <param name="appFolder">The folder the app runs from. libmpv is in its libmpv subfolder, in a release or a build from
    /// source that has fetched it.</param>
    /// <param name="subtitlesOf">Finds the subtitle files that go with a stream. Null for files on this PC, where libmpv looks itself.</param>
    /// <param name="fileExists">For tests.</param>
    /// <param name="overrides">For tests: libmpv options in place of the app's own, such as no sound device.</param>
    public BuiltInPlayers(
        string appFolder,
        Func<string, CancellationToken, Task<IReadOnlyList<SubtitleFile>>>? subtitlesOf = null,
        Func<string, bool>? fileExists = null,
        IReadOnlyDictionary<string, string>? overrides = null)
    {
        _library = Path.Combine(appFolder, "libmpv", "libmpv-2.dll");
        _subtitlesOf = subtitlesOf;
        _fileExists = fileExists ?? File.Exists;
        _overrides = overrides;
    }

    /// <summary>
    /// A film is about to open: show a window for it and answer with <see cref="BuiltInPlayer.OpenPicture"/>. Raised on a
    /// background thread. Without a handler films can't be shown, so none is offered.
    /// </summary>
    public event Action<BuiltInPlayer>? PictureWanted;

    /// <summary>The player open now, from Play until it closed. Null when none is.</summary>
    public BuiltInPlayer? Current => _current;

    /// <summary>How the next film starts: as the one before it played.</summary>
    public PlayerTuning Tuning { get; set; } = new();

    /// <summary>
    /// Whether films can be played with it. Looks for two files, so it is cheap enough for every title page: libmpv, and the
    /// Vulkan runtime it can't be loaded without, which comes with the graphics driver.
    /// </summary>
    public bool IsAvailable => !_broken && PictureWanted is not null && _fileExists(_library) && _fileExists(_vulkan);

    /// <summary>Loads libmpv ahead of the first film, so that one opens as fast as the next. Not on the UI thread.</summary>
    public void Warm()
    {
        if (IsAvailable) Load();
    }

    /// <summary>Pictures for the seek bar of a film on this PC.</summary>
    public PreviewFrames Previews(string file) => new(file, Connect("Previews"));

    /// <summary>A player for one film. It is <see cref="Current"/> until it closed.</summary>
    public BuiltInPlayer Create(PlaybackTracks tracks)
    {
        var player = new BuiltInPlayer(
            tracks,
            Tuning,
            Connect("Player"),
            opening => PictureWanted?.Invoke(opening),
            _subtitlesOf,
            tuning => Tuning = tuning);
        _current = player;
        player.Closed += () => Interlocked.CompareExchange(ref _current, null, player);
        return player;
    }

    private Func<IReadOnlyDictionary<string, string>, IMpvListener, IMpv> Connect(string thread) => (options, listener) =>
    {
        if (!Load()) throw new DllNotFoundException("libmpv can't be loaded.");
        if (_overrides is null) return new MpvCore(options, listener, thread);

        var changed = new Dictionary<string, string>(options, StringComparer.Ordinal);
        foreach (var (name, value) in _overrides) changed[name] = value;
        return new MpvCore(changed, listener, thread);
    };

    private bool Load()
    {
        if (Libmpv.Load(_library, out var problem)) return true;

        // Not offered again until the app starts anew: the players installed on this PC still are.
        Trace.TraceWarning($"libmpv can't be loaded: {problem}");
        _broken = true;
        return false;
    }
}
