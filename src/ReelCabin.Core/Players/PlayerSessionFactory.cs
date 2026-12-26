using ReelCabin.Core.Players.Kodi;
using ReelCabin.Core.Players.MediaControls;
using ReelCabin.Core.Players.MpcHc;
using ReelCabin.Core.Players.Mpv;
using ReelCabin.Core.Players.PotPlayer;
using ReelCabin.Core.Players.Vlc;

namespace ReelCabin.Core.Players;

/// <summary>
/// Picks the session that talks to a player outside this app. The app's own is made by
/// <see cref="BuiltIn.BuiltInPlayers.Create"/>, which has to know what plays now.
/// </summary>
public static class PlayerSessionFactory
{
    /// <summary>
    /// A new, unstarted session for <paramref name="player"/>: MPC-HC and MPC-BE (the same slave protocol), mpv and
    /// mpv.net (the same IPC), VLC, PotPlayer, Kodi, a Microsoft Store player, or launch-only for a custom program. An MPC or a VLC that opens the
    /// file and never connects raises nothing until it closes. <c>PlaybackService</c> then says it reported no progress.
    /// </summary>
    /// <exception cref="ArgumentException">The player id is not one of mpc-hc, mpc-be, mpv, mpv.net, vlc, potplayer, kodi, media-player, movies-tv, custom.</exception>
    public static IPlayerSession Create(PlayerInfo player) => Create(player, new PlaybackTracks());

    /// <summary>Creates a session with title lookup for Store players.</summary>
    public static IPlayerSession Create(PlayerInfo player, Func<string, string?> findByTitle) =>
        Create(player, new PlaybackTracks(), findByTitle);

    /// <summary>Creates a session with startup track preferences and optional title lookup for Store players.</summary>
    public static IPlayerSession Create(PlayerInfo player, PlaybackTracks tracks, Func<string, string?>? findByTitle = null) => player.Id switch
    {
        "mpc-hc" or "mpc-be" => MpcHcSession.Create(player, tracks: tracks),
        "mpv" or PlayerDetector.MpvNetId => MpvSession.Create(player, tracks),
        "vlc" => VlcSession.Create(player, tracks),
        PlayerDetector.PotPlayerId => PotPlayerSession.Create(player),
        PlayerDetector.KodiId => KodiSession.Create(player),
        PlayerDetector.CustomId => LaunchOnlySession.Create(player),
        _ when StoreApp.ById(player.Id) is not null => MediaControlsSession.Create(player, findByTitle),
        _ => throw new ArgumentException($"Unknown player id: {player.Id}", nameof(player)),
    };

    public static bool SupportsTrackPreferences(string playerId) =>
        playerId is PlayerDetector.BuiltInId or "mpc-hc" or "mpc-be" or "mpv" or PlayerDetector.MpvNetId or "vlc";

    /// <summary>
    /// Whether this player's session is an <see cref="IControllablePlayer"/>: the app's own, and every player
    /// <see cref="Create(PlayerInfo)"/> knows but a custom program.
    /// </summary>
    public static bool CanControl(string playerId) =>
        playerId is PlayerDetector.BuiltInId or "mpc-hc" or "mpc-be" or "mpv" or PlayerDetector.MpvNetId or "vlc" or PlayerDetector.PotPlayerId
            or PlayerDetector.KodiId
        || StoreApp.ById(playerId) is not null;
}
