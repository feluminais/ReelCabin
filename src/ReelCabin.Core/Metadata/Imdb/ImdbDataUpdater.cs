using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Metadata.Imdb;

/// <summary>How far a download of IMDb's files is: null while the size is not known.</summary>
public readonly record struct ImdbDownloadProgress(double? Fraction);

/// <summary>
/// Downloads IMDb's two rating files from IMDb's own server, loads them into <see cref="ImdbDataset"/> and gives the
/// library's stored titles and seasons the ratings in them. Each PC fetches its own copy: IMDb allows the files for
/// personal use and not to be passed on.
/// </summary>
public sealed class ImdbDataUpdater(
    HttpClient http,
    ImdbDataset data,
    SettingsStore settings,
    MetadataCache cache,
    MetadataRefresher refresher,
    TimeProvider time) : IDisposable
{
    public const string RatingsUrl = "https://datasets.imdbws.com/title.ratings.tsv.gz";
    public const string EpisodesUrl = "https://datasets.imdbws.com/title.episode.tsv.gz";

    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>Raised on a background thread when the library's rows have other ratings than before.</summary>
    public event Action? RatingsChanged;

    /// <summary>
    /// Fetches both files and replaces what is loaded. A failure or a cancel leaves the earlier data in place.
    /// </summary>
    /// <exception cref="HttpRequestException">IMDb's server could not be reached or refused.</exception>
    /// <exception cref="InvalidDataException">What came is not the files IMDb publishes.</exception>
    public async Task<ImdbDatasetInfo> UpdateAsync(IProgress<ImdbDownloadProgress>? progress, CancellationToken ct)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            progress?.Report(new ImdbDownloadProgress(null));

            // The short file whole, then the long one read as it arrives. Reading the body is not under the client's
            // timeout, which ends with the headers.
            using var ratingsReply = await http.GetAsync(RatingsUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            ratingsReply.EnsureSuccessStatusCode();
            using var ratings = new MemoryStream();
            await ratingsReply.Content.CopyToAsync(ratings, ct).ConfigureAwait(false);
            ratings.Position = 0;
            var dataDate = ratingsReply.Content.Headers.LastModified ?? time.GetUtcNow();

            using var episodesReply = await http.GetAsync(EpisodesUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            episodesReply.EnsureSuccessStatusCode();
            var length = episodesReply.Content.Headers.ContentLength;
            await using var episodes = await episodesReply.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);

            var read = new Progress(progress, length);
            ImdbDatasetInfo info;
            try
            {
                info = await Task.Run(() => data.Import(ratings, episodes, dataDate, read, ct), ct).ConfigureAwait(false);
            }
            catch (IOException e) when (!ct.IsCancellationRequested)
            {
                throw new HttpRequestException("The download from IMDb broke off.", e);
            }

            Use();
            return info;
        }
        finally
        {
            _one.Release();
        }
    }

    public void Dispose() => _one.Dispose();

    /// <summary>Forgets the loaded file. Ratings already stored with the library's titles stay.</summary>
    public void Remove()
    {
        if (data.IsLoaded) data.Remove();
        Use();
    }

    /// <summary>
    /// Brings the setting in line with the file on disk, which can be deleted or copied in while the app is closed, and
    /// applies its ratings, so stored scores also say they came from the file. For the start of the app.
    /// </summary>
    public void Reconcile()
    {
        if (settings.Load().ImdbData != data.IsLoaded)
        {
            Use();
            return;
        }

        if (data.IsLoaded && cache.ApplyImdb(data) > 0)
        {
            refresher.SyncRatings(settings.Load().LeadRating);
            RatingsChanged?.Invoke();
        }
    }

    // The setting says whether IMDb ratings are at hand, which decides the rating shown first. Then the stored titles
    // take the file's ratings and the library's rows follow.
    private void Use()
    {
        var loaded = data.IsLoaded;
        settings.Update(s => s.ImdbData == loaded ? s : s with { ImdbData = loaded });
        if (loaded) cache.ApplyImdb(data);
        refresher.SyncRatings(settings.Load().LeadRating);
        RatingsChanged?.Invoke();
    }

    private sealed class Progress(IProgress<ImdbDownloadProgress>? to, long? length) : IProgress<long>
    {
        public void Report(long value) =>
            to?.Report(new ImdbDownloadProgress(length is > 0 ? Math.Clamp((double)value / length.Value, 0, 1) : null));
    }
}
