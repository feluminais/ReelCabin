using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Sizing;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using SkiaSharp;

namespace ReelCabin.Desktop.Tests;

/// <summary>
/// Frame baselines: a window rendered to a picture and compared, pixel for pixel, with a PNG a person looked at and
/// committed in <c>Golden/Frames/</c>. A failed comparison leaves the actual frame, the baseline and a difference
/// picture in <c>TestResults/golden/</c> of the checkout. <c>REELCABIN_GOLDEN_RECORD=1</c> writes the baselines.
/// The frames show the app as it looks with Windows' animation effects off, a state it ships in: nothing moves, and
/// floating surfaces such as the search palette have no shadow. Text uses the fonts Windows has installed, so the
/// baselines belong to the Windows build they were recorded on.
/// </summary>
internal static class Golden
{
    public const string RecordVariable = "REELCABIN_GOLDEN_RECORD";

    private static readonly Lazy<string> ProjectDirectory = new(() => Locate());

    /// <summary>The baselines, in the source tree of the checkout the tests were built from (not bin/).</summary>
    public static string FramesDirectory => Path.Combine(ProjectDirectory.Value, "Golden", "Frames");

    /// <summary>Where a failed comparison leaves its pictures: TestResults/golden/ at the checkout's root.</summary>
    public static string FailuresDirectory =>
        Path.GetFullPath(Path.Combine(ProjectDirectory.Value, "..", "..", "TestResults", "golden"));

    private static bool Recording => Environment.GetEnvironmentVariable(RecordVariable) == "1";

    /// <summary>
    /// Starts a frame test: skips it on GitHub's runners, then keeps what can vary between runs fixed (still motion and
    /// the en-US culture) until disposed.
    /// </summary>
    public static Scene Begin()
    {
        // Fonts come from Windows and differ between Windows builds, so CI renders other pixels than this PC. Lift
        // this once CI has rendered the baselines unchanged for a week (see docs/development.md).
        Assert.SkipWhen(Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true",
            "Frame baselines run locally and in the merge gate, not on GitHub's runners yet.");
        return new Scene();
    }

    /// <summary>
    /// Settles the window (layout, every shown poster decoded), renders it and compares the frame with the baseline
    /// <paramref name="name"/>.png. Fails with the number of differing pixels and where the pictures are.
    /// </summary>
    public static async Task Check(TopLevel window, string name)
    {
        ClearFailure(name);
        await Settle(window);
        await Repaint(window);
        var actual = Render(window);
        var again = Render(window);
        var unsteady = Compare(actual, again);
        if (unsteady.Pixels > 0)
        {
            var at = Save(name, actual, null);
            Assert.Fail($"Frame '{name}' changed between two renders of the same window: {unsteady.Describe()}. Something " +
                        $"still moves or loads when the frame is taken. Frame: {Path.Combine(at, name + ".actual.png")}");
        }

        var baselinePath = Path.Combine(FramesDirectory, name + ".png");
        var baseline = Baseline(name);
        if (Recording)
        {
            if (baseline is not null && Compare(baseline, actual).Pixels == 0) return;

            var was = baseline is null ? "new" : $"changed, {Compare(baseline, actual).Describe()}";
            Directory.CreateDirectory(FramesDirectory);
            File.WriteAllBytes(baselinePath, actual.Png);
            Assert.Skip($"Recorded {name}.png ({was}): {Path.GetFullPath(baselinePath)}");
        }

        if (baseline is null)
        {
            var at = Path.Combine(Save(name, actual, null), name + ".actual.png");
            Assert.Fail($"Frame '{name}' has no baseline at {Path.GetFullPath(baselinePath)}. Look at {at}, then record it: " +
                        $"set {RecordVariable}=1 and run scripts/Test.ps1 -Suite desktop -Filter GoldenTests.");
        }

        var difference = Compare(baseline, actual);
        if (difference.Pixels == 0) return;

        var folder = Save(name, actual, baseline);
        // Save draws no diff for frames of different sizes, as their pixels don't line up.
        var pictures = difference.SizeChange is null
            ? $"{name}.actual.png, {name}.expected.png, {name}.diff.png (changed pixels in magenta)"
            : $"{name}.actual.png, {name}.expected.png";
        Assert.Fail($"Frame '{name}' differs from its baseline: {difference.Describe()}. Pictures in {folder}: {pictures}. " +
                    $"If the change is intended, set {RecordVariable}=1, run scripts/Test.ps1 -Suite desktop -Filter " +
                    "GoldenTests and review the new PNG before committing it.");
    }

