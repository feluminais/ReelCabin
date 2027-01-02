using System.Globalization;
using Dapper;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Identification;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Scanning;

/// <summary>
/// Walks a library folder and brings the files table in line with it: adds new videos, re-parses changed
/// ones, marks vanished ones missing, restores returned ones and relinks moved ones. It only reads the
/// library folder. Every write goes to the database.
/// <para>
/// A moved file keeps its row, and with it the progress, the match and the hides. Two passes find it: the same
/// name and size somewhere else in this folder, then the same size and modified time under another name or in
/// another library folder. Either pass relinks only a pair that is the one candidate on both sides.
/// </para>
/// <para>
/// A subfolder that can't be read is left out of the scan: its rows stay as they are, and one warning names it.
/// </para>
/// <para>
/// Trailers and other extras, and videos of another kind than movies and shows, get a row too, set aside from the library
/// (<see cref="ExtraFiles"/>, <see cref="OwnVideos"/>).
/// </para>
/// </summary>
public sealed class LibraryScanner(LibraryDatabase db, ActivityHub hub, TimeProvider? timeProvider = null)
{
    private const int ProgressStep = 25;

    private const int UnreadableNamed = 5;

    // One directory at a time, so a subfolder that can't be read is known by name.
    private static readonly EnumerationOptions OneLevel = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly object _unavailableGate = new();
    private readonly Dictionary<int, string> _unavailable = [];

    /// <summary>The folders whose last scan found them missing or unreadable.</summary>
    public IReadOnlyList<int> UnavailableFolderIds()
    {
        lock (_unavailableGate) return _unavailable.Keys.ToList();
    }

    /// <param name="folder">What to scan.</param>
    /// <param name="ct">Ends the scan. The library stays as it was.</param>
    /// <param name="pause">For a scan nobody asked for: it waits here while something plays.</param>
    public Task<ScanResult> ScanAsync(LibraryFolder folder, CancellationToken ct, WorkPause? pause = null) =>
        Task.Run(() => ScanCoreAsync(folder, pause, ct), ct);

    /// <summary>
    /// Drops what the scanner remembers about a folder that was removed or switched off, so the status bar stops
    /// listing it as unavailable.
    /// </summary>
    public void Forget(int folderId)
    {
        bool changed;
        lock (_unavailableGate) changed = _unavailable.Remove(folderId);
        if (changed) PublishUnavailable();
        hub.Resolve(UnreadableKey(folderId));
    }

    private async Task<ScanResult> ScanCoreAsync(LibraryFolder folder, WorkPause? pause, CancellationToken ct)
    {
        // Here as well as below, so a folder isn't shown as scanning through a whole film.
        if (pause is not null) await pause.WaitAsync(ct).ConfigureAwait(false);
        var name = DisplayName(folder.Path);
        try
        {
            // Inside the try: a status subscriber that throws here must not leave the folder "scanning" for good.
            hub.BeginScan(folder.Id, name);
            var listing = await EnumerateAsync(folder.Path, pause, ct).ConfigureAwait(false);
            if (listing is null) return MarkUnavailable(folder, name);

            SetAvailable(folder.Id);
            var result = Reconcile(folder, listing, ct);
            ReportUnreadable(folder, name, listing.Unreadable);
            return result;
        }
        finally
        {
            hub.EndScan(folder.Id);
        }
    }

