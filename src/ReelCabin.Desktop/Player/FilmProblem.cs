using ReelCabin.Core.Remote;

namespace ReelCabin.Desktop.Player;

/// <summary>Why a film can't go on, in the phone's words.</summary>
/// <param name="Title">What happened.</param>
/// <param name="Step">What helps. Null when nothing does.</param>
/// <param name="CanRetry">Playing it again can work.</param>
public sealed record FilmProblem(string Title, string? Step, bool CanRetry)
{
    public static readonly FilmProblem CantPlay = new("This file can't be played", null, CanRetry: false);
    public static readonly FilmProblem CantStart = new("The player couldn't start", "Restart ReelCabin and try again.", CanRetry: false);
    public static readonly FilmProblem DriveMissing = new("The drive with this file isn't connected", "Connect the drive and try again.", CanRetry: true);
    public static readonly FilmProblem FileMissing = new("This file is no longer on this PC", null, CanRetry: false);

    /// <summary>What the PC with the files answered.</summary>
    public static FilmProblem Of(ApiErrorCode code) => code switch
    {
        ApiErrorCode.StreamStopped => new("The owner stopped this stream", "Play it again later.", true),
        ApiErrorCode.FileMissing => new("This file is no longer on the server", null, false),
        ApiErrorCode.DriveUnavailable => new("The drive with this file isn't connected", "Ask the owner to connect it.", true),
        ApiErrorCode.TooManyStreams => new("Too many videos are playing on this account", "Stop one of them and try again.", true),
        ApiErrorCode.Unreachable => new("Can't reach the server", "Check that the owner's PC is awake and sharing.", true),
        ApiErrorCode.NotFound => new("This file isn't shared with you anymore", null, false),
        ApiErrorCode.Unauthorized => new("You've been signed out of this library", null, false),
        _ => new("This file can't be played", "Try again later.", true),
    };

    /// <summary>Why a file of this PC didn't open. Asks the drive, so never on the UI thread.</summary>
    public static FilmProblem OfFile(string path)
    {
        if (File.Exists(path)) return CantPlay;
        return Path.GetPathRoot(path) is { Length: > 0 } root && !Directory.Exists(root) ? DriveMissing : FileMissing;
    }
}
