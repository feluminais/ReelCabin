using System.Globalization;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Credits;

/// <summary>
/// Finds where the credits start in the library's videos that weren't looked at yet, the ones played or added last
/// first. It reads one file at a time at the lowest priority with a pause after each, waits while the PC is busy with
/// videos, and leaves a drive that sleeps alone until something else wakes it. It ends when nothing is left.
/// </summary>
public sealed class CreditsBackfill : IDisposable
{
    /// <summary>The rest a drive gets after each file. Reading one takes about 60 ms.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(500);

    /// <summary>How long it waits before it looks again whether it may go on.</summary>
    public static readonly TimeSpan LookAgain = TimeSpan.FromSeconds(30);

    // Windows can't tell whether the drive of a network folder sleeps. Just after it was used, it doesn't.
    private static readonly TimeSpan AwakeAfterUse = TimeSpan.FromMinutes(10);

    private const string LogKey = "credits-backfill";

    // A few new files are done before anyone could read the line.
    private const int WorthSaying = 10;
    private const int SayEvery = 25;

    private readonly CreditsStore _store;
    private readonly SettingsStore _settings;
    private readonly ActivityHub _hub;
    private readonly Func<bool> _busy;
    private readonly TimeProvider _time;
    private readonly Func<string, bool?> _asleep;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly HashSet<int> _failed = []; // read and written by the job only
    private Task? _running;
    private bool _asked;
    private bool _on;
    private bool _disposed;
    private bool _said; // by the job only
    private long _lastUse;

    /// <param name="busy">A video plays, a stream is served or a folder is scanned.</param>
    /// <param name="asleep">Whether the drive of a path sleeps. Null when that can't be told.</param>
    public CreditsBackfill(
        CreditsStore store, SettingsStore settings, ActivityHub hub, Func<bool> busy, TimeProvider? time = null, Func<string, bool?>? asleep = null)
    {
        _store = store;
        _settings = settings;
        _hub = hub;
        _busy = busy;
        _time = time ?? TimeProvider.System;
        _asleep = asleep ?? DrivePower.IsAsleep;
        settings.Changed += OnSettingsChanged;
        _on = settings.Load().FindCredits;
    }

    /// <summary>
    /// Starts the job, or has the one that runs look for more. Called when a drive was just in use for something else:
    /// after files were added, and after one was played.
    /// </summary>
    public void FillMissing()
    {
        lock (_gate) _lastUse = _time.GetTimestamp();
        Start();
    }

    /// <summary>Ends when the job does. Done at once when it is not running.</summary>
    public Task WhenIdleAsync()
    {
        lock (_gate) return _running ?? Task.CompletedTask;
    }

    /// <summary>Stops the job. What is left is found again on the next start.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _settings.Changed -= OnSettingsChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private void OnSettingsChanged(AppSettings settings)
    {
        lock (_gate)
        {
            if (_on == settings.FindCredits) return;
            _on = settings.FindCredits;
        }

        if (settings.FindCredits) Start();
    }

    private bool IsOn
    {
        get { lock (_gate) return _on; }
    }

