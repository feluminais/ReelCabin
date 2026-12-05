using Avalonia.Controls;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Sizing;

namespace ReelCabin.Desktop.Tests;

public class UiSizesTests
{
    [Theory]
    [InlineData(1200, 0)]
    [InlineData(1399, 0)]
    [InlineData(1400, 1)]
    [InlineData(1707, 2)] // a maximised window on 2560 px at 150% scaling
    [InlineData(1920, 2)]
    [InlineData(2560, 3)]
    [InlineData(3840, 4)]
    public void WiderWindows_StepUp(double width, int step) => Assert.Equal(step, UiSizes.StepFor(width, growWithWindow: true));

    [Fact]
    public void GrowingOff_KeepsTheSizesAtEveryWidth() =>
        Assert.Equal(UiSizes.For(new AppSettings { GrowWithWindow = false }, 1200), UiSizes.For(new AppSettings { GrowWithWindow = false }, 3840));

    [Fact]
    public void UiSize_ScalesTextOnly_AndPosterSize_PostersOnly()
    {
        var baseline = UiSizes.For(new AppSettings(), 1200);
        var biggerText = UiSizes.For(new AppSettings { UiSizePercent = 130 }, 1200);
        var smallerPosters = UiSizes.For(new AppSettings { PosterSize = PosterSize.Small }, 1200);

        Assert.True(biggerText.TextScale > baseline.TextScale);
        Assert.Equal(baseline.PosterWidth, biggerText.PosterWidth);
        Assert.True(smallerPosters.PosterWidth < baseline.PosterWidth);
        Assert.Equal(baseline.TextScale, smallerPosters.TextScale);
    }

    [Fact]
    public void Posters_AreDecodedAtTheirPixelWidth()
    {
        var resources = new ResourceDictionary();

        UiSizes.For(new AppSettings { PosterSize = PosterSize.Large }, 1920).Apply(resources, renderScaling: 1.5);

        // 286 px wide (176 x 1.25 x 1.3) at 150% is 429 pixels, rounded up to 440.
        Assert.Equal(440, resources["PosterDecodeWidth"]);
    }

    [Fact]
    public void LowSpecMode_StopsMotion_AndLightensPosters()
    {
        var on = new AppSettings { LowSpec = new LowSpecSettings { On = true } };
        var sizes = UiSizes.For(on, 1200);
        Assert.False(sizes.Motion);
        Assert.False(sizes.ScrollText);
        Assert.False(sizes.SmoothScrolling);
        Assert.True(sizes.LightPosters);

        var resources = new ResourceDictionary();
        sizes.Apply(resources, renderScaling: 1.5);
        Assert.Equal(200, resources["PosterDecodeWidth"]); // 176 px drawn width rounded up to 40 px, before the 150%
    }

    [Fact]
    public void LowSpecParts_ApplyOnlyWhileTheModeIsOn()
    {
        var off = UiSizes.For(new AppSettings { LowSpec = new LowSpecSettings { On = false } }, 1200);
        Assert.True(off.Motion);
        Assert.False(off.LightPosters);
        Assert.True(off.SmoothScrolling);

        var postersOnly = UiSizes.For(new AppSettings
        {
            LowSpec = new LowSpecSettings { On = true, StillMotion = false, DisableSmoothScrolling = false },
        }, 1200);
        Assert.True(postersOnly.Motion);
        Assert.True(postersOnly.LightPosters);
        Assert.True(postersOnly.SmoothScrolling);
    }

    [Fact]
    public void WindowsAnimationsOff_StopsMotion()
    {
        var sizes = UiSizes.For(new AppSettings(), 1200, animations: false);
        Assert.False(sizes.Motion);
        Assert.False(sizes.SmoothScrolling);
    }

    [Fact]
    public void PosterSizePercent_OverridesEnum_AndClamps()
    {
        var custom = UiSizes.For(new AppSettings { PosterSize = PosterSize.Small, PosterSizePercent = 120 }, 1200);
        var clampedLow = UiSizes.For(new AppSettings { PosterSizePercent = 10 }, 1200);
        var clampedHigh = UiSizes.For(new AppSettings { PosterSizePercent = 300 }, 1200);

        Assert.Equal(212, custom.PosterWidth); // Even(176 * 1.20)
        Assert.Equal(132, clampedLow.PosterWidth); // 176 * 0.75
        Assert.Equal(238, clampedHigh.PosterWidth); // Even(176 * 1.35)
    }
}
