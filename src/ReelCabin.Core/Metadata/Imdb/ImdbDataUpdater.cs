using System.Net;
using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Metadata.Imdb;

/// <summary>How far a download of IMDb's files is: null while the size is not known.</summary>
public readonly record struct ImdbDownloadProgress(double? Fraction);

/// <summary>
/// Downloads IMDb's rating, episode and title files from IMDb's own server, loads them into <see cref="ImdbDataset"/>
/// and gives the library's stored titles and seasons the ratings in them. Each PC fetches its own copy: IMDb allows the
/// files for personal use and not to be passed on.
/// </summary>
/// <param name="patience">How long a download may go without a byte before it is given up on. A minute when null.</param>
public sealed class ImdbDataUpdater(
    HttpClient http,
    ImdbDataset data,
    SettingsStore settings,
    MetadataCache cache,
    MetadataRefresher refresher,
    TimeProvider time,
    TimeSpan? patience = null) : IDisposable
{
    public const string RatingsUrl = "https://datasets.imdbws.com/title.ratings.tsv.gz";
    public const string EpisodesUrl = "https://datasets.imdbws.com/title.episode.tsv.gz";
    public const string BasicsUrl = "https://datasets.imdbws.com/title.basics.tsv.gz";

    // The share of the progress bar the episode file takes. The basics file, about four times longer, takes the rest.
    private const double EpisodesShare = 0.2;

    private readonly TimeSpan _patience = patience ?? TimeSpan.FromMinutes(1);
    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>Raised on a background thread when the library's rows have other ratings than before.</summary>
    public event Action? RatingsChanged;

    /// <summary>
    /// Fetches the files and replaces what is loaded. Files IMDb has not changed since then are not fetched again. A
    /// failure or a cancel leaves the earlier data in place.
    /// </summary>
    /// <returns>What is loaded now.</returns>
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
            using var ask = new HttpRequestMessage(HttpMethod.Get, RatingsUrl);
            var loaded = data.Info;
            ask.Headers.IfModifiedSince = loaded?.DataDate;
            using var ratingsReply = await http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (loaded is not null && ratingsReply.StatusCode == HttpStatusCode.NotModified) return loaded;

            ratingsReply.EnsureSuccessStatusCode();
            using var ratings = new MemoryStream();
            await using (var body = new PatientStream(await ratingsReply.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), _patience, ct))
            {
                await body.CopyToAsync(ratings, ct).ConfigureAwait(false);
            }

            ratings.Position = 0;
            var dataDate = ratingsReply.Content.Headers.LastModified ?? time.GetUtcNow();

            using var episodesReply = await http.GetAsync(EpisodesUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            episodesReply.EnsureSuccessStatusCode();
            var length = episodesReply.Content.Headers.ContentLength;
            await using var episodes = new PatientStream(await episodesReply.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), _patience, ct);

            var read = new Progress(progress, length, 0, EpisodesShare);
            var basicsRead = new Progress(progress, null, EpisodesShare, 1 - EpisodesShare);
            HttpResponseMessage? basicsReply = null;
            ImdbDatasetInfo info;
            try
            {
                // The titles file is asked for once the episode file is read, so its connection never sits idle.
                info = await Task.Run(() => data.Import(ratings, episodes, dataDate, read, ct, OpenBasics, basicsRead), ct).ConfigureAwait(false);
            }
            finally
            {
                basicsReply?.Dispose();
            }

            Use();
            return info;

            // On the import's thread pool thread, which no other work waits on.
            Stream OpenBasics()
            {
                basicsReply = http.GetAsync(BasicsUrl, HttpCompletionOption.ResponseHeadersRead, ct).GetAwaiter().GetResult();
                basicsReply.EnsureSuccessStatusCode();
                basicsRead.Length = basicsReply.Content.Headers.ContentLength;
                return new PatientStream(basicsReply.Content.ReadAsStream(ct), _patience, ct);
            }
        }
        catch (IOException e) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException("The download from IMDb broke off.", e);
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

    // One file's bytes as its share of the whole download, which starts at from.
    private sealed class Progress(IProgress<ImdbDownloadProgress>? to, long? length, double from, double share) : IProgress<long>
    {
        public long? Length { get; set; } = length;

        public void Report(long value) =>
            to?.Report(new ImdbDownloadProgress(Length is > 0 ? from + share * Math.Clamp((double)value / Length.Value, 0, 1) : null));
    }
}
