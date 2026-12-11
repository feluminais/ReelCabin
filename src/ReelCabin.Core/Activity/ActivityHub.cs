using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Activity;

/// <summary>
/// Shared state behind the status bar and the activity log. Scanner, identification and playback
/// call it from background threads, so state is guarded by a lock and events fire outside it.
/// </summary>
public sealed class ActivityHub
{
    public const int MaxEntries = 200;

    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly LinkedList<ActivityEntry> _recent = new();
    private readonly Dictionary<string, LinkedListNode<ActivityEntry>> _keyed = [];
    private readonly Dictionary<int, ScanTrack> _scans = [];
    private StatusSnapshot _current = new();
    private long _scanOrder;

    public ActivityHub(TimeProvider? timeProvider = null) => _time = timeProvider ?? TimeProvider.System;

    public event Action<StatusSnapshot>? StatusChanged;

    /// <summary>Raised on the logging thread, outside the lock, after the entry was added to <see cref="Recent"/>.</summary>
    public event Action<ActivityEntry>? EntryLogged;

    /// <summary>
    /// Raised like <see cref="EntryLogged"/> when a keyed entry took the place of the one logged before it under the
    /// same key: the entry that left, then the one now in <see cref="Recent"/>.
    /// </summary>
    public event Action<ActivityEntry, ActivityEntry>? EntryReplaced;

    /// <summary>Raised like <see cref="EntryLogged"/> when <see cref="Resolve"/> took a keyed entry out of <see cref="Recent"/>.</summary>
    public event Action<ActivityEntry>? EntryResolved;

    public StatusSnapshot Current
    {
        get { lock (_gate) return _current; }
    }

    /// <summary>The last <see cref="MaxEntries"/> log entries, oldest first.</summary>
    public IReadOnlyList<ActivityEntry> Recent
    {
        get { lock (_gate) return _recent.ToArray(); }
    }

    /// <summary>
    /// Marks a folder as waiting to scan until the scanner starts it, so a folder that was just added, or is in line
    /// behind another folder, never looks empty. Dispose the result once the scan ended or will not run. Until
    /// then the folder shows as waiting whenever it is not scanning.
    /// </summary>
    public IDisposable QueueScan(int folderId)
    {
        var queued = new QueuedScan(this, folderId);
        try
        {
            ChangeScan(folderId, track => track.Queued++);
        }
        catch
        {
            queued.Dispose(); // a subscriber threw after the folder was queued. Nobody gets the handle to release it
            throw;
        }

        return queued;
    }

    /// <summary>The scanner started on a folder. Until <see cref="ReportScan"/> the total is unknown (0).</summary>
    public void BeginScan(int folderId, string folderName) => ChangeScan(folderId, track =>
    {
        track.Running++;
        track.Name = folderName;
        track.Done = 0;
        track.Total = 0;
        track.Started = ++_scanOrder;
    });

    public void ReportScan(int folderId, int done, int total) => ChangeScan(folderId, track =>
    {
        if (track.Running == 0) return;
        track.Done = done;
        track.Total = total;
    });

    public void EndScan(int folderId) => ChangeScan(folderId, track => track.Running = Math.Max(0, track.Running - 1));

    public void SetPendingIdentification(int count) =>
        Update(s => s.PendingIdentification == count ? s : s with { PendingIdentification = count });

    public void SetIdentificationPause(MetadataProblem? pause) =>
        Update(s => s.IdentificationPause == pause ? s : s with { IdentificationPause = pause });

    public void SetOnline(bool online) =>
        Update(s => s.Online == online ? s : s with { Online = online });

    public void SetKeyState(KeyState state) =>
        Update(s => s.KeyState == state ? s : s with { KeyState = state });

    public void SetRatingsKeyState(KeyState state) =>
        Update(s => s.RatingsKeyState == state ? s : s with { RatingsKeyState = state });

    public void SetHasOmdbKey(bool has) =>
        Update(s => s.HasOmdbKey == has ? s : s with { HasOmdbKey = has });

    public void SetPlayer(string? name) =>
        Update(s => s.PlayerName == name ? s : s with { PlayerName = name });

    public void SetUpdate(AvailableUpdate? update) =>
        Update(s => s.Update == update ? s : s with { Update = update });

    public void SetSharing(string? summary) =>
        Update(s => s.Sharing == summary ? s : s with { Sharing = summary });

    public void SetUnavailableFolders(IReadOnlyList<string> names)
    {
        var copy = names.ToArray();
        Update(s => s.UnavailableFolders.SequenceEqual(copy) ? s : s with { UnavailableFolders = copy });
    }

    public void SetLibraryError(string? hint) =>
        Update(s => s.LibraryError == hint ? s : s with { LibraryError = hint });

