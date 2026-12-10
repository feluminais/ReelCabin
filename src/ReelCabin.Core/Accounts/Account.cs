namespace ReelCabin.Core.Accounts;

public enum AccountRole { Owner, Viewer }

/// <param name="HasPassword">Whether a password is set. The hash itself is read through <see cref="AccountStore.PasswordHash"/>.</param>
/// <param name="FolderIds">The folders the account may reach. Null means all of them, including ones added later.</param>
/// <param name="CreatedAt">In UTC.</param>
/// <param name="LastSeen">In UTC. Null until the account has been seen.</param>
/// <param name="CanDownload">Whether the account's devices may download files to keep, as well as stream them.</param>
public sealed record Account(
    int Id, string Name, AccountRole Role, bool Disabled, bool HasPassword,
    IReadOnlyList<int>? FolderIds, DateTime CreatedAt, DateTime? LastSeen, bool CanDownload = true);
