using ReelCabin.Core.Playback;
using ReelCabin.Core.Probing;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Gives a title with no poster from TMDB or OMDb a picture found with its files: first a picture beside them, named
/// the way Kodi, Jellyfin, Plex, Radarr and Sonarr save one, then the cover inside a file. A picture of a whole folder
/// counts only when the folder holds this title alone, so the picture of a shared Movies folder is never taken for one
/// film's poster. The picture is kept until TMDB or OMDb gives the title a poster. A poster the owner chose shows in
/// its place, and the found one is the default to go back to.
/// </summary>
/// <param name="toPoster">Makes a picture into a poster (PNG). Null for bytes that are no picture it can read.</param>
/// <param name="pause">Where the search for posters waits while something plays.</param>
public sealed class FilePosters(
    FilePosterStore store, FileStore files, IFileProbe probe, CustomPosters kept, Func<byte[], byte[]?> toPoster, WorkPause? pause = null) : IDisposable
{
    /// <summary>A larger picture file is left alone.</summary>
    public const long MaxPictureBytes = 20 * 1024 * 1024;

    /// <summary>How many of a title's files are opened for a cover. A show's episodes carry the same one.</summary>
    public const int FilesOpened = 3;

    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".webp"];
    private static readonly string[] FolderPictures = ["poster", "folder", "cover", "movie", "show"];

    // One run at a time: a run deletes the copies no title keeps, which a run beside it may have just made.
    private readonly SemaphoreSlim _gate = new(1, 1);

    public void Dispose() => _gate.Dispose();

    /// <summary>Looks for the posters of every title that has none, and lets go of the ones no title needs now.</summary>
    /// <returns>How many titles got or lost a found poster.</returns>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var changed = store.ForgetCovered();
            var owners = new Dictionary<int, IReadOnlyList<(string RelPath, int? TitleId, TitleKind? Kind)>>();
            foreach (var title in store.Posterless())
            {
                ct.ThrowIfCancellationRequested();
                if (pause is not null) await pause.WaitAsync(ct).ConfigureAwait(false);
                var poster = await BesideAsync(title, owners, ct).ConfigureAwait(false) ?? await InsideAsync(title, ct).ConfigureAwait(false);
                if (poster is null) continue;

                store.Set(title.TitleId, kept.SaveFound(poster));
                changed++;
            }

            var used = store.InUse();
            foreach (var path in kept.AllFound().Where(p => !used.Contains(p))) kept.Delete(path);
            return changed;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<byte[]?> BesideAsync(
        PosterlessTitle title, Dictionary<int, IReadOnlyList<(string RelPath, int? TitleId, TitleKind? Kind)>> owners, CancellationToken ct)
    {
        foreach (var path in PicturesBeside(title, folderId => owners.TryGetValue(folderId, out var known)
                     ? known
                     : owners[folderId] = store.TitlesOfFolder(folderId)))
        {
            if (await ReadPictureAsync(path, ct).ConfigureAwait(false) is { } picture && toPoster(picture) is { } poster) return poster;
        }

        return null;
    }

    /// <summary>The picture files that may be the title's poster, best first. They need not exist.</summary>
    internal static IEnumerable<string> PicturesBeside(
        PosterlessTitle title, Func<int, IReadOnlyList<(string RelPath, int? TitleId, TitleKind? Kind)>> ownersOf)
    {
        if (title.Kind == TitleKind.Movie)
        {
            // Kodi's "<file>-poster.jpg", then Plex's "<file>.jpg".
            foreach (var file in title.Files)
            {
                var stem = Path.Combine(Path.GetDirectoryName(file.FullPath)!, Path.GetFileNameWithoutExtension(file.RelPath));
                foreach (var ext in Extensions) yield return stem + "-poster" + ext;
                foreach (var ext in Extensions) yield return stem + ext;
            }

            foreach (var file in title.Files.DistinctBy(f => (f.FolderId, Folder(f.RelPath))))
            {
                // Its subfolders count: a film loose in Movies\ beside folders of other films doesn't own Movies\.
                var folder = Folder(file.RelPath);
                var below = folder.Length == 0 ? "" : folder + "\\";
                var alone = ownersOf(file.FolderId)
                    .Where(o => o.TitleId is not null && o.RelPath.StartsWith(below, StringComparison.OrdinalIgnoreCase))
                    .All(o => o.TitleId == title.TitleId);
                if (!alone) continue;

                foreach (var path in Named(Path.Combine(file.FolderPath, folder))) yield return path;
            }
        }
        else
        {
            foreach (var file in title.Files.Where(f => !string.IsNullOrEmpty(f.Parsed.ShowFolder)).DistinctBy(f => (f.FolderId, f.Parsed.ShowFolder!.ToUpperInvariant())))
            {
                // A film kept in the show's folder is a title of its own and doesn't make the folder shared.
                var below = file.Parsed.ShowFolder + "\\";
                var alone = ownersOf(file.FolderId)
                    .Where(o => o.Kind == TitleKind.Show && o.RelPath.StartsWith(below, StringComparison.OrdinalIgnoreCase))
                    .All(o => o.TitleId == title.TitleId);
                if (!alone) continue;

                foreach (var path in Named(Path.Combine(file.FolderPath, file.Parsed.ShowFolder!))) yield return path;
            }
        }
    }

    private async Task<byte[]?> InsideAsync(PosterlessTitle title, CancellationToken ct)
    {
        foreach (var file in title.Files.Take(FilesOpened))
        {
            var tags = file.Tags;
            if (tags is null)
            {
                if (await probe.ProbeAsync(file.FullPath, ct).ConfigureAwait(false) is not { } read) continue;
                tags = read.Tags;
                files.SetTags(file.FileId, tags);
            }

            if (tags.CoverStream is { } stream
                && await probe.ReadCoverAsync(file.FullPath, stream, ct).ConfigureAwait(false) is { } picture
                && toPoster(picture) is { } poster)
            {
                return poster;
            }
        }

        return null;
    }

    private static async Task<byte[]?> ReadPictureAsync(string path, CancellationToken ct)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is 0 or > MaxPictureBytes) return null;
            return await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IEnumerable<string> Named(string folder) =>
        FolderPictures.SelectMany(name => Extensions.Select(ext => Path.Combine(folder, name + ext)));

    private static string Folder(string relPath) => Path.GetDirectoryName(relPath) ?? "";
}
