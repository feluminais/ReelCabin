using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Updates;

/// <summary>
/// Asks GitHub once a day whether a newer release exists, pre-releases included, and tells the hub. It downloads and
/// installs nothing, sends nothing about this PC, and says nothing when it can't ask. The last answer is kept in a file
/// of its own, so restarts don't ask again.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "Disposed through DisposeAsync.")]
public sealed class UpdateChecker : IAsyncDisposable
{
    private const string Releases = "https://api.github.com/repos/feluminais/ReelCabin/releases?per_page=20";
    private const string ReleasePage = "https://github.com/feluminais/ReelCabin/releases/tag/";
    private const int MaxReplyBytes = 4 * 1024 * 1024;

    private static readonly TimeSpan AskEvery = TimeSpan.FromDays(1);

    // How often to look whether a day has passed, which is also how soon a failed check is tried again.
    private static readonly TimeSpan LookEvery = TimeSpan.FromHours(1);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly SettingsStore _settings;
    private readonly ActivityHub _hub;
    private readonly string _statePath;
    private readonly ReleaseVersion? _running;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _gate = new();
    private Task _work = Task.CompletedTask;
    private ITimer? _timer;
    private bool _enabled;

    /// <param name="http">How to ask.</param>
    /// <param name="settings">Holds the switch.</param>
    /// <param name="hub">Hears about a newer release.</param>
    /// <param name="statePath">Where the last answer is kept.</param>
    /// <param name="runningVersion">This app's version. One that isn't a release version is never told about releases.</param>
    /// <param name="time">The clock.</param>
    public UpdateChecker(HttpClient http, SettingsStore settings, ActivityHub hub, string statePath, string runningVersion, TimeProvider time)
    {
        _http = http;
        _settings = settings;
        _hub = hub;
        _statePath = statePath;
        _running = ReleaseVersion.Parse(runningVersion);
        _time = time;
    }

    /// <summary>Checks now if a day has passed, then keeps looking. Call once.</summary>
    public void Start()
    {
        _enabled = _settings.Load().CheckForUpdates;
        _settings.Changed += OnSettingsChanged;
        _timer = _time.CreateTimer(_ => Queue(), null, TimeSpan.Zero, LookEvery);
    }

    /// <summary>Finishes when the checks asked for so far have.</summary>
    internal Task WhenIdleAsync()
    {
        lock (_gate) return _work;
    }

    /// <summary>Asks GitHub if the switch is on and the last answer is a day old, and shows what is known.</summary>
    internal async Task CheckIfDueAsync(CancellationToken ct)
    {
        await _turn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_settings.Load().CheckForUpdates)
            {
                _hub.SetUpdate(null);
                return;
            }

            var state = ReadState();
            var now = _time.GetUtcNow();
            // A time ahead of the clock is a clock that was set back, and would otherwise stop the checks until it caught up.
            if (state is null || now - state.CheckedAt >= AskEvery || state.CheckedAt > now)
            {
                if (await AskAsync(ct).ConfigureAwait(false) is { } answer)
                {
                    state = new State(now, answer.Latest);
                    WriteState(state);
                }
            }

            Show(state?.Latest);
        }
        finally
        {
            _turn.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _settings.Changed -= OnSettingsChanged;
        if (_timer is { } timer) await timer.DisposeAsync().ConfigureAwait(false);
        await _stopping.CancelAsync().ConfigureAwait(false);
        await WhenIdleAsync().ConfigureAwait(false);
    }

    private void OnSettingsChanged(AppSettings saved)
    {
        if (saved.CheckForUpdates == _enabled) return;

        _enabled = saved.CheckForUpdates;
        Queue();
    }

    private void Queue()
    {
        lock (_gate)
        {
            if (_stopping.IsCancellationRequested) return;

            _work = Task.WhenAll(_work, Task.Run(RunAsync));
        }
    }

    // Nothing awaits this but the shutdown, and a check nobody asked for has nothing to report.
    private async Task RunAsync()
    {
        try
        {
            await CheckIfDueAsync(_stopping.Token).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Trace.TraceInformation($"The update check ended: {e.GetType().Name}");
        }
    }

    /// <returns>The highest release's tag, which is null when there are none. Or null when there was no usable answer.</returns>
    private async Task<Answer?> AskAsync(CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Releases));
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;

            await response.Content.LoadIntoBufferAsync(MaxReplyBytes, ct).ConfigureAwait(false);
            var releases = JsonSerializer.Deserialize<List<GitHubRelease?>>(
                await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), Json);
            if (releases is null || releases.Any(release => release is null)) return null;

            var published = releases
                .Where(release => !release!.Draft)
                .Select(release => (release!.TagName, Version: ReleaseVersion.Parse(release.TagName)))
                .Where(release => release.Version is not null);
            return new Answer(published.OrderByDescending(release => release.Version!, ReleaseVersion.Order).FirstOrDefault().TagName);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException
            || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            Trace.TraceInformation($"The update check failed: {e.GetType().Name}");
            return null;
        }
    }

    private void Show(string? tag) =>
        _hub.SetUpdate(_running is not null && ReleaseVersion.Parse(tag) is { } latest && latest.IsNewerThan(_running)
            ? new AvailableUpdate(tag!.TrimStart('v'), ReleasePage + tag)
            : null);

    private State? ReadState()
    {
        try
        {
            return File.Exists(_statePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(_statePath), Json) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    // A state that can't be written costs one more request after the next start.
    private void WriteState(State state)
    {
        try
        {
            File.WriteAllText(_statePath, JsonSerializer.Serialize(state, Json));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceInformation($"The update check's answer wasn't kept: {e.GetType().Name}");
        }
    }

    private sealed record GitHubRelease([property: JsonPropertyName("tag_name")] string? TagName, bool Draft);

    private sealed record Answer(string? Latest);

    private sealed record State(DateTimeOffset CheckedAt, string? Latest);
}