    // Layout twice (a second pass can follow what the first one bound), then until every poster on screen has its
    // picture or has given up on one. A decode left running would land in some frames and not in others.
    private static async Task Settle(TopLevel window)
    {
        Ui.Flush();
        window.UpdateLayout();
        Ui.Flush();
        await Ui.WaitUntil(() => PostersSettled(window), expression: "every shown poster has finished loading");
        window.UpdateLayout();
        Ui.Flush();
    }

    // The renderer redraws only the parts of the window that changed since its last frame, and a control can draw an
    // antialiased edge outside its bounds (a chevron's tip). Such a pixel keeps what an earlier state of the page drew
    // there, in some runs and not in others. A change of scale makes the next frame redraw the whole window.
    private static async Task Repaint(TopLevel window)
    {
        var scaling = window.RenderScaling;
        window.SetRenderScaling(scaling * 2);
        window.UpdateLayout();
        window.SetRenderScaling(scaling);
        await Settle(window);
    }

    private static bool PostersSettled(TopLevel window)
    {
        foreach (var root in Roots(window))
        {
            foreach (var image in root.GetVisualDescendants().OfType<PosterImage>())
            {
                if (!image.IsEffectivelyVisible || image.Suspended) continue;
                if (image.IsLoading) return false;
                if (image.DataContext is PosterItemViewModel { IsLookingForPoster: true }) return false;
            }
        }

        return true;
    }

    // The window, and the popups shown over it, which live in their own visual roots.
    private static IEnumerable<Visual> Roots(TopLevel window)
    {
        yield return window;
        foreach (var popup in window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>())
        {
            if (popup is { IsOpen: true, Child: { } child } && TopLevel.GetTopLevel(child) is { } root && root != window)
                yield return root;
        }
    }

    private static Frame Render(TopLevel window)
    {
        using var bitmap = Assert.IsAssignableFrom<WriteableBitmap>(window.CaptureRenderedFrame());
        using var locked = bitmap.Lock();
        var type = locked.Format == Avalonia.Platform.PixelFormat.Rgba8888 ? SKColorType.Rgba8888
            : locked.Format == Avalonia.Platform.PixelFormat.Bgra8888 ? SKColorType.Bgra8888
            : throw new NotSupportedException($"The frame's pixel format {locked.Format} is not one a baseline is kept in.");
        var (width, height) = (locked.Size.Width, locked.Size.Height);
        using var sk = new SKBitmap(new SKImageInfo(width, height, type, SKAlphaType.Premul));
        var row = new byte[width * 4];
        for (var y = 0; y < height; y++)
        {
            Marshal.Copy(locked.Address + y * locked.RowBytes, row, 0, row.Length);
            Marshal.Copy(row, 0, sk.GetPixels() + y * sk.RowBytes, row.Length);
        }

        using var png = sk.Encode(SKEncodedImageFormat.Png, 100);
        return Frame.FromPng(png.ToArray());
    }

    private static Frame? Baseline(string name)
    {
        var path = Path.Combine(FramesDirectory, name + ".png");
        return File.Exists(path) ? Frame.FromPng(File.ReadAllBytes(path)) : null;
    }

    private static void ClearFailure(string name)
    {
        if (!Directory.Exists(FailuresDirectory)) return;

        foreach (var suffix in new[] { ".actual.png", ".expected.png", ".diff.png" })
            File.Delete(Path.Combine(FailuresDirectory, name + suffix));
    }

