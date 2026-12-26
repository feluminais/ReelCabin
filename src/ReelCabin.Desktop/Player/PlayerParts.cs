using ReelCabin.Core.Activity;
using ReelCabin.Core.Credits;
using ReelCabin.Core.Party;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Player;

/// <summary>What the player's controls use of the app. Whatever this PC doesn't have is null, and its control is left out.</summary>
public sealed record PlayerParts(SettingsStore Settings, IPlaybackService Playback, ActivityHub Hub, TimeProvider Time)
{
    /// <summary>Looks up the file that a player was started with in the library. Called on the thread pool.</summary>
    public Func<string, FilmFacts?> Find { get; init; } = _ => null;

    /// <summary>The picture of an episode, as a file. Null when there is none to have.</summary>
    public Func<int, CancellationToken, Task<string?>>? Still { get; init; }

    /// <summary>A picture that stands for the film: of the episode, or the title's poster. Called on the thread pool.</summary>
    public Func<FilmFacts, CancellationToken, Task<string?>>? Cover { get; init; }

    /// <summary>Pictures from anywhere in a film. Only on the PC that has the files: from another one they would take too long.</summary>
    public Func<string, PreviewFrames>? Previews { get; init; }

    /// <summary>The installed players besides this one. Called on the thread pool.</summary>
    public Func<IReadOnlyList<PlayerChoice>> OtherPlayers { get; init; } = () => [];

    /// <summary>The tracks Settings asks for. Called on the thread pool.</summary>
    public Func<PlaybackTracks> UsualTracks { get; init; } = () => new();

    /// <summary>Keeps a title's own tracks, or forgets them with null. Called on the thread pool.</summary>
    public Action<int, PlaybackTracks?>? KeepTracks { get; init; }

    /// <summary>Only on the PC that has the files.</summary>
    public CreditsStore? Credits { get; init; }

    public PartySession? Party { get; init; }

    /// <summary>The people in the room and what they do. Comes with <see cref="Party"/>.</summary>
    public PartyBarViewModel? People { get; init; }

    public PartyChatViewModel? Chat { get; init; }

    /// <summary>Only on a PC that joined a library.</summary>
    public IQualitySource? Quality { get; init; }

    /// <summary>The films are on this PC, or on a drive of it.</summary>
    public bool HasFiles => Quality is null;
}
