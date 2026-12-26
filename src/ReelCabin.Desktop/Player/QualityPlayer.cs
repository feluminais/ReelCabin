using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Remote;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// The built-in player, as a change of quality moves it. It remembers the tracks the film itself has: a lower quality comes with
/// one audio track, and with its subtitles as files that don't say what they are for.
/// </summary>
internal sealed class QualityPlayer(BuiltInPlayer player) : IQualityPlayer
{
    private IReadOnlyList<PlayerTrack> _own = [];

    // The audio asked for last, by libmpv's number. 0 while nobody asked.
    private volatile int _asked;

    public TimeSpan Position => player.Position;

    // libmpv counts from 1.
    public int? AudioTrack => AudioId is { } id ? id - 1 : null;

    /// <summary>The film itself is open, or being opened, and not a lower quality of it.</summary>
    public bool IsOriginal => player.File == player.Film;

    /// <summary>Every track of the film, whichever quality plays. From the UI thread.</summary>
    public IReadOnlyList<PlayerTrack> Tracks
    {
        get
        {
            var (state, isOriginal) = (player.State, IsOriginal);
            if (isOriginal && state.Open) return _own = state.Tracks;
            if (_own.Count == 0) return state.Tracks;
            if (state.Open)
            {
                var shown = state.Tracks.Where(t => t.Kind == TrackKind.Subtitle).ToDictionary(t => t.Id);
                _own = [.. _own.Select(t => t.Kind == TrackKind.Subtitle ? t with { Selected = shown.Remove(t.Id, out var now) && now.Selected } : t), .. shown.Values];
            }

            var heard = AudioId;
            return [.. _own.Select(t => t.Kind == TrackKind.Audio ? t with { Selected = t.Id == heard } : t)];
        }
    }

    private int? AudioId => _asked is > 0 and var asked ? asked
        : (IsOriginal && player.State is { Open: true } state ? state.Tracks : _own).FirstOrDefault(t => t is { Kind: TrackKind.Audio, Selected: true })?.Id;

    /// <summary>Takes note of the audio the viewer turned on, which the next source opens with.</summary>
    public void Heard(int id) => _asked = id;

    public Task ReopenAsync(PlayerSource source, CancellationToken ct) => player.ReopenAsync(
        source.Url,
        source is { IsOriginal: true, AudioTrack: { } track } ? track + 1 : null,
        [.. source.Subtitles.Select(s => new SubtitleFile(s.Url, s.Title, s.Language))],
        ct);
}
