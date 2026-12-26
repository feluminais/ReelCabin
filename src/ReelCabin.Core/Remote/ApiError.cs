using System.Text.Json.Serialization;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Remote;

// Sent by name, so a code keeps its meaning if the list changes.
[JsonConverter(typeof(JsonStringEnumConverter<ApiErrorCode>))]
public enum ApiErrorCode
{
    NotFound,
    Unauthorized,
    InviteDead,
    WrongPassword,
    Locked,
    Disabled,
    PasswordTooShort,
    FileMissing,
    DriveUnavailable,
    StreamStopped,
    TooManyStreams,
    TooLarge,
    VersionMismatch,
    BadRequest,

    /// <summary>Too many sign-ins at once. Nothing is wrong with the name or the password, so a moment later it can work.</summary>
    Busy,

    /// <summary>The pairing code typed isn't the one shown.</summary>
    WrongCode,

    /// <summary>Never sent: what a viewer's proxy reports when a stream broke and no answer said why.</summary>
    Unreachable,

    /// <summary>The new password is one a guesser tries early. Sent as <see cref="ApiErrorBody.TooEasy"/> says.</summary>
    PasswordTooEasy,

    /// <summary>The owner turned downloads off for this account. Streaming still works.</summary>
    DownloadsOff,

    /// <summary>Another account already has that name.</summary>
    NameTaken,

    /// <summary>The collection was changed on another device since the revision the edit names. Nothing was saved.</summary>
    CollectionChanged,

    /// <summary>
    /// The PC converts as many videos as it can at once, or this one is too slow to convert. The file itself still plays.
    /// </summary>
    QualityBusy,
}

/// <param name="Code">Required, because an enum left out would read as its first member.</param>
/// <param name="TooEasy">
/// Narrows <see cref="ApiErrorCode.PasswordTooShort"/> to <see cref="ApiErrorCode.PasswordTooEasy"/>. A viewer from
/// before that code would take it for a server it can't reach, so it travels under the one it knows.
/// </param>
/// <param name="Problem">
/// With <see cref="ApiErrorCode.NotFound"/> for a title, season or person the server asked its metadata source for:
/// why the source gave none. A viewer from before this field reads the code alone.
/// </param>
public sealed record ApiErrorBody(
    [property: JsonRequired] ApiErrorCode Code,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool TooEasy = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MetadataProblem? Problem = null)
{
    public static ApiErrorBody For(ApiErrorCode code) => code == ApiErrorCode.PasswordTooEasy
        ? new ApiErrorBody(ApiErrorCode.PasswordTooShort, TooEasy: true)
        : new ApiErrorBody(code);

    /// <summary>The code as this version reads it.</summary>
    [JsonIgnore]
    public ApiErrorCode Meaning => TooEasy && Code == ApiErrorCode.PasswordTooShort ? ApiErrorCode.PasswordTooEasy : Code;
}

public static class ApiVersion
{
    public const int Current = 1;
}
