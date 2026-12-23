using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Storage;

/// <summary>What counts as deleted, as opposed to out of reach.</summary>
public sealed class FilePresenceTests : IDisposable
{
    private readonly TempLibrary _lib = new();
    private readonly TempLibrary _drive = new();

    public void Dispose()
    {
        _lib.Dispose();
        _drive.Dispose();
    }

    [Fact]
    public void DeletedFile_AndOneWhoseFolderWasDeleted_AreGone()
    {
        _lib.Folder("Lost");

        Assert.True(FilePresence.IsGone(_lib.Root, @"Lost\a.mkv"));
        Assert.True(FilePresence.IsGone(_lib.Root, @"Heat (1995)\Extras\a.mkv"));
    }

    [Fact]
    public void FileThatIsThere_AndOneInALibraryFolderThatIsNot_AreNotGone()
    {
        _lib.File(@"Lost\a.mkv", 10);

        Assert.False(FilePresence.IsGone(_lib.Root, @"Lost\a.mkv"));
        Assert.False(FilePresence.IsGone(Path.Combine(_lib.Root, "Nowhere"), @"Lost\a.mkv"));
    }

    [Fact]
    public void FileBelowALinkToADriveThatIsNotConnected_IsNotGone()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Junctions are a Windows thing.");
        var target = _drive.Folder("Shows");
        _lib.Junction("Shows", target);
        Assert.True(FilePresence.IsGone(_lib.Root, @"Shows\Lost\a.mkv"));

        Directory.Delete(target);

        Assert.False(FilePresence.IsGone(_lib.Root, @"Shows\Lost\a.mkv"));
        Assert.False(FilePresence.IsGone(_lib.PathOf("Shows"), @"Lost\a.mkv"));
    }
}
