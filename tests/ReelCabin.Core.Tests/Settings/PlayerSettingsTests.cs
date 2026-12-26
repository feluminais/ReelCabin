using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Tests.Settings;

public sealed class PlayerSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void WhatThePlayerKeeps_IsThereNextTime()
    {
        var path = Path.Combine(_dir, "settings.json");
        var kept = new PlayerSettings { EndsAtCredits = false, SkipSeconds = 30, Volume = 35, Muted = true, SubtitleScale = 1.5, SubtitlePosition = 90 };
        new SettingsStore(path).Save(new AppSettings { Player = kept });

        Assert.Equal(kept, new SettingsStore(path).Load().Player);
    }

    [Fact]
    public void ValuesThePlayerCantTake_AreBroughtBack()
    {
        var kept = new PlayerSettings
        {
            SkipSeconds = 7, Volume = 900, VolumeBoost = 5000, SubtitleScale = double.NaN, SubtitlePosition = -3, Quality = "4320p",
        }.Kept();

        Assert.Equal(new PlayerSettings { VolumeBoost = PlayerSettings.MaxBoost, SubtitlePosition = 0 }, kept);
        Assert.Equal(kept, kept.Kept());
    }

    [Fact]
    public void ThePlayerNeverOverwrites_WhatOnlyTheSettingsPageSets()
    {
        var player = new PlayerSettings { Volume = 20, SkipSeconds = 5, Quality = "720p" };
        var page = new PlayerSettings { Volume = 80, SkipSeconds = 30, Quality = "original" };

        Assert.Equal(new PlayerSettings { Volume = 20, SkipSeconds = 30, Quality = "original" }, player.WithChoicesOf(page));
    }
}
