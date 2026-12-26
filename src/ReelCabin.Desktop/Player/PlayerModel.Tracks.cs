using System.Diagnostics;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Probing;

namespace ReelCabin.Desktop.Player;

// Audio and subtitles: what plays, what is kept for the title, and the subtitles that show after a skip back.
public sealed partial class PlayerModel
{
    // A longer way back is not for a line that was missed.
    private const double MissedLineS = 30;

    private readonly UiTimer _subtitlesOver;
    private PlaybackTracks _usual = new();
    private double? _subtitlesUntilS;
    private bool _pickedBefore;
    private PlayerTrack? _firstSubtitle;
    private PlayerTrack? _lastSubtitle;
    private Task _keeping = Task.CompletedTask;
    private Sitting? _sitting;

    /// <summary>The tracks picked for a title since the player opened. A language can't tell a commentary from the film's own sound.</summary>
    private sealed record Sitting(int TitleId, PlayerTrack? Audio = null, PlayerTrack? Subtitle = null, bool NoSubtitles = false);

    public IReadOnlyList<PlayerTrack> AudioTracks => Of(TrackKind.Audio);

    public IReadOnlyList<PlayerTrack> SubtitleTracks => Of(TrackKind.Subtitle);

    public PlayerTrack? Audio => AudioTracks.FirstOrDefault(t => t.Selected);

    /// <summary>The subtitles the viewer has on. Those that only show for a missed line don't count.</summary>
    public PlayerTrack? Subtitle => _subtitlesUntilS is null ? ShownSubtitle : null;

    /// <summary>Subtitles are on for a moment, after a skip back.</summary>
    public bool ShowsMissedLine => _subtitlesUntilS is not null;

    private PlayerTrack? ShownSubtitle => SubtitleTracks.FirstOrDefault(t => t.Selected);

    public string NameOf(PlayerTrack track) =>
        TrackNames.Of(track, 1 + Of(track.Kind).TakeWhile(t => t.Id != track.Id).Count());

    public void PickAudio(PlayerTrack track)
    {
        if (Player is null) return;
        HearInQuality(track);
        if (Facts?.TitleId is not { } title) return;
        _sitting = Sat(title) with { Audio = track };
        KeepTracks(kept => kept with { AudioLanguage = AudioToKeep(track) });
    }

    /// <summary>Null turns subtitles off.</summary>
    public void PickSubtitle(PlayerTrack? track)
    {
        if (Player is not { } player) return;
        _subtitlesUntilS = null;
        _subtitlesOver.Stop();
        player.PickSubtitle(track?.Id);
        if (Facts?.TitleId is not { } title) return;
        _sitting = Sat(title) with { Subtitle = track, NoSubtitles = track is null };
        KeepTracks(kept => kept with { Subtitles = SubtitlesToKeep(track) });
    }

    /// <summary>Turns subtitles off, or on with the ones that were on last, or else those for the audio's language.</summary>
    public void ToggleSubtitles()
    {
        if (!IsOpen) return;
        if (Subtitle is not null)
        {
            _lastSubtitle = Subtitle;
            PickSubtitle(null);
            Say(new PlayerNews("Subtitles off", FilmIcon.Tracks) { Always = true });
            return;
        }

        var track = SubtitleTracks.FirstOrDefault(t => t.Id == _lastSubtitle?.Id)
            ?? Preferred(_usual.Subtitles) ?? InLanguageOf(Audio) ?? SubtitleTracks.FirstOrDefault(t => !t.Forced) ?? SubtitleTracks.FirstOrDefault();
        if (track is not null) PickSubtitle(track);
        Say(new PlayerNews(track is null ? "No subtitles" : NameOf(track), FilmIcon.Tracks) { Always = true });
    }

    /// <summary>Adds a file with subtitles and turns them on.</summary>
    public async Task AddSubtitlesAsync(string path)
    {
        if (Player is not { } player || !IsOpen) return;
        var added = await player.AddSubtitleAsync(path);
        if (Player != player) return;
        _subtitlesUntilS = null;
        Say(new PlayerNews(added ? Path.GetFileName(path) : "This file has no subtitles", FilmIcon.Tracks) { Always = true, Lasts = PlayerNews.ToRead });
        Tell();
    }

    private IReadOnlyList<PlayerTrack> Of(TrackKind kind) => (_tracksOf?.Tracks ?? State.Tracks).Where(t => t.Kind == kind).ToList();

    private void ResetTracks()
    {
        (_subtitlesUntilS, _pickedBefore, _firstSubtitle, _lastSubtitle) = (null, false, null, null);
    }

    private void ShowSubtitlesUntil(TimeSpan place)
    {
        if (!_settings.SubtitlesAfterSkip || Subtitle is not null) return;
        var until = Math.Max(place.TotalSeconds, _subtitlesUntilS ?? 0);
        if (until - Position.TotalSeconds > MissedLineS + PlaceSlackS)
        {
            HideMissedLine();
            return;
        }

        if (_subtitlesUntilS is null)
        {
            if (InLanguageOf(Audio) is not { } track) return;
            Player!.PickSubtitle(track.Id);
        }

        _subtitlesUntilS = until;
        PlanSubtitles();
        Tell();
    }