    private static async Task<Listing?> EnumerateAsync(string root, WorkPause? pause, CancellationToken ct)
    {
        if (!Directory.Exists(root)) return null;

        try
        {
            var videos = new List<DiskFile>();
            var unreadable = new List<string>();
            var foldersWithVideo = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var topLevel = new List<string>();
            var top = new DirectoryInfo(root);
            var waiting = new Stack<DirectoryInfo>();
            waiting.Push(top);
            while (waiting.TryPop(out var directory))
            {
                ct.ThrowIfCancellationRequested();
                if (pause is not null) await pause.WaitAsync(ct).ConfigureAwait(false);

                // The library folder itself failing is the folder being unavailable, which the outer catch reports.
                var isRoot = ReferenceEquals(directory, top);
                FileInfo[] files;
                DirectoryInfo[] below;
                try
                {
                    files = directory.GetFiles("*", OneLevel);
                    below = directory.GetDirectories("*", OneLevel);
                }
                catch (Exception e) when (!isRoot && (e is IOException or UnauthorizedAccessException))
                {
                    unreadable.Add(Path.GetRelativePath(root, directory.FullName));
                    continue;
                }

                if (isRoot) topLevel.AddRange(below.Select(d => d.Name));
                foreach (var sub in below) waiting.Push(sub);
                foreach (var file in files)
                {
                    if (!MediaFileRules.IsVideo(file.Name)) continue;

                    var relPath = Path.GetRelativePath(root, file.FullName);
                    var separator = relPath.IndexOf(Path.DirectorySeparatorChar);
                    if (separator > 0) foldersWithVideo.Add(relPath[..separator]);

                    if (MediaFileRules.IsIgnored(relPath, file.Length)) continue;
                    var mtime = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero).ToUnixTimeMilliseconds();
                    videos.Add(new DiskFile(relPath, file.Name, file.FullName, file.Length, mtime));
                }
            }

            // A drive pulled out half-way fails one directory after the other. That is the whole folder gone.
            if (unreadable.Count > 0 && !Directory.Exists(root)) return null;

            // A top-level folder with something unread below it may well hold video.
            var unread = unreadable.Select(TopLevelOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var ignored = topLevel
                .Where(n => !n.StartsWith('.') && !foldersWithVideo.Contains(n) && !unread.Contains(n))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
            unreadable.Sort(StringComparer.OrdinalIgnoreCase);
            return new Listing(videos, ignored, unreadable);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string TopLevelOf(string relPath)
    {
        var separator = relPath.IndexOf(Path.DirectorySeparatorChar);
        return separator > 0 ? relPath[..separator] : relPath;
    }

    private ScanResult Reconcile(LibraryFolder folder, Listing listing, CancellationToken ct)
    {
        var videos = listing.Videos;
        using var connection = db.Open();
        var rows = connection.Query<ExistingRow>(
            "SELECT id, rel_path AS RelPath, size, mtime, missing, parsed_json AS ParsedJson FROM files WHERE folder_id = @id",
            new { id = folder.Id }).ToList();
        var byPath = new Dictionary<string, ExistingRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows) byPath.TryAdd(row.RelPath, row);

        var siblings = videos
            .GroupBy(v => Path.GetDirectoryName(v.RelPath) ?? "", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(v => v.Name).ToList(), StringComparer.OrdinalIgnoreCase);
        var parsedFiles = new Dictionary<string, ParsedMedia>(StringComparer.OrdinalIgnoreCase);
        ParsedMedia Parse(DiskFile file)
        {
            if (parsedFiles.TryGetValue(file.RelPath, out var known)) return known;
            var parsed = PathParser.Parse(file.RelPath, siblings[Path.GetDirectoryName(file.RelPath) ?? ""]);
            parsedFiles[file.RelPath] = parsed;
            return parsed;
        }

        var seen = new HashSet<long>();
        var added = new List<DiskFile>();
        var locked = new List<string>();
        var lockedNew = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fresh = new HashSet<long>();
        int changed = 0, restored = 0, markedMissing = 0, relinked = 0;

        // The slow part comes before the write lock: opening each new or changed file (seconds each on a share
        // that is waking up) and parsing its name. A transaction held over it would make every other writer, a
        // player saving its position among them, wait for the whole scan.
        hub.ReportScan(folder.Id, 0, videos.Count);
        var rewrites = new List<(ExistingRow Row, DiskFile File, string Json)>();
        var returned = new List<ExistingRow>();
        var done = 0;
        foreach (var file in videos)
        {
            ct.ThrowIfCancellationRequested();
            if (byPath.TryGetValue(file.RelPath, out var row))
            {
                seen.Add(row.Id);
                var isChanged = row.Size != file.Size || row.Mtime != file.Mtime;
                if (isChanged && IsLocked(file.FullPath)) locked.Add(file.RelPath);
                else if (isChanged) rewrites.Add((row, file, ParsedJson.Serialize(Parse(file))));
                else if (row.Missing != 0) returned.Add(row);
            }
            else if (IsLocked(file.FullPath))
            {
                locked.Add(file.RelPath);
                lockedNew.Add(file.RelPath);
            }
            else
            {
                Parse(file);
                added.Add(file);
            }

            done++;
            if (done % ProgressStep == 0 || done == videos.Count) hub.ReportScan(folder.Id, done, videos.Count);
        }

        using var transaction = connection.BeginTransaction();
        foreach (var (row, file, json) in rewrites)
        {
            UpdateFile(connection, transaction, row.Id, file.RelPath, file, json, json != row.ParsedJson);
            fresh.Add(row.Id);
            changed++;
            if (row.Missing != 0) restored++;
        }

        foreach (var row in returned)
        {
            Execute(connection, transaction, "UPDATE files SET missing = 0 WHERE id = @id", new { id = row.Id });
            restored++;
        }

        // Rows the walk did not reach: a moved file shows up as one of these plus one new file. A row below a
        // folder that could not be read is neither: nothing is known about it this time.
        var gone = rows.Where(r => !seen.Contains(r.Id) && !listing.IsUnreadable(r.RelPath)).ToList();
        var relinkedIds = new HashSet<long>();
        var ruleMoves = new HashSet<RuleMove>();
        string? firstMove = null;

        bool Relink(Vanished old, DiskFile file)
        {
            var parsed = Parse(file);
            var json = ParsedJson.Serialize(parsed);
            if (!MoveFile(connection, transaction, old, folder.Id, file, json, json != old.ParsedJson)) return false;

            relinkedIds.Add(old.Id);
            relinked++;
            firstMove ??= $"{old.RelPath} is now {file.RelPath}.";
            if (RuleMove.Of(old, folder.Id, parsed) is { } move) ruleMoves.Add(move);
            return true;
        }

        // First the same name and size elsewhere in this folder.
        var goneByKey = gone.GroupBy(r => RelinkKey(Path.GetFileName(r.RelPath), r.Size))
            .ToDictionary(g => g.Key, g => g.ToList());
        var addedByKey = added.GroupBy(a => RelinkKey(a.Name, a.Size))
            .ToDictionary(g => g.Key, g => g.ToList());
        var unplaced = new List<DiskFile>();
        foreach (var file in added)
        {
            var key = RelinkKey(file.Name, file.Size);
            if (!(goneByKey.TryGetValue(key, out var oldRows) && oldRows.Count == 1 && addedByKey[key].Count == 1
                  && Relink(Vanished.Of(oldRows[0], folder.Id), file)))
            {
                unplaced.Add(file);
            }
        }

        // Then the same size and modified time: a renamed file, or one moved in from another library folder.
        var inserts = unplaced;
        if (unplaced.Count > 0)
        {
            var newByStamp = unplaced.GroupBy(a => (a.Size, a.Mtime)).ToDictionary(g => g.Key, g => g.ToList());
            var vanished = gone.Where(r => !relinkedIds.Contains(r.Id)).Select(r => Vanished.Of(r, folder.Id))
                .Concat(VanishedElsewhere(folder.Id, newByStamp.Keys.ToHashSet()))
                .GroupBy(v => (v.Size, v.Mtime))
                .ToDictionary(g => g.Key, g => g.ToList());
            inserts = [];
            foreach (var file in unplaced)
            {
                var stamp = (file.Size, file.Mtime);
                if (!(vanished.TryGetValue(stamp, out var oldRows) && oldRows.Count == 1 && newByStamp[stamp].Count == 1
                      && Relink(oldRows[0], file)))
                {
                    inserts.Add(file);
                }
            }
        }

        var now = FileStore.FormatTime(_time.GetUtcNow());
        foreach (var file in inserts)
        {
            Execute(connection, transaction,
                """
                INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status)
                VALUES (@folderId, @relPath, @size, @mtime, @now, 0, @json, 'pending')
                ON CONFLICT(folder_id, rel_path) DO UPDATE SET
                    size = excluded.size, mtime = excluded.mtime, missing = 0, parsed_json = excluded.parsed_json
                """,
                new { folderId = folder.Id, relPath = file.RelPath, size = file.Size, mtime = file.Mtime, now, json = ParsedJson.Serialize(Parse(file)) });
        }

        foreach (var row in gone.Where(r => r.Missing == 0 && !relinkedIds.Contains(r.Id)))
        {
            // The folder is named too: a scan of another folder may have relinked the row since it was read here.
            markedMissing += connection.Execute(
                "UPDATE files SET missing = 1 WHERE id = @id AND folder_id = @folderId", new { id = row.Id, folderId = folder.Id }, transaction);
        }

        changed += ReparseChangedDirectories(connection, transaction, videos, rows, byPath, lockedNew, fresh, Parse);

        // Last, when every file has its new place: a rule leaves its old show folder only once no file is left there.
        foreach (var move in ruleMoves)
            MatchStore.MoveRule(connection, transaction, move.FromFolderId, move.FromShowFolder, move.ToFolderId, move.ToShowFolder, move.ParsedTitle);

        var recognised = OwnVideos.SetAside(connection, transaction, folder.Id, now);
        var extras = ExtraFiles.SetAside(connection, transaction, folder.Id, videos.ConvertAll(v => v.RelPath), now);
        transaction.Commit();
        if (extras > 0)
        {
            hub.Log(ActivityLevel.Info,
                extras == 1 ? "1 extra found" : string.Create(CultureInfo.InvariantCulture, $"{extras} extras found"),
                "Listed on the title page and under Ignored in Folders.");
        }

        if (recognised > 0)
        {
            hub.Log(ActivityLevel.Info,
                recognised == 1
                    ? "1 camera video kept out of Movies and Shows"
                    : string.Create(CultureInfo.InvariantCulture, $"{recognised} camera videos kept out of Movies and Shows"),
                "Listed in Folders, where each can be added back.");
        }

        if (relinked > 0)
        {
            hub.Log(ActivityLevel.Info,
                relinked == 1 ? "1 file moved or renamed" : string.Create(CultureInfo.InvariantCulture, $"{relinked} files moved or renamed"),
                relinked == 1 ? $"{firstMove} Its watch progress and match were kept." : "Their watch progress and matches were kept.");
        }

        return new ScanResult(inserts.Count, changed, markedMissing, restored, relinked, listing.IgnoredFolders, locked, false, listing.Unreadable);
    }

    /// <summary>
    /// Rows of the other library folders whose file is no longer where the row says, among those with one of these
    /// sizes and modified times. A folder that can't be reached gives none: its files may only be unplugged.
    /// Read on a connection of its own, so the scan's transaction stays a writer from its first statement.
    /// </summary>
    private List<Vanished> VanishedElsewhere(int folderId, HashSet<(long Size, long Mtime)> stamps)
    {
        List<ElsewhereRow> rows;
        using (var connection = db.Open())
        {
            rows = connection.Query<ElsewhereRow>(
                """
                SELECT f.id, f.folder_id AS FolderId, f.rel_path AS RelPath, f.size, f.mtime, f.parsed_json AS ParsedJson, d.path AS FolderPath
                FROM files f JOIN folders d ON d.id = f.folder_id
                WHERE f.folder_id <> @folderId
                """,
                new { folderId }).Where(r => stamps.Contains((r.Size, r.Mtime))).ToList();
        }

        return rows.Where(r => FilePresence.IsGone(r.FolderPath, r.RelPath))
            .Select(r => new Vanished(r.Id, (int)r.FolderId, r.RelPath, r.Size, r.Mtime, r.ParsedJson))
            .ToList();
    }

    /// <summary>
    /// One warning for the subfolders the scan could not read, replaced when the list changes and taken away by a
    /// scan that reads them all.
    /// </summary>
    private void ReportUnreadable(LibraryFolder folder, string name, IReadOnlyList<string> unreadable)
    {
        if (unreadable.Count == 0)
        {
            hub.Resolve(UnreadableKey(folder.Id));
            return;
        }

        var named = string.Join(", ", unreadable.Take(UnreadableNamed));
        if (unreadable.Count > UnreadableNamed)
            named += string.Create(CultureInfo.InvariantCulture, $" and {unreadable.Count - UnreadableNamed} more");
        hub.Log(ActivityLevel.Warning,
            unreadable.Count == 1
                ? $"Couldn't read 1 folder in {name}"
                : string.Create(CultureInfo.InvariantCulture, $"Couldn't read {unreadable.Count} folders in {name}"),
            $"Check the permissions of {named}, then rescan. The files in there are left as they are until then.",
            UnreadableKey(folder.Id));
    }

    private static string UnreadableKey(int folderId) =>
        string.Create(CultureInfo.InvariantCulture, $"scan-unreadable-{folderId}");

    /// <summary>
    /// A file's parse depends on its siblings (a bare "Show_01" is an episode only when other numbered files sit
    /// next to it), so when a directory's set of video names changed, every file in it is parsed again.
    /// Only a different result is written. The status goes back to pending unless the user matched the file or marked it not a movie or show.
    /// </summary>
    private static int ReparseChangedDirectories(
        SqliteConnection connection,
        SqliteTransaction transaction,
        List<DiskFile> videos,
        List<ExistingRow> rows,
        Dictionary<string, ExistingRow> byPath,
        HashSet<string> lockedNew,
        HashSet<long> fresh,
        Func<DiskFile, ParsedMedia> parse)
    {
        static string Dir(string relPath) => Path.GetDirectoryName(relPath) ?? "";
        static Dictionary<string, HashSet<string>> NameSets(IEnumerable<(string RelPath, string Name)> files) =>
            files.GroupBy(f => Dir(f.RelPath), StringComparer.OrdinalIgnoreCase).ToDictionary(
                g => g.Key,
                g => g.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);

        var stored = NameSets(rows.Where(r => r.Missing == 0).Select(r => (r.RelPath, Path.GetFileName(r.RelPath))));
        var current = NameSets(videos.Where(v => !lockedNew.Contains(v.RelPath)).Select(v => (v.RelPath, v.Name)));
        var changedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (dir, names) in current)
            if (!stored.TryGetValue(dir, out var before) || !before.SetEquals(names)) changedDirs.Add(dir);
        foreach (var dir in stored.Keys)
            if (!current.ContainsKey(dir)) changedDirs.Add(dir);
        if (changedDirs.Count == 0) return 0;

        var updated = 0;
        foreach (var file in videos)
        {
            if (!changedDirs.Contains(Dir(file.RelPath))
                || !byPath.TryGetValue(file.RelPath, out var row)
                || fresh.Contains(row.Id))
                continue;

            var json = ParsedJson.Serialize(parse(file));
            if (json == row.ParsedJson) continue;

            Execute(connection, transaction,
                """
                UPDATE files SET parsed_json = @json,
                                 status = CASE WHEN status = 'not_media'
                                                 OR EXISTS (SELECT 1 FROM file_titles WHERE file_id = files.id AND source = 'user')
                                               THEN status ELSE 'pending' END
                WHERE id = @id
                """,
                new { id = row.Id, json });
            updated++;
        }

        return updated;
    }

