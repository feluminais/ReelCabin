using ReelCabin.Core.Storage;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Desktop.Tests.Support;

/// <summary>Deletes the temp data folder of a test that ran the app's real services.</summary>
internal static class DataFolder
{
    // Far longer than any read takes, so a connection that nobody closes fails the test and does not hang the run.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Call once the services are disposed. That stops background work (a page that loads, the search for credits)
    /// without waiting for it, and Windows refuses to delete library.db while one of them still has it open.
    /// </summary>
    public static async Task DeleteAsync(string dir, params IEnumerable<LibraryDatabase> databases)
    {
        await Task.WhenAll(databases.Select(db => db.CloseAsync())).WaitAsync(Limit).ConfigureAwait(false);
        SqliteConnection.ClearAllPools(); // a closed connection stays open in its pool
        Directory.Delete(dir, recursive: true);
    }
}