    private void Start()
    {
        lock (_gate)
        {
            if (_disposed) return;

            _asked = true;
            if (_running is { IsCompleted: false }) return;

            var ct = _lifetime.Token;
            _running = Task.Run(() => RunAsync(ct));
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (TakeAsked())
            {
                var files = _store.Files();
                foreach (var season in files.Where(f => f.Undecided).GroupBy(f => f.Group)) Decide(season.First(), files);
                var due = files.Where(f => f.Due && !_failed.Contains(f.FileId)).ToList();
                if (!IsOn || due.Count == 0) continue;

                var asleep = await PassAsync(due, files, ct).ConfigureAwait(false);
                if (asleep.Count > 0) await UntilAwakeAsync(asleep, ct).ConfigureAwait(false);
                lock (_gate) _asked = true; // files can have come or changed since
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Closing.
        }
        catch (Exception e)
        {
            _hub.Log(ActivityLevel.Error, $"Credits search stopped: {e.Message}", "Restart ReelCabin to search again.", LogKey);
        }
    }

    // Under the lock with Start: a call made as the job ends either is seen here or starts a new one.
    private bool TakeAsked()
    {
        lock (_gate)
        {
            var asked = _asked;
            _asked = false;
            if (asked) return true;

            _running = null;
        }

        _said = false;
        _hub.Resolve(LogKey);
        return false;
    }

    // Reads every file it may, and gives back the ones on a drive that sleeps.
    private async Task<List<CreditsFile>> PassAsync(List<CreditsFile> due, IReadOnlyList<CreditsFile> files, CancellationToken ct)
    {
        var (left, asleep) = (due.Count, new List<CreditsFile>());
        _said |= left > WorthSaying;
        foreach (var season in due.GroupBy(f => f.Group))
        {
            var read = false;
            foreach (var file in season)
            {
                while (IsOn && _busy())
                {
                    Say("Credits search paused.", "It goes on when nothing plays. ", left);
                    await Task.Delay(LookAgain, _time, ct).ConfigureAwait(false);
                }

                if (!IsOn) break;
                if (!MayRead(file.FullPath))
                {
                    asleep.Add(file);
                    continue;
                }

                if (left % SayEvery == 0 || left == due.Count) Say("Searching for credits.", "", left);
                read |= await ReadAsync(file, ct).ConfigureAwait(false);
                left--;
                await Task.Delay(Pause, _time, ct).ConfigureAwait(false);
            }

            if (read) Decide(season.First(), files);
            if (!IsOn) return [];
        }

        return asleep;
    }

    private async Task UntilAwakeAsync(List<CreditsFile> asleep, CancellationToken ct)
    {
        var drives = asleep.Select(f => f.FullPath).DistinctBy(Path.GetPathRoot, StringComparer.OrdinalIgnoreCase).ToList();
        while (IsOn && !drives.Any(MayRead) && !Asked())
        {
            Say("Credits search paused.", "It goes on when the drive wakes up. ", asleep.Count);
            await Task.Delay(LookAgain, _time, ct).ConfigureAwait(false);
        }

        bool Asked()
        {
            lock (_gate) return _asked;
        }
    }

    private async Task<bool> ReadAsync(CreditsFile file, CancellationToken ct)
    {
        CreditsMeasurement? signs;
        try
        {
            signs = await LowPriorityThread.Run(() =>
            {
                using var video = new FileStream(file.FullPath, new FileStreamOptions
                {
                    Access = FileAccess.Read,
                    Share = FileShare.ReadWrite | FileShare.Delete,
                    BufferSize = 0, // the reader asks for whole parts
                    Options = FileOptions.RandomAccess,
                });
                return MatroskaIndex.Read(video) is { } index ? CreditsDetector.Measure(index, episode: file.Season is not null) : null;
            }).WaitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Gone, on a drive that is off, or damaged. No file may end the search for the others, and the next start
            // of the app tries it again.
            _failed.Add(file.FileId);
            return false;
        }

        _store.SaveMeasurement(file, signs);
        lock (_gate) _lastUse = _time.GetTimestamp();
        return true;
    }

    // For the whole season again: a new episode can back up the answers of the others.
    private void Decide(CreditsFile one, IReadOnlyList<CreditsFile> files)
    {
        var season = files.Where(f => f.Group == one.Group).ToList();
        var signs = _store.Measurements(season.Select(f => f.FileId));
        var read = season.Where(f => signs.ContainsKey(f.FileId)).ToList();
        var answers = CreditsDetector.Decide(read.Select(f => signs[f.FileId]).ToList());
        _store.SaveAnswers(read.Select((f, i) => (f.FileId, answers[i])));
    }

    private bool MayRead(string path)
    {
        if (_asleep(path) is { } asleep) return !asleep;

        lock (_gate) return _time.GetElapsedTime(_lastUse) < AwakeAfterUse;
    }

    private void Say(string message, string why, int left)
    {
        if (!_said) return;

        var files = left == 1 ? "1 file" : string.Create(CultureInfo.InvariantCulture, $"{left} files");
        _hub.Log(ActivityLevel.Info, message, $"{why}{files} left.", LogKey);
    }
}