    private ScanResult MarkUnavailable(LibraryFolder folder, string name)
    {
        int marked;
        using (var connection = db.Open())
            marked = connection.Execute("UPDATE files SET missing = 1 WHERE folder_id = @id AND missing = 0", new { id = folder.Id });

        bool changed;
        lock (_unavailableGate) changed = _unavailable.TryAdd(folder.Id, name);
        if (changed)
        {
            PublishUnavailable();
            hub.Log(ActivityLevel.Warning, $"Folder unavailable: {name}", "Check that the drive is connected.");
        }

        return new ScanResult(0, 0, marked, 0, 0, [], [], true);
    }

    private void SetAvailable(int folderId)
    {
        bool changed;
        lock (_unavailableGate) changed = _unavailable.Remove(folderId);
        if (changed) PublishUnavailable();
    }

    private void PublishUnavailable()
    {
        string[] names;
        lock (_unavailableGate)
            names = _unavailable.Values.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        hub.SetUnavailableFolders(names);
    }

    private static void UpdateFile(
        SqliteConnection connection, SqliteTransaction transaction, long id, string relPath, DiskFile file, string json, bool parseChanged) =>
        Execute(connection, transaction,
            """
            UPDATE files SET rel_path = @relPath, size = @size, mtime = @mtime, missing = 0, parsed_json = @json,
                             status = CASE WHEN @reset = 1 AND status <> 'not_media' THEN 'pending' ELSE status END
            WHERE id = @id
            """,
            new { id, relPath, size = file.Size, mtime = file.Mtime, json, reset = parseChanged ? 1 : 0 });

