using System.Diagnostics.CodeAnalysis;
using ReelCabin.Core.Players;

namespace ReelCabin.Core.Remote;

/// <summary>What <see cref="IPlaybackQuality.PickAsync"/> takes beside the id of a <see cref="QualityOption"/>.</summary>
public static class QualityPick
{
    /// <summary>What the connection carries: the file itself on the same network, or what a measured speed allows.</summary>
    public const string Auto = "auto";

    /// <summary>The file itself.</summary>
    public const string Original = "original";
}

/// <summary>A film's quality in one player, as its menu shows it.</summary>
/// <param name="Offer">The file's own quality and the lower ones to pick from.</param>
/// <param name="Picked">What the viewer picked: a <see cref="QualityPick"/> or an option's id.</param>
/// <param name="Playing">What plays: <see cref="QualityPick.Original"/> or an option's id.</param>
/// <param name="Recommended">The best the connection carries, in the same words. Null while its speed isn't known.</param>
/// <param name="Speed">The last measurement, or null when there is none or it is old.</param>
/// <param name="Changing">Another quality is being opened. The old one plays until then.</param>
public sealed record QualityMenu(QualityOffer Offer, string Picked, string Playing, string? Recommended, ConnectionSpeed? Speed, bool Changing);

/// <summary>What a player opens to go on with the film it is playing.</summary>
/// <param name="Url">On this PC.</param>
/// <param name="IsOriginal">It is the file itself, with every track inside.</param>
/// <param name="AudioTrack">
/// The audio to turn on, counted from 0 among the file's own, or null for the file's choice. At a lower quality it is the
/// only audio there is.
/// </param>
/// <param name="Subtitles">
/// At a lower quality, the subtitles inside the file, in its order: added like this they keep their numbers. Otherwise empty.
/// </param>
public sealed record PlayerSource(string Url, bool IsOriginal, int? AudioTrack, IReadOnlyList<PlayerSubtitle> Subtitles);

/// <param name="Url">On this PC.</param>
/// <param name="Language">As the video gives it, such as "eng".</param>
/// <param name="Default">The video marks it to be shown.</param>
/// <param name="Forced">It covers only foreign speech and signs.</param>
public sealed record PlayerSubtitle(string Url, string? Language, string? Title, bool Default, bool Forced);

/// <summary>What a change of quality needs from the app's own player. Other players always get the file itself.</summary>
public interface IQualityPlayer
{
    /// <summary>Where the film is, from memory. Before anything is open, where it will start.</summary>
    TimeSpan Position { get; }

    /// <summary>The audio that is on, counted from 0 among the file's own. Asked only while the file itself is open.</summary>
    int? AudioTrack { get; }

    /// <summary>
    /// Opens another source of the same film where this one is by then: playing or paused as it is, with the same subtitles,
    /// speed and volume. It is one session to everyone else, so no <see cref="PlaybackEvent"/> tells of the change.
    /// Completes when the new source is open.
    /// </summary>
    Task ReopenAsync(PlayerSource source, CancellationToken ct);
}

/// <summary>The quality of one film in one player.</summary>
public interface IPlaybackQuality
{
    QualityMenu Menu { get; }

    /// <summary><see cref="Menu"/> changed. Raised on any thread.</summary>
    event Action? Changed;

    /// <summary>
    /// Changes the quality and keeps the position and the tracks. A later pick overtakes one that is still under way. When
    /// it fails, the film goes on as it was.
    /// </summary>
    /// <param name="pick">A <see cref="QualityPick"/> or the id of one of the choices.</param>
    /// <param name="ct">Gives up.</param>
    /// <exception cref="ApiException">The server refused. <see cref="ApiErrorCode.QualityBusy"/> when every place is taken.</exception>
    /// <exception cref="ServerUnreachableException">No answer.</exception>
    /// <exception cref="IdentityChangedException">The server's certificate changed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> fired, or a later pick came.</exception>
    Task PickAsync(string pick, CancellationToken ct);