    // Writes the actual frame, the baseline and their difference beside each other and returns the folder.
    private static string Save(string name, Frame actual, Frame? expected)
    {
        var folder = Path.GetFullPath(FailuresDirectory);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, name + ".actual.png"), actual.Png);
        if (expected is null) return folder;

        File.WriteAllBytes(Path.Combine(folder, name + ".expected.png"), expected.Png);
        if (expected.Width == actual.Width && expected.Height == actual.Height)
            File.WriteAllBytes(Path.Combine(folder, name + ".diff.png"), DiffPng(expected, actual));
        return folder;
    }

    // The actual frame dimmed to a quarter, with every pixel that differs in full magenta.
    private static byte[] DiffPng(Frame expected, Frame actual)
    {
        var pixels = new byte[actual.Pixels.Length];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var same = expected.Pixels.AsSpan(i, 4).SequenceEqual(actual.Pixels.AsSpan(i, 4));
            pixels[i] = same ? (byte)(actual.Pixels[i] / 4) : (byte)255;
            pixels[i + 1] = same ? (byte)(actual.Pixels[i + 1] / 4) : (byte)0;
            pixels[i + 2] = same ? (byte)(actual.Pixels[i + 2] / 4) : (byte)255;
            pixels[i + 3] = 255;
        }

        using var sk = new SKBitmap(new SKImageInfo(actual.Width, actual.Height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        Marshal.Copy(pixels, 0, sk.GetPixels(), pixels.Length);
        using var png = sk.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    // Exact: identical inputs render identical pixels here, so any difference is a change on the page.
    private static Difference Compare(Frame expected, Frame actual)
    {
        if (expected.Width != actual.Width || expected.Height != actual.Height)
            return new Difference(int.MaxValue, 0, new PixelRect(),
                $"{expected.Width}x{expected.Height} became {actual.Width}x{actual.Height}");

        int count = 0, largest = 0, left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (var i = 0; i < actual.Pixels.Length; i += 4)
        {
            var channel = 0;
            for (var c = 0; c < 4; c++) channel = Math.Max(channel, Math.Abs(expected.Pixels[i + c] - actual.Pixels[i + c]));
            if (channel == 0) continue;

            count++;
            largest = Math.Max(largest, channel);
            var (x, y) = (i / 4 % actual.Width, i / 4 / actual.Width);
            (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
        }

        return count == 0
            ? new Difference(0, 0, new PixelRect(), null)
            : new Difference(count, largest, new PixelRect(left, top, right - left + 1, bottom - top + 1), null);
    }

    private static string Locate([CallerFilePath] string thisFile = "")
    {
        // This file is <project>/Golden/Golden.cs.
        var directory = Path.GetDirectoryName(Path.GetDirectoryName(thisFile));
        if (directory is null || !File.Exists(Path.Combine(directory, "ReelCabin.Desktop.Tests.csproj")))
            throw new InvalidOperationException(
                $"The test project's source directory is not at '{directory}' " +
                "(was the test assembly built on another machine?).");
        return directory;
    }

    /// <summary>A rendered frame: its PNG and its pixels as the PNG decodes, in BGRA order.</summary>
    private sealed record Frame(byte[] Png, int Width, int Height, byte[] Pixels)
    {
        public static Frame FromPng(byte[] png)
        {
            using var decoded = SKBitmap.Decode(png);
            using var bgra = decoded.Copy(SKColorType.Bgra8888);
            var pixels = new byte[bgra.Width * bgra.Height * 4];
            for (var y = 0; y < bgra.Height; y++)
                Marshal.Copy(bgra.GetPixels() + y * bgra.RowBytes, pixels, y * bgra.Width * 4, bgra.Width * 4);
            return new Frame(png, bgra.Width, bgra.Height, pixels);
        }
    }

    private sealed record Difference(int Pixels, int Largest, PixelRect Box, string? SizeChange)
    {
        public string Describe() => SizeChange is not null
            ? $"the size changed: {SizeChange}"
            : string.Create(CultureInfo.InvariantCulture,
                $"{Pixels} pixels differ, by up to {Largest} in a channel, " +
                $"within x {Box.X}-{Box.Right - 1}, y {Box.Y}-{Box.Bottom - 1}");
    }

    /// <summary>Still motion and the en-US culture for one frame test, both put back when it ends.</summary>
    public sealed class Scene : IDisposable
    {
        private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-US");
        private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
        private readonly CultureInfo _uiCulture = CultureInfo.CurrentUICulture;
        private readonly CultureInfo? _defaultCulture = CultureInfo.DefaultThreadCurrentCulture;
        private readonly CultureInfo? _defaultUiCulture = CultureInfo.DefaultThreadCurrentUICulture;
        private readonly bool _stillMotion = StillMotion.On;

        public Scene()
        {
            // Ratings and counts are formatted for the current culture, and work posted from the thread pool reads the
            // default one. A transition or a busy bar in flight would land at a different point in each frame.
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = Culture;
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = Culture;
            StillMotion.Set(true, []);
        }

        public void Dispose()
        {
            StillMotion.Set(_stillMotion, []);
            CultureInfo.CurrentCulture = _culture;
            CultureInfo.CurrentUICulture = _uiCulture;
            CultureInfo.DefaultThreadCurrentCulture = _defaultCulture;
            CultureInfo.DefaultThreadCurrentUICulture = _defaultUiCulture;
        }
    }
}