    /// <summary>
    /// Points a vanished row at the file found for it, in this folder or moved in from another one. The row is named
    /// by where it was, so one that another folder's scan relinked in the meantime is left alone (false).
    /// </summary>
    private static bool MoveFile(
        SqliteConnection connection, SqliteTransaction transaction, Vanished old, int folderId, DiskFile file, string json, bool parseChanged) =>
        connection.Execute(
            """
            UPDATE files SET folder_id = @folderId, rel_path = @relPath, size = @size, mtime = @mtime, missing = 0, parsed_json = @json,
                             status = CASE WHEN @reset = 1 AND status <> 'not_media' THEN 'pending' ELSE status END
            WHERE id = @id AND folder_id = @fromFolderId AND rel_path = @fromRelPath
            """,
            new
            {
                id = old.Id, folderId, relPath = file.RelPath, size = file.Size, mtime = file.Mtime, json, reset = parseChanged ? 1 : 0,
                fromFolderId = old.FolderId, fromRelPath = old.RelPath,
            },
            transaction) == 1;

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, object args) =>
        connection.Execute(sql, args, transaction);

    private static string RelinkKey(string fileName, long size) => $"{size}|{fileName.ToUpperInvariant()}";

    /// <summary>A download in progress holds its file open without sharing, so opening it for reading fails.</summary>
    internal static bool IsLocked(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static string DisplayName(string path)
    {
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return name.Length > 0 ? name : path;
    }

    private sealed record DiskFile(string RelPath, string Name, string FullPath, long Size, long Mtime);

    /// <param name="Unreadable">Subfolders that could not be listed, as relative paths. Nothing below them was read.</param>
    private sealed record Listing(List<DiskFile> Videos, List<string> IgnoredFolders, List<string> Unreadable)
    {
        public bool IsUnreadable(string relPath) =>
            Unreadable.Any(d => relPath.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A row whose file is gone from where the row says, in this folder or another.</summary>
    private sealed record Vanished(long Id, int FolderId, string RelPath, long Size, long Mtime, string ParsedJson)
    {
        public static Vanished Of(ExistingRow row, int folderId) => new(row.Id, folderId, row.RelPath, row.Size, row.Mtime, row.ParsedJson);
    }

    /// <summary>A show folder's rule for one parsed title, and the show folder its files are in now.</summary>
    private sealed record RuleMove(int FromFolderId, string FromShowFolder, int ToFolderId, string ToShowFolder, string ParsedTitle)
    {
        /// <summary>
        /// The move a relinked file asks for: an episode that reads as the same show as before, from another show
        /// folder. A file whose title reads differently now says nothing about the old rule.
        /// </summary>
        public static RuleMove? Of(Vanished old, int folderId, ParsedMedia parsed)
        {
            ParsedMedia before;
            try
            {
                before = ParsedJson.Deserialize(old.ParsedJson);
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }

            if (before.Kind != MediaKind.Episode || parsed.Kind != MediaKind.Episode
                || string.IsNullOrEmpty(before.ShowFolder) || string.IsNullOrEmpty(parsed.ShowFolder)
                || string.IsNullOrWhiteSpace(parsed.Title)) return null;
            if (old.FolderId == folderId && string.Equals(before.ShowFolder, parsed.ShowFolder, StringComparison.Ordinal)) return null;

            var title = TitleNormalizer.Normalize(parsed.Title);
            return title == TitleNormalizer.Normalize(before.Title)
                ? new RuleMove(old.FolderId, before.ShowFolder, folderId, parsed.ShowFolder, title)
                : null;
        }
    }

    private sealed class ElsewhereRow
    {
        public long Id { get; set; }
        public long FolderId { get; set; }
        public string RelPath { get; set; } = "";
        public long Size { get; set; }
        public long Mtime { get; set; }
        public string ParsedJson { get; set; } = "";
        public string FolderPath { get; set; } = "";
    }

    private sealed class ExistingRow
    {
        public long Id { get; set; }
        public string RelPath { get; set; } = "";
        public long Size { get; set; }
        public long Mtime { get; set; }
        public long Missing { get; set; }
        public string ParsedJson { get; set; } = "";
    }
}
