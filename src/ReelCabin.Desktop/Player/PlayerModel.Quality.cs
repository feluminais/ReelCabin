using System.Diagnostics;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Remote;

namespace ReelCabin.Desktop.Player;

// The quality of a film that comes from another PC. Its menu answers from memory, and a change is made on the thread pool.
public sealed partial class PlayerModel
{
    public const string TooManyConverted = "Too many videos are being converted. Try again later.";

    private QualityPlayer? _tracksOf;
    private IPlaybackQuality? _quality;
    private bool _qualityBegun;

    // Picked since the player opened. The next episode begins with it.
    private string? _pickedQuality;

    /// <summary>What there is to pick from. Null when the film is on this PC, or only its original can be had.</summary>
    public QualityMenu? Quality => _quality?.Menu;

    /// <summary>The height that arrives now: "1080p".</summary>
    public string QualityText => Quality is { } menu ? HeightOf(menu, menu.Playing) : "";

    /// <summary>A choice as its height: "2160p" for the film itself.</summary>
    public static string HeightOf(QualityMenu menu, string id) => id == QualityPick.Original ? $"{menu.Offer.SourceHeight}p" : id;

    /// <summary>Changes the quality. The film goes on until the new one is there.</summary>
    /// <returns>Why it stayed as it was. Null when it changed, or when a later pick took its place.</returns>
    public async Task<string?> PickQualityAsync(string pick)
    {
        if (_quality is not { } quality) return null;
        var problem = await ChangeQualityAsync(quality, () => quality.PickAsync(pick, CancellationToken.None));
        if (problem is null && _quality == quality) _pickedQuality = pick;
        return problem;
    }

    /// <summary>Measures the connection, which takes about a second and a half.</summary>
    /// <returns>Why it couldn't. Null when it did, or when <paramref name="ct"/> ended it.</returns>
    public async Task<string?> TestSpeedAsync(CancellationToken ct) =>
        _quality is { } quality ? await ChangeQualityAsync(quality, () => quality.TestAsync(ct)) : null;

    /// <summary>Says over the picture why the quality stayed as it was, once nothing else shows it.</summary>
    public void SayQuality(string problem) => Say(new PlayerNews(problem) { Always = true, Lasts = PlayerNews.ToRead });

    private async Task FindQualityAsync(BuiltInPlayer player, QualityPlayer tracks)
    {
        if (_parts.Quality is not { } source) return;
        IPlaybackQuality? found = null;
        try
        {
            found = await Task.Run(() => source.QualityOfAsync(player.Film, tracks, CancellationToken.None));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The film's qualities aren't known: {e.GetType().Name}: {e.Message}");
        }

        if (found is null || Player != player) return;
        _quality = found;
        found.Changed += Queue;
        Apply();
    }

    // Once the film itself is open: it says which audio there is, and a lower quality has only the one that is asked for.
    private void BeginQuality()
    {
        if (_quality is not { } quality || _qualityBegun || !IsOpen) return;
        _qualityBegun = true;
        var pick = _pickedQuality ?? _settings.Quality;
        if (pick != QualityPick.Auto && quality.Menu.Offer.Choices.All(choice => choice.Id != pick)) return; // the original, which plays already
        _ = BeginAsync();

        async Task BeginAsync()
        {
            var problem = await ChangeQualityAsync(quality, () => quality.PickAsync(pick, CancellationToken.None));

            // With Auto the film plays as well as it can, and nobody asked for more.
            if (problem is not null && pick != QualityPick.Auto) SayQuality(problem);
        }
    }

    private void HearInQuality(PlayerTrack track)
    {
        if (Player is not { } player || _tracksOf is not { } tracks) return;
        var before = tracks.AudioTrack;
        tracks.Heard(track.Id);
        if (tracks.IsOriginal || _quality is not { } quality)
        {
            player.PickAudio(track.Id);
            return;
        }

        _ = ChangeAsync();

        async Task ChangeAsync()
        {
            if (await ChangeQualityAsync(quality, () => quality.PickAudioAsync(track.Id - 1, CancellationToken.None)) is not { } problem) return;
            if (before is { } was && tracks.AudioTrack == track.Id - 1) tracks.Heard(was + 1);
            SayQuality(problem);
            Tell();
        }
    }

    private void LeaveQuality()
    {
        if (_quality is { } quality) quality.Changed -= Queue;
        (_quality, _tracksOf, _qualityBegun) = (null, null, false);
    }

    private async Task<string?> ChangeQualityAsync(IPlaybackQuality quality, Func<Task> change)
    {
        try
        {
            await Task.Run(change);
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (_quality != quality) return null; // the film is over
            Trace.TraceWarning($"The quality stayed as it was: {e.GetType().Name}: {e.Message}");
            return e switch
            {
                ApiException { Code: ApiErrorCode.QualityBusy } => TooManyConverted,
                ServerUnreachableException or IdentityChangedException => "Can't reach the server. Try again.",
                _ => "This quality can't be played. Try another one.",
            };
        }
    }
}
