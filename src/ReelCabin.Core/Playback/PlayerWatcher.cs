using System.Diagnostics;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.Kodi;
using ReelCabin.Core.Players.MediaControls;
using ReelCabin.Core.Players.MpcHc;
using ReelCabin.Core.Players.Mpv;
using ReelCabin.Core.Players.PotPlayer;
using ReelCabin.Core.Players.Vlc;
using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Playback;

/// <summary>
/// Looks every few seconds for a player the viewer started without ReelCabin, and hands the one it finds to the
/// playback service, so an episode watched that way keeps its progress too. It only looks while nothing is followed
/// and <see cref="AppSettings.FollowOtherPlayers"/> is on. mpv, VLC and MPC-HC are found only if they were set up to
/// listen: mpv with <c>input-ipc-server=\\.\pipe\reelcabin-mpv</c> in its <c>mpv.conf</c>, VLC and MPC-HC with their
/// web interfaces on and the ports (and for VLC the password) from the settings. PotPlayer, Kodi and the Microsoft
/// Store players are found as they come.
/// </summary>
public sealed class PlayerWatcher : IAsyncDisposable
{
    // One entry while looks fail. It leaves when a look works again.
    private const string FailedKey = "player-watcher";

    /// <summary>The pipe name ReelCabin looks for. The viewer puts it in <c>mpv.conf</c>.</summary>
    public const string MpvPipeName = "reelcabin-mpv";

    private static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(3);

    /// <summary>A session to try for the player a probe stands for, or null when that player is not worth trying now.</summary>
    public delegate IAttachableSession? Probe(AppSettings settings);

    private readonly SettingsStore _settings;
    private readonly Func<IAttachableSession, CancellationToken, Task<bool>> _attach;
    private readonly Func<string?> _currentPlayer;
    private readonly IReadOnlyList<Probe> _probes;
    private readonly TimeSpan _interval;
    private readonly ActivityHub? _hub;
    private readonly CancellationTokenSource _stop = new();
    private Task _loop = Task.CompletedTask;
    private int _disposed;

    /// <param name="settings">Read on every look, so a change takes effect at once.</param>
    /// <param name="attach">Hands a session to the playback service. False when it did not attach.</param>
    /// <param name="currentPlayer">The name of the player the playback service follows now, or null when none.</param>
    /// <param name="probes">The players to look for, in order (default <see cref="DefaultProbes"/>).</param>
    /// <param name="findByTitle">
    /// The path of the library file a Microsoft Store player's title stands for. With it, and no
    /// <paramref name="probes"/>, those players are looked for after the default ones.
    /// </param>
    /// <param name="interval">How often to look (default 3 s).</param>
    /// <param name="hub">Told when a look fails for a reason nobody planned for.</param>
    public PlayerWatcher(
        SettingsStore settings,
        Func<IAttachableSession, CancellationToken, Task<bool>> attach,
        Func<string?> currentPlayer,
        IReadOnlyList<Probe>? probes = null,
        TimeSpan? interval = null,
        ActivityHub? hub = null,
        Func<string, string?>? findByTitle = null)
    {
        _hub = hub;
        _settings = settings;
        _attach = attach;
        _currentPlayer = currentPlayer;
        _probes = probes ?? (findByTitle is null ? DefaultProbes : [.. DefaultProbes, .. StoreAppProbes(findByTitle)]);
        _interval = interval ?? DefaultInterval;
    }

    /// <summary>
    /// mpv or mpv.net on its fixed pipe. VLC uses its web interface when running with a password set. MPC-HC and
    /// MPC-BE use their web interfaces, PotPlayer uses its window, and Kodi uses its JSON-RPC port.
    /// </summary>
    public static IReadOnlyList<Probe> DefaultProbes { get; } =
    [
        _ => MpvSession.CreateAttached(MpvPipeName, RunningMpvNet()),
        s => !string.IsNullOrEmpty(s.VlcWebPassword) && IsRunning("vlc")
            ? VlcSession.CreateAttached(s.VlcWebPort, s.VlcWebPassword)
            : null,
        s => RunningMpc() is { } name ? MpcHcWebSession.CreateAttached(name, s.MpcWebPort) : null,
        _ => IsRunning("PotPlayerMini64") || IsRunning("PotPlayerMini") ? PotPlayerSession.CreateAttached() : null,
        _ => IsRunning("kodi") ? KodiSession.CreateAttached() : null,
    ];

