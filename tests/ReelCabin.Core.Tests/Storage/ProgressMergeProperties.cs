using Dapper;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Storage;

/// <summary>
/// <see cref="ProgressStore.SaveIfNewer"/> and <see cref="ProgressStore.SetWatchedIfNewer"/> merge the reports of every
/// device that plays a file: a player's position, and a mark queued with no position. Their rule: each field settles by
/// the newest report that states it, however the reports arrive, and a tie goes to the later arrival. A report's time
/// ahead of the store's clock counts as now, which makes such reports ties. What a merge leaves is the file's progress
/// row with the time of each field, and the episodes marked watched. The owner's own plays and marks on this PC are
/// stamped with the store's clock when they happen, so no arrival order exists for them: example tests cover them.
/// </summary>
[Properties(Replay = PropertySeed.Replay)]
public sealed class ProgressMergeProperties : IDisposable
{
    private const int Owner = LibraryDatabase.OwnerId;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));
    private readonly LibraryDatabase _db;
    private readonly FakeClock _clock = new();
    private readonly ProgressStore _store;
    // Two copies of one episode: unwatching either takes the flag off the other.
    private readonly int[] _fileIds;

    public ProgressMergeProperties()
    {
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _store = new ProgressStore(_db, _clock);
        using var connection = _db.Open();
        connection.Execute("INSERT INTO folders(path, enabled, added_at) VALUES ('X:\\Media', 1, '2026-01-01')");
        var show = connection.ExecuteScalar<int>("INSERT INTO titles(tmdb_id, kind, name) VALUES (70523, 'show', 'Dark') RETURNING id");
        var episode = connection.ExecuteScalar<int>("INSERT INTO episodes(title_id, season, number) VALUES (@show, 1, 1) RETURNING id", new { show });
        _fileIds = [.. new[] { "a.mkv", "a.1080p.mkv" }.Select(name =>
        {
            var fileId = connection.ExecuteScalar<int>(
                "INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status) " +
                "VALUES (1, @name, 1, 1, '2026-01-01', 0, '{}', 'matched') RETURNING id", new { name });
            connection.Execute("INSERT INTO file_titles(file_id, title_id, confidence, source) VALUES (@fileId, @show, 1, 'auto')", new { fileId, show });
            connection.Execute("INSERT INTO file_episodes(file_id, episode_id, part) VALUES (@fileId, @episode, NULL)", new { fileId, episode });
            return fileId;
        })];
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    // Any reports first, futures and ties included, then one report twice in a row.
    [Property]
    public Property SameReportTwice_ChangesNothing() => Prop.ForAll(Reports.Arbitrary(complete: false, future: true), reports =>
    {
        var once = Merge(reports.Entries);
        var twice = Merge([.. reports.Entries, reports.Entries[^1]]);

        Assert.Equal(once, twice);
    });

    // Position reports that each state a duration and whether the file is watched, at distinct times in the past.
    [Property]
    public Property CompleteReports_InAnyArrivalOrder_SettleTheSame() => Prop.ForAll(Reports.Arbitrary(complete: true, future: false), reports =>
    {
        Assert.Equal(Merge(reports.ByTime), Merge(reports.Arrived));
    });

    // Real reports leave things out: a player's position report says nothing of watched, a duration not yet known is 0,
    // and a mark queued offline has no position. What a report leaves out must neither change nor block what another
    // report says about it. Left out is the one case the store documents as order-dependent (DurationRaceAfterUnwatch).
    [Property]
    public Property AnyReports_InAnyArrivalOrder_SettleTheSame() => Prop.ForAll(Reports.Arbitrary(complete: false, future: false), reports =>
        Prop.When(!reports.DurationRaceAfterUnwatch, () => Assert.Equal(Merge(reports.ByTime), Merge(reports.Arrived))));

    private Settled Merge(IEnumerable<Report> reports)
    {
        using (var connection = _db.Open())
            connection.Execute("DELETE FROM progress; DELETE FROM episode_watched; DELETE FROM title_watched");

        foreach (var report in reports)
        {
            var at = _clock.GetUtcNow().AddMinutes(-report.MinutesAgo);
            var fileId = _fileIds[report.File];
            if (report.MarkOnly) _store.SetWatchedIfNewer(Owner, fileId, report.Watched!.Value, at);
            else _store.SaveIfNewer(Owner, fileId, new ProgressEntry(report.PositionS, report.DurationS, report.Watched, at));
        }

        // Every column, so a time the merge keeps per field counts too.
        using var read = _db.Open();
        var rows = read.Query("SELECT * FROM progress WHERE user_id = @Owner ORDER BY file_id", new { Owner })
            .Select(r => string.Join(", ", ((IDictionary<string, object?>)r).Select(c => $"{c.Key} = {c.Value ?? "null"}")));
        return new Settled(string.Join(" | ", rows), string.Join(",", _store.WatchedEpisodeIds(Owner)));
    }

    /// <param name="Rows">The whole progress row of each copy, the time of each field included.</param>
    private sealed record Settled(string Rows, string WatchedEpisodes);

    /// <param name="MarkOnly">A watched or unwatched mark sent with no position, as an outbox sends one.</param>
    /// <param name="MinutesAgo">When the report was made, before the store's clock. Negative is ahead of it.</param>
    /// <param name="File">Which copy of the episode the report is for, 0 or 1.</param>
    private sealed record Report(int PositionS, int DurationS, bool? Watched, int MinutesAgo, bool MarkOnly = false, int File = 0)
    {
        public override string ToString() =>
            MarkOnly
                ? $"(copy {File}: mark {(Watched == true ? "watched" : "unwatched")}, {When})"
                : $"(copy {File}: {PositionS} s of {(DurationS == 0 ? "unknown" : DurationS + " s")}, watched {(Watched is { } w ? w.ToString() : "unsaid")}, {When})";

        private string When => MinutesAgo >= 0 ? $"{MinutesAgo} min ago" : $"{-MinutesAgo} min ahead";
    }

    /// <summary>Reports in the order they arrive.</summary>
    private sealed record Reports(Report[] Arrived)
    {
        public Report[] Entries => Arrived;

        public IEnumerable<Report> ByTime => Arrived.OrderByDescending(r => r.MinutesAgo);

        /// <summary>
        /// The case <see cref="ProgressStore"/> documents as order-dependent: the newest position came with no
        /// duration, an unwatch is newer than it, and of the older reports' durations one makes that position finished
        /// while the newest of them does not. Whether its place goes back to 0 then depends on which duration was
        /// stored when the unwatch was checked.
        /// </summary>
        /// <remarks>Checked per copy. An unwatch of either copy counts, as it unwatches the other too.</remarks>
        public bool DurationRaceAfterUnwatch => Enumerable.Range(0, 2).Any(DurationRaceOn);

        private bool DurationRaceOn(int file)
        {
            var positions = Arrived.Where(r => !r.MarkOnly && r.File == file).ToList();
            if (positions.Count == 0) return false;

            var newest = positions.MinBy(r => r.MinutesAgo)!;
            if (newest.DurationS != 0) return false;
            if (!Arrived.Any(r => r.Watched == false && r.MinutesAgo < newest.MinutesAgo)) return false;

            var known = positions.Where(r => r.DurationS > 0).ToList();
            if (known.Count == 0) return false;

            var settled = known.MinBy(r => r.MinutesAgo)!.DurationS;
            return known.Any(r => Finished(newest.PositionS, r.DurationS)) && !Finished(newest.PositionS, settled);
        }

        // WatchRules.IsWatched, in whole seconds.
        private static bool Finished(int positionS, int durationS) => durationS > 0 && positionS * 10L >= durationS * 9L;

        public static Arbitrary<Reports> Arbitrary(bool complete, bool future)
        {
            var watched = complete ? Gen.Elements<bool?>(true, false) : Gen.Elements<bool?>(true, false, null);
            var duration = complete ? Gen.Choose(1, 10_800) : Gen.Frequency((1, Gen.Constant(0)), (3, Gen.Choose(1, 10_800)));
            var minutes = future ? Gen.Frequency((5, Gen.Choose(0, 600)), (1, Gen.Choose(-60, -1))) : Gen.Choose(0, 600);
            var positionReport =
                from position in Gen.Choose(0, 10_800)
                from d in duration
                from w in watched
                select (position, d, w, markOnly: false);
            var mark =
                from w in Gen.Elements(true, false)
                select (position: 0, d: 0, w: (bool?)w, markOnly: true);
            var report = complete ? positionReport : Gen.Frequency((3, positionReport), (1, mark));
            var reports =
                from n in Gen.Choose(1, 5)
                from parts in report.ArrayOf(n)
                from times in minutes.ArrayOf(n)
                from files in Gen.Choose(0, 1).ArrayOf(n)
                select new Reports([.. parts.Zip(future ? times : Distinct(times), files).Select(x =>
                    new Report(x.First.position, x.First.d, x.First.w, x.Second, x.First.markOnly, x.Third))]);
            return Arb.From(reports, Shrink);
        }

        public override string ToString() => string.Join(" then ", Arrived.Select(r => r.ToString()));

        // Distinct times, so only the arrival order can decide between two reports.
        private static int[] Distinct(int[] times)
        {
            var seen = new HashSet<int>();
            return [.. times.Select(t => { while (!seen.Add(t)) t++; return t; })];
        }

        private static IEnumerable<Reports> Shrink(Reports reports)
        {
            var arrived = reports.Arrived;
            for (var i = 0; i < arrived.Length && arrived.Length > 1; i++)
                yield return new Reports([.. arrived.Where((_, at) => at != i)]);
            for (var i = 0; i + 1 < arrived.Length; i++)
            {
                var swapped = (Report[])arrived.Clone();
                (swapped[i], swapped[i + 1]) = (swapped[i + 1], swapped[i]);
                if (swapped[i].MinutesAgo > swapped[i + 1].MinutesAgo) yield return new Reports(swapped); // toward time order
            }

            for (var i = 0; i < arrived.Length; i++)
            {
                var r = arrived[i];
                var simplerOnes = r.MarkOnly
                    ? new[] { r with { File = 0 } }
                    : [r with { File = 0 }, r with { PositionS = 0 }, r with { DurationS = r.DurationS == 0 ? 0 : 1 }];
                foreach (var simpler in simplerOnes)
                {
                    if (simpler == r) continue;
                    var copy = (Report[])arrived.Clone();
                    copy[i] = simpler;
                    yield return new Reports(copy);
                }
            }
        }
    }
}