    /// <summary>
    /// Changes the audio at a lower quality, where the stream holds only one. Does nothing while the file itself plays: the
    /// player has every track then.
    /// </summary>
    /// <inheritdoc cref="PickAsync"/>
    Task PickAudioAsync(int track, CancellationToken ct);

    /// <summary>Measures the connection, for about a second and a half. What plays stays as it is.</summary>
    /// <inheritdoc cref="PickAsync"/>
    Task TestAsync(CancellationToken ct);
}

/// <summary>Gives the quality menu of a film that comes from a server which can lower it.</summary>
public interface IQualitySource
{
    /// <summary>
    /// Asked for once the player has its URL, before or after it opens it. Answers from memory, unless the server's drive was
    /// too slow at Play to say what the file is: then it asks once more.
    /// </summary>
    /// <param name="url">What the player was started with.</param>
    /// <param name="player">What a change of quality moves.</param>
    /// <param name="ct">Gives up.</param>
    /// <returns>Null when there is nothing to pick: an older server, one without the addon, or a file that is small already.</returns>
    Task<IPlaybackQuality?> QualityOfAsync(string url, IQualityPlayer player, CancellationToken ct);
}

/// <param name="urls">Makes the addresses the player opens.</param>
/// <param name="test">Knows the connection.</param>
/// <param name="url">The file itself, from <paramref name="urls"/>.</param>
/// <param name="nearby">What <see cref="ConnectionSpeedTest.IsNearbyAsync"/> just said.</param>
[SuppressMessage("Design", "CA1001", Justification = "A semaphore whose wait handle is never taken holds nothing to release.")]
internal sealed class PlaybackQuality(
    ApiClient api, IStreamUrls urls, ConnectionSpeedTest test, int fileId, string url, QualityOffer offer, IQualityPlayer player, bool nearby) : IPlaybackQuality
{
    // A third to spare: a film's rate and a connection's speed both go up and down.
    private const double Headroom = 1.35;

    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _turn = new(1);

    // The latest change, which cancels the one before it.
    private CancellationTokenSource? _change;
    private volatile bool _nearby = nearby;
    private QualityMenu _menu = new(offer, QualityPick.Original, QualityPick.Original, null, null, false);

    // Changed only by whoever has the turn.
    private string _picked = QualityPick.Original;
    private string? _folder;
    private int? _audio;

    public event Action? Changed;

    public QualityMenu Menu => Known(Volatile.Read(ref _menu));

    public Task PickAsync(string pick, CancellationToken ct)
    {
        if (pick is not (QualityPick.Auto or QualityPick.Original) && offer.Choices.All(choice => choice.Id != pick))
            throw new ArgumentException($"\"{pick}\" is not on the menu.", nameof(pick));

        return ChangeAsync(
            pick,
            async limit =>
            {
                var target = pick == QualityPick.Auto ? await ForConnectionAsync(limit).ConfigureAwait(false) : pick;
                if (target != _menu.Playing) await SwitchAsync(target, _folder is null ? player.AudioTrack : _audio, limit).ConfigureAwait(false);
                _picked = pick;
            }, ct);
    }

    public Task PickAudioAsync(int track, CancellationToken ct) => Menu is { Playing: QualityPick.Original, Changing: false }
        ? Task.CompletedTask
        : ChangeAsync(
            null,
            async limit =>
            {
                if (_folder is not null && track != _audio) await SwitchAsync(_menu.Playing, track, limit).ConfigureAwait(false);
            }, ct);

    public async Task TestAsync(CancellationToken ct)
    {
        await test.MeasureAsync(ct).ConfigureAwait(false);
        Changed?.Invoke();
    }

    /// <summary>The best that goes through a connection, or the smallest there is.</summary>
    internal static string BestFor(QualityOffer offer, long bitsPerSecond)
    {
        if (offer.SourceBitsPerSecond * Headroom <= bitsPerSecond || offer.Choices.Count == 0) return QualityPick.Original;

        return (offer.Choices.FirstOrDefault(choice => choice.BitsPerSecond * Headroom <= bitsPerSecond) ?? offer.Choices[^1]).Id;
    }

    // The speed is the connection's, so another film's menu can have measured it.
    private QualityMenu Known(QualityMenu menu)
    {
        var speed = test.Latest;
        return menu with
        {
            Speed = speed,
            Recommended = speed is not null ? BestFor(offer, speed.BitsPerSecond) : _nearby ? QualityPick.Original : null,
        };
    }

    private async Task<string> ForConnectionAsync(CancellationToken ct)
    {
        // Asked again: a laptop can have left home since the film began.
        if (_nearby = await test.IsNearbyAsync().ConfigureAwait(false)) return QualityPick.Original;

        var speed = test.Latest ?? await test.MeasureAsync(ct).ConfigureAwait(false);
        return speed is null ? _menu.Playing : BestFor(offer, speed.BitsPerSecond);
    }

    private async Task ChangeAsync(string? pick, Func<CancellationToken, Task> change, CancellationToken ct)
    {
        using var mine = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_gate)
        {
            _ = _change?.CancelAsync();
            _change = mine;
        }

        Set(menu => menu with { Picked = pick ?? menu.Picked, Changing = true });
        try
        {
            await _turn.WaitAsync(mine.Token).ConfigureAwait(false);
            try
            {
                await change(mine.Token).ConfigureAwait(false);
            }
            finally
            {
                _turn.Release();
            }
        }
        finally
        {
            // One that was overtaken leaves the menu to the later one.
            bool isLatest;
            lock (_gate)
            {
                isLatest = _change == mine;
                if (isLatest) _change = null;
            }

            if (isLatest) Set(menu => menu with { Picked = _picked, Changing = false });
        }
    }

    // The old source stays open until the player has the new one, so a refusal is only that.
    private async Task SwitchAsync(string target, int? audio, CancellationToken ct)
    {
        var old = _folder;
        if (target == QualityPick.Original)
        {
            await player.ReopenAsync(new PlayerSource(url, true, audio, []), ct).ConfigureAwait(false);
            _folder = null;
        }
        else
        {
            // Not stopped half-way: the server would have a playback nobody knows the name of.
            var request = new OpenQualityRequest(target, player.Position.TotalSeconds, audio);
            var reply = await api.OpenQualityAsync(fileId, request, CancellationToken.None).ConfigureAwait(false);
            var folder = urls.QualityUrlFor(url, reply.Session, request);
            try
            {
                ct.ThrowIfCancellationRequested();
                await player.ReopenAsync(new PlayerSource(folder + QualityNames.Playlist, false, audio, SubtitlesIn(reply, folder)), ct).ConfigureAwait(false);
            }
            catch
            {
                // Waited for: until the server has closed it, the one before it can't go on.
                await urls.ReleaseQualityAsync(folder).ConfigureAwait(false);
                throw;
            }

            _folder = folder;
        }

        _audio = audio;
        Set(menu => menu with { Playing = target });
        if (old is not null) _ = urls.ReleaseQualityAsync(old);
    }

    private static List<PlayerSubtitle> SubtitlesIn(OpenQualityReply reply, string folder) =>
    [
        .. reply.Subtitles.Select(subtitle => new PlayerSubtitle(
            // One left out would give the others the wrong numbers.
            QualityNames.SubtitleOf(subtitle.Name) is null ? throw new ServerUnreachableException() : folder + subtitle.Name,
            subtitle.Language, subtitle.Title, subtitle.Default, subtitle.Forced)),
    ];

    private void Set(Func<QualityMenu, QualityMenu> change)
    {
        lock (_gate)
        {
            var next = change(_menu);
            if (next == _menu) return;

            Volatile.Write(ref _menu, next);
        }

        Changed?.Invoke();
    }
}