    // A Microsoft Store player names its file by a title, so it can be followed only with the library to look the title up in.
    private static IEnumerable<Probe> StoreAppProbes(Func<string, string?> findByTitle) =>
        StoreApp.All.Select<StoreApp, Probe>(app =>
            _ => StoreAppHost.Instance.IsRunning(app) ? MediaControlsSession.CreateAttached(app, findByTitle) : null);

    /// <summary>
    /// For the Settings page: what VLC's web interface says to this port and password right now. Null when VLC is not
    /// running, so there is nothing to ask.
    /// </summary>
    public static async Task<FollowCheck?> CheckVlcAsync(int port, string password, CancellationToken ct) =>
        IsRunning("vlc") ? new FollowCheck("VLC", await VlcSession.ProbeAsync(port, password, ct).ConfigureAwait(false)) : null;

    /// <summary>Like <see cref="CheckVlcAsync"/>, for a running MPC-HC or MPC-BE.</summary>
    public static async Task<FollowCheck?> CheckMpcAsync(int port, CancellationToken ct) =>
        RunningMpc() is { } name ? new FollowCheck(name, await MpcHcWebSession.ProbeAsync(port, ct).ConfigureAwait(false)) : null;

    /// <summary>Starts looking. Call once.</summary>
    public void Start() => _loop = Task.Run(() => RunAsync(_stop.Token));

    /// <summary>One look: follows the first player that answers, unless one is followed already or the setting is off.</summary>
    public async Task CheckAsync(CancellationToken ct)
    {
        AppSettings settings;
        try
        {
            settings = _settings.Load();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }

        if (!settings.FollowOtherPlayers || _currentPlayer() is not null) return;

        foreach (var probe in _probes)
        {
            var session = probe(settings);
            if (session is null) continue;

            try
            {
                if (await _attach(session, ct).ConfigureAwait(false)) return;
            }
            catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
            {
                Trace.TraceWarning($"Looking for a player failed: {e}");
            }
        }
    }

    // A look that fails does not end the looking: the next one may work, and until then one entry says so.
    private async Task CheckAndReportAsync(CancellationToken ct)
    {
        try
        {
            await CheckAsync(ct).ConfigureAwait(false);
            _hub?.Resolve(FailedKey);
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            Trace.TraceError($"Looking for players failed: {e}");
            _hub?.Log(
                ActivityLevel.Warning,
                $"Couldn't look for players you opened: {e.Message}",
                "Progress in a player you open yourself isn't saved until this works. The next try is in a few seconds.",
                FailedKey);
        }
    }

    /// <summary>Stops looking. Safe to call twice: the app stops it, then the service container does.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;

        await _stop.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false); // RunAsync catches everything
        _stop.Dispose();
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(_interval);
            do
            {
                await CheckAndReportAsync(ct).ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // Closing.
        }
        catch (Exception e)
        {
            Trace.TraceError($"Looking for players stopped: {e}");
            _hub?.Log(
                ActivityLevel.Error,
                $"Stopped looking for players you opened: {e.Message}",
                "Restart ReelCabin to follow them again.",
                FailedKey);
        }
    }

    // mpv.net listens on the same pipe as mpv, so the name shown is the one of the program that runs.
    private static bool RunningMpvNet() => !IsRunning("mpv") && IsRunning("mpvnet");

    // Only a running player is tried, so nothing else on the web interface's port is asked.
    private static string? RunningMpc() =>
        IsRunning("mpc-hc64") || IsRunning("mpc-hc") ? "MPC-HC"
        : IsRunning("mpc-be64") || IsRunning("mpc-be") ? "MPC-BE"
        : null;

    private static bool IsRunning(string processName)
    {
        try
        {
            var found = Process.GetProcessesByName(processName);
            foreach (var process in found) process.Dispose();
            return found.Length > 0;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}

/// <summary>What a running player's web interface answered when the follow settings were tried on it.</summary>
/// <param name="Player">The player's name, for the message.</param>
public sealed record FollowCheck(string Player, WebProbe Result);
