using ReelCabin.Core.Probing;

namespace ReelCabin.Core.Tests.Probing;

public sealed class FfprobeLocationTests : IDisposable
{
    private readonly string _appFolder = Path.Combine(Path.GetTempPath(), "reelcabin-ffprobe-" + Guid.NewGuid().ToString("N"));

    public FfprobeLocationTests() => Directory.CreateDirectory(_appFolder);

    public void Dispose() => Directory.Delete(_appFolder, recursive: true);

    private string Bundle()
    {
        var bundled = Path.Combine(_appFolder, "ffprobe", "ffprobe.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(bundled)!);
        File.WriteAllBytes(bundled, []);
        return bundled;
    }

    [Fact]
    public void Resolve_ConfiguredPath_WinsOverTheBundledOne()
    {
        Bundle();
        Assert.Equal(@"C:\tools\ffprobe.exe", FfprobeLocation.Resolve(@"C:\tools\ffprobe.exe", _appFolder));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Resolve_NothingConfigured_UsesTheBundledOne(string? configured)
    {
        var bundled = Bundle();
        Assert.Equal(bundled, FfprobeLocation.Resolve(configured, _appFolder));
    }

    [Fact]
    public void Resolve_NothingConfiguredOrBundled_LooksOnPath()
    {
        Assert.Equal("ffprobe", FfprobeLocation.Resolve(null, _appFolder));
    }
}
