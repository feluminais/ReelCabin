using System.Collections.Concurrent;
using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Credits;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Players;

namespace ReelCabin.Core.Tests.Credits;

public sealed class CreditsBackfillTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));
    private readonly ManualClock _clock = new();
    private readonly ConcurrentQueue<string> _asked = new();
    private readonly LibraryDatabase _db;
    private readonly CreditsStore _store;
    private readonly SettingsStore _settings;
    private readonly ActivityHub _hub;
    private volatile bool _busy;
    private Func<string, bool?> _asleep = _ => false;

    public CreditsBackfillTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _store = new CreditsStore(_db);
        _settings = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _hub = new ActivityHub(_clock);
        using var connection = _db.Open();
        connection.Execute(
            """
            INSERT INTO folders(id, path, added_at) VALUES (1, @_dir, '2026-01-01');
            INSERT INTO titles(id, tmdb_id, kind, name) VALUES (1, 10, 'movie', 'Heat'), (2, 20, 'show', 'Lost');
            """,
            new { _dir });
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task FillMissing_FindsTheCreditsOfFilmsAndEpisodes_AndOpensEachFileOnce()
    {
        Add(1, "Heat.mkv", titleId: 1, Named(7000, 6500));
        Add(2, "S1E1.mkv", titleId: 2, Named(1300, 1210));
        Add(3, "clip.mp4", titleId: 1, "not a Matroska file"u8.ToArray());
        using var backfill = Backfill();

        await RunAsync(backfill);

        Assert.Equal((6500, 1210, null), (_store.StartOf(1), _store.StartOf(2), _store.StartOf(3)));
        Assert.Equal(3, _asked.Count);

        await RunAsync(backfill);
        Assert.Equal(3, _asked.Count);
    }

    [Fact]
    public async Task FillMissing_AnEpisodeAddedLater_BacksUpTheOthers()
    {
        Add(1, "S1E1.mkv", titleId: 2, Quiet(1300));
        Add(2, "S1E2.mkv", titleId: 2, Quiet(1310));
        using var backfill = Backfill();
        await RunAsync(backfill);
        Assert.Null(_store.StartOf(1));

        Add(3, "S1E3.mkv", titleId: 2, Quiet(1290));
        await RunAsync(backfill);

        Assert.Equal(1260, _store.StartOf(1)!.Value, 0);
        Assert.Equal(1270, _store.StartOf(2)!.Value, 0);
        Assert.Equal(1250, _store.StartOf(3)!.Value, 0);
        Assert.Equal(3, _asked.Count); // the first two weren't read again
    }

    [Fact]
    public async Task FillMissing_WhileSomethingPlays_WaitsAndThenGoesOn()
    {
        Add(1, "Heat.mkv", titleId: 1, Named(7000, 6500));
        _busy = true;
        using var backfill = Backfill();
        backfill.FillMissing();
        await PassAsync(CreditsBackfill.LookAgain * 3);
        Assert.Empty(_asked);

        _busy = false;
        await FinishAsync(backfill);

        Assert.Equal(6500, _store.StartOf(1));
    }

    [Fact]
    public async Task FillMissing_SleepingDrive_IsLeftAlone_UntilSomethingElseWakesIt()
    {
        Add(1, "Heat.mkv", titleId: 1, Named(7000, 6500));
        var asleep = true;
        _asleep = _ => Volatile.Read(ref asleep);
        using var backfill = Backfill();
        backfill.FillMissing();
        await PassAsync(TimeSpan.FromHours(2));
        Assert.Null(_store.StartOf(1));

        Volatile.Write(ref asleep, false);
        await FinishAsync(backfill);

        Assert.Equal(6500, _store.StartOf(1));
    }

    [Fact]
    public async Task FillMissing_NetworkFolder_IsReadOnlyWhileItWasJustUsed()
    {
        Add(1, "Heat.mkv", titleId: 1, Named(7000, 6500));
        _asleep = _ => null;
        _busy = true;
        using var backfill = Backfill();
        backfill.FillMissing();
        await PassAsync(TimeSpan.FromHours(1));
        _busy = false;
        await PassAsync(TimeSpan.FromHours(1));
        Assert.Null(_store.StartOf(1));

        backfill.FillMissing(); // a file on it was just played
        await FinishAsync(backfill);

        Assert.Equal(6500, _store.StartOf(1));
    }

    [Fact]
    public async Task FillMissing_SwitchedOff_ReadsNothing_AndStartsWhenSwitchedOn()
    {
        Add(1, "Heat.mkv", titleId: 1, Named(7000, 6500));
        _settings.Save(_settings.Load() with { FindCredits = false });
        using var backfill = Backfill();
        await RunAsync(backfill);
        Assert.Empty(_asked);

        _settings.Save(_settings.Load() with { FindCredits = true });
        await FinishAsync(backfill);

        Assert.Equal(6500, _store.StartOf(1));
    }

    [Fact]
    public async Task FillMissing_ClosedBeforeASeasonWasDecided_DecidesItOnTheNextStart_WithoutReadingAgain()
    {
        for (var id = 1; id <= 3; id++) Add(id, $"S1E{id}.mkv", titleId: 2, Quiet(1300 + (id * 10)));
        foreach (var file in _store.Files())
        {
            using var video = File.OpenRead(file.FullPath);
            _store.SaveMeasurement(file, CreditsDetector.Measure(MatroskaIndex.Read(video)!, episode: true));
        }

        using var backfill = Backfill();
        await RunAsync(backfill);

        Assert.Equal(1270, _store.StartOf(1)!.Value, 0);
        Assert.Empty(_asked);
        Assert.DoesNotContain(_store.Files(), f => f.Undecided);
    }

    [Fact]
    public async Task FillMissing_FileThatCantBeOpened_IsSkipped_AndTriedAgainByTheNextRunOfTheApp()
    {
        Add(1, "Heat.mkv", titleId: 1, Named(7000, 6500));
        var path = Path.Combine(_dir, "Heat.mkv");
        File.Move(path, path + ".away");
        using (var backfill = Backfill()) await RunAsync(backfill);
        Assert.Null(_store.StartOf(1));

        File.Move(path + ".away", path);
        using (var backfill = Backfill()) await RunAsync(backfill);

        Assert.Equal(6500, _store.StartOf(1));
    }

    [Fact]
    public async Task Activity_ShowsALongJob_AndNothingOnceItIsDone()
    {
        for (var id = 1; id <= 12; id++) Add(id, $"S1E{id:00}.mkv", titleId: 2, Named(1300, 1210));
        _busy = true;
        using var backfill = Backfill();
        backfill.FillMissing();
        await PassAsync(CreditsBackfill.LookAgain);

        var entry = Assert.Single(_hub.Recent);
        Assert.Equal(("Credits search paused.", "It goes on when nothing plays. 12 files left."), (entry.Message, entry.Hint));

        _busy = false;
        await FinishAsync(backfill);

        Assert.Empty(_hub.Recent);
    }

    [Fact]
    public async Task Dispose_WhileItWaits_EndsTheJob()
    {
        Add(1, "Heat.mkv", titleId: 1, Named(7000, 6500));
        _busy = true;
        var backfill = Backfill();
        backfill.FillMissing();
        var job = backfill.WhenIdleAsync();

        backfill.Dispose();

        await job.WaitAsync(Patience, TestContext.Current.CancellationToken);
        Assert.Empty(_asked);
        backfill.FillMissing(); // a file added while the app closes
        Assert.Empty(_asked);
    }

    private CreditsBackfill Backfill() => new(_store, _settings, _hub, () => _busy, _clock, path =>
    {
        var asleep = _asleep(path);
        if (asleep == false) _asked.Enqueue(path);
        return asleep;
    });

    private async Task RunAsync(CreditsBackfill backfill)
    {
        backfill.FillMissing();
        await FinishAsync(backfill);
    }

    // The job rests between files by the fake clock.
    private async Task FinishAsync(CreditsBackfill backfill)
    {
        var job = backfill.WhenIdleAsync();
        var until = DateTime.UtcNow + Patience;
        while (!job.IsCompleted && DateTime.UtcNow < until)
        {
            _clock.Advance(CreditsBackfill.LookAgain);
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        await job.WaitAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
    }

    private async Task PassAsync(TimeSpan time)
    {
        for (var gone = TimeSpan.Zero; gone < time; gone += CreditsBackfill.LookAgain)
        {
            await Task.Delay(time > TimeSpan.FromMinutes(10) ? 1 : 50, TestContext.Current.CancellationToken);
            _clock.Advance(CreditsBackfill.LookAgain);
        }

        await Task.Delay(50, TestContext.Current.CancellationToken);
    }

    private void Add(int id, string name, int titleId, byte[] content)
    {
        File.WriteAllBytes(Path.Combine(_dir, name), content);
        using var connection = _db.Open();
        connection.Execute(
            """
            INSERT INTO files(id, folder_id, rel_path, size, mtime, first_seen, parsed_json) VALUES (@id, 1, @name, @Length, 1, '2026-01-01', '{}');
            INSERT INTO file_titles(file_id, title_id, confidence, source) VALUES (@id, @titleId, 1, 'auto');
            """,
            new { id, name, content.Length, titleId });
    }

    private static byte[] Named(double durationS, double creditsS) =>
        MatroskaBytes.Write(new VideoIndex(durationS, [new Keyframe(0, 0)], [], [new ChapterMark(0, "Part A"), new ChapterMark(creditsS, "End Credits")]));

    /// <summary>The last 40 seconds take a fifth of what the story does.</summary>
    private static byte[] Quiet(double durationS)
    {
        var keys = new List<Keyframe>();
        long position = 0;
        for (double at = 0; at < durationS; at += 2)
        {
            keys.Add(new Keyframe(at, position));
            position += at >= durationS - 40 ? 200_000 : 1_000_000;
        }

        return MatroskaBytes.Write(new VideoIndex(durationS, keys, [], []));
    }
}
