using ReelCabin.Core.Remote;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>What a viewer is told when something stands between them and the library. One place, so the Connect screen and the panel can't drift apart.</summary>
public static class FailureText
{
    public const string SignedOut = "You've been signed out of this library.";
    public const string IdentityChanged = "This server's identity changed. Ask for a new invite.";
    public const string InviteDead = "This invite no longer works. Ask for a new one.";
    // A name is locked for 15 minutes and an address for an hour, and the server does not say which it was.
    public const string Locked = "Too many tries. Wait up to an hour.";
    public const string Busy = "The server is busy. Try again in a moment.";
    public const string EasyPassword = "That password is too easy to guess. Pick another one.";
    private const string SameNetwork = "Connect both PCs to the same network.";
    private const string KeepOpen = "Keep ReelCabin open on the other PC.";
    private const string NoAnswer = "Can't reach that PC";

    public static Guidance WrongCode { get; } = new("Wrong code", ["Type the 6 digits shown on the other PC."]);

    public static Guidance DeadCode { get; } = new(
        "This code no longer works", ["Get a new code on the other PC."], "A code lasts 10 minutes, works once and allows 3 tries.");

    public static Guidance NoNearbyAnswer { get; } = new(NoAnswer, [SameNetwork, KeepOpen]);

    public static Guidance NoAnswerAtAddress { get; } = new(NoAnswer, ["Check the address.", SameNetwork, KeepOpen]);

    public static Guidance NotVerified { get; } = new(
        "Couldn't verify that PC", ["Get a new code on the other PC.", "Try again."],
        "Another device on the network may have answered in its place.");

    public static Guidance BadAddress { get; } = new("That address can't be used", ["Enter a name or IP address, like 192.168.1.20."]);

    public static Guidance NothingFound { get; } = new(
        "No library found",
        ["Check that the code is still showing.", SameNetwork, "Allow ReelCabin on Private networks in the other PC's firewall."],
        "A guest Wi-Fi keeps devices apart.");
    public const string FileMissing = "File missing";
    public const string NothingShared = "Nothing is shared with you yet.";
    public const string LoadFailed = "Couldn't load this page.";

    public static string Unreachable(string server) => $"Can't reach {server}. Their PC may be off or asleep, or sharing is off.";

    /// <param name="state">The state of the link.</param>
    /// <param name="server">The server's name.</param>
    /// <param name="serverVersion">The API version it last gave, which says which side is behind on a mismatch.</param>
    public static string For(ConnectionState state, string server, int? serverVersion) => state switch
    {
        ConnectionState.Unreachable => Unreachable(server),
        ConnectionState.SignedOut => SignedOut,
        ConnectionState.IdentityChanged => IdentityChanged,
        ConnectionState.VersionMismatch when serverVersion < ApiVersion.Current => "Update ReelCabin on the owner's PC.",
        ConnectionState.VersionMismatch => "Update ReelCabin on this PC.",
        _ => $"Connecting to {server}…",
    };
}