    private void PlanSubtitles()
    {
        if (_subtitlesUntilS is { } until && Position.TotalSeconds >= until - PlaceSlackS) HideMissedLine();
        else Plan(_subtitlesOver, _subtitlesUntilS);
    }

    private void HideMissedLine()
    {
        if (_subtitlesUntilS is null) return;
        _subtitlesUntilS = null;
        _subtitlesOver.Stop();
        Player?.PickSubtitle(null);
        Tell();
    }

    // The library knows the languages kept for a title, and mpv has picked by them. Which track of a language it was, only
    // this sitting knows.
    private void PickAsBefore()
    {
        if (_pickedBefore || !IsOpen || Facts is null || Player is not { } player) return;
        _pickedBefore = true;
        _firstSubtitle = ShownSubtitle;
        if (_sitting is not { } sitting || sitting.TitleId != Facts.TitleId) return;

        if (sitting.Audio is { } audio && Same(AudioTracks, audio) is { Selected: false } heard) HearInQuality(heard);
        if (sitting.NoSubtitles)
        {
            if (ShownSubtitle is not null) player.PickSubtitle(null);
        }
        else if (sitting.Subtitle is { } subtitle && Same(SubtitleTracks, subtitle) is { Selected: false } read)
        {
            player.PickSubtitle(read.Id);
        }
    }

    private static PlayerTrack? Same(IReadOnlyList<PlayerTrack> tracks, PlayerTrack other) =>
        tracks.FirstOrDefault(t => (t.Language, t.Title, t.Forced, t.HearingImpaired) == (other.Language, other.Title, other.Forced, other.HearingImpaired))
        ?? tracks.FirstOrDefault(t => TrackNames.LanguageOf(t) is { } language && language == TrackNames.LanguageOf(other)
            && (t.Forced, t.HearingImpaired) == (other.Forced, other.HearingImpaired));

    private Sitting Sat(int title) => _sitting?.TitleId == title ? _sitting : new Sitting(title);

    // Only what differs from what would play anyway is kept, so a title isn't marked as changed for nothing.
    private void KeepTracks(Func<PlaybackTracks, PlaybackTracks> change)
    {
        if (_parts.KeepTracks is not { } keep || Facts is not { TitleId: { } title } facts) return;
        var tracks = change(facts.Tracks ?? new PlaybackTracks());
        if (tracks == (facts.Tracks ?? new PlaybackTracks())) return;
        Facts = facts with { Tracks = tracks.IsEmpty ? null : tracks };
        var before = _keeping;
        _keeping = Task.Run(async () =>
        {
            await before.ConfigureAwait(false);
            try
            {
                keep(title, tracks.IsEmpty ? null : tracks);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"The title's tracks weren't kept: {e.GetType().Name}: {e.Message}");
            }
        });
    }

    private string? AudioToKeep(PlayerTrack track)
    {
        var anyway = InLanguage(AudioTracks, _usual.AudioLanguage) ?? AudioTracks.FirstOrDefault();
        var language = Keepable(track);
        return anyway is not null && language == Keepable(anyway) ? null : language;
    }

    private string? SubtitlesToKeep(PlayerTrack? track)
    {
        var picked = track is null ? PlaybackTracks.Off : Keepable(track) ?? PlaybackTracks.On;
        var anyway = Preferred(_usual.Subtitles) is { } usual ? Keepable(usual)
            : _usual.Subtitles == PlaybackTracks.Off ? PlaybackTracks.Off
            : Facts?.Tracks?.Subtitles is not null ? null // it was the title's own choice that picked the first ones
            : _firstSubtitle is { } first ? Keepable(first) ?? PlaybackTracks.On
            : PlaybackTracks.Off;
        return picked == anyway ? null : picked;
    }

    // PlaybackTracks has no Russian.
    private static string? Keepable(PlayerTrack track) => TrackNames.LanguageOf(track) is { } language && language != "ru" ? language : null;

    private PlayerTrack? Preferred(string? language) =>
        language is null or PlaybackTracks.On or PlaybackTracks.Off ? null : InLanguage(SubtitleTracks, language);

    private PlayerTrack? InLanguageOf(PlayerTrack? audio) =>
        audio is not null && TrackNames.LanguageOf(audio) is { } language ? InLanguage(SubtitleTracks, language) : null;

    // The full ones before those that also describe sounds. Forced ones have only signs and foreign speech.
    private static PlayerTrack? InLanguage(IReadOnlyList<PlayerTrack> tracks, string? language) =>
        FfprobeMediaInfoProbe.NormalizeLanguage(language) is { } code
            ? tracks.Where(t => !t.Forced && TrackNames.LanguageOf(t) == code).OrderBy(t => t.HearingImpaired).FirstOrDefault()
            : null;
}