    /// <param name="names">For the status bar.</param>
    /// <param name="folderIds">The same folders by id, so two folders with one name can be told apart.</param>
    public void SetFailedScans(IReadOnlyList<string> names, IReadOnlyList<int>? folderIds = null)
    {
        var copy = names.ToArray();
        var ids = folderIds?.ToArray() ?? [];
        Update(s => s.FailedScans.SequenceEqual(copy) && s.FailedScanIds.SequenceEqual(ids)
            ? s
            : s with { FailedScans = copy, FailedScanIds = ids });
    }

    /// <summary>
    /// Adds an entry. One logged with a <paramref name="key"/> stands for a condition that can change or end: while an
    /// entry with that key is listed, logging the key again puts the new text in its place, at its time, and raises
    /// <see cref="EntryReplaced"/> (nothing at all when the text is the same). <see cref="Resolve"/> takes it out.
    /// </summary>
    public void Log(ActivityLevel level, string message, string? hint = null, string? key = null, IReadOnlyList<ActivityLink>? links = null)
    {
        var entry = new ActivityEntry(_time.GetLocalNow().DateTime, level, message, hint, key, links is { Count: > 0 } ? links.ToArray() : null);
        ActivityEntry? replaced = null;
        lock (_gate)
        {
            if (key is not null && _keyed.TryGetValue(key, out var node))
            {
                replaced = node.Value;
                if (replaced.Level == level && replaced.Message == message && replaced.Hint == hint
                    && (replaced.Links ?? []).SequenceEqual(entry.Links ?? []))
                    return;

                node.Value = entry = entry with { At = replaced.At };
            }
            else
            {
                var added = _recent.AddLast(entry);
                if (key is not null) _keyed[key] = added;
                if (_recent.Count > MaxEntries)
                {
                    if (_recent.First!.Value.Key is { } oldest) _keyed.Remove(oldest);
                    _recent.RemoveFirst();
                }
            }
        }

        if (replaced is null) EntryLogged?.Invoke(entry);
        else EntryReplaced?.Invoke(replaced, entry);
    }

    /// <summary>The condition a keyed entry reported is over: the entry leaves the log. False when none is listed.</summary>
    public bool Resolve(string key)
    {
        ActivityEntry resolved;
        lock (_gate)
        {
            if (!_keyed.Remove(key, out var node)) return false;

            resolved = node.Value;
            _recent.Remove(node);
        }

        EntryResolved?.Invoke(resolved);
        return true;
    }

    /// <summary>Resolves every keyed entry whose key <paramref name="matches"/>. Returns how many left.</summary>
    public int ResolveAll(Func<string, bool> matches)
    {
        List<string> keys;
        lock (_gate) keys = _keyed.Keys.Where(matches).ToList();

        return keys.Count(Resolve);
    }

    /// <summary>The entry listed under the key now. Null when there is none.</summary>
    public ActivityEntry? Find(string key)
    {
        lock (_gate) return _keyed.TryGetValue(key, out var node) ? node.Value : null;
    }

    private void Update(Func<StatusSnapshot, StatusSnapshot> change)
    {
        StatusSnapshot next;
        lock (_gate)
        {
            next = change(_current);
            if (ReferenceEquals(next, _current)) return;
            _current = next;
        }

        StatusChanged?.Invoke(next);
    }

    // Changes one folder's scan bookkeeping and rebuilds the snapshot's scan fields from all of it.
    private void ChangeScan(int folderId, Action<ScanTrack> change) => Update(s =>
    {
        if (!_scans.TryGetValue(folderId, out var track)) _scans[folderId] = track = new ScanTrack();
        change(track);
        if (track.Queued == 0 && track.Running == 0) _scans.Remove(folderId);

        var folders = _scans.ToDictionary(
            p => p.Key,
            p => p.Value.Running > 0
                ? new FolderScan(FolderScanState.Scanning, p.Value.Done, p.Value.Total)
                : new FolderScan(FolderScanState.Waiting, 0, 0));
        var latest = _scans.Values.Where(t => t.Running > 0).MaxBy(t => t.Started);
        var (name, done, total) = latest is null ? (null, 0, 0) : (latest.Name, latest.Done, latest.Total);

        var same = s.ScanFolder == name && s.ScanDone == done && s.ScanTotal == total
            && s.FolderScans.Count == folders.Count
            && folders.All(p => s.FolderScans.TryGetValue(p.Key, out var before) && before == p.Value);
        return same ? s : s with { ScanFolder = name, ScanDone = done, ScanTotal = total, FolderScans = folders };
    });

    // Guarded by _gate (ChangeScan runs inside Update's lock).
    private sealed class ScanTrack
    {
        public int Queued;
        public int Running;
        public string Name = "";
        public int Done;
        public int Total;
        public long Started;
    }

    private sealed class QueuedScan(ActivityHub hub, int folderId) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
            hub.ChangeScan(folderId, track => track.Queued = Math.Max(0, track.Queued - 1));
        }
    }
}
