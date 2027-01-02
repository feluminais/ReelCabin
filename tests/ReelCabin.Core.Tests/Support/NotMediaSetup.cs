using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Support;

internal static class NotMediaSetup
{
    /// <summary>Marks a file as not a movie or show, as "Not a movie or show" does.</summary>
    public static void SetNotMedia(this LibraryDatabase db, int fileId) => new AsideStore(db, new MatchStore(db), TimeProvider.System).SetFiles([fileId], other: false);
}
