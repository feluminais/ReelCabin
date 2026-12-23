using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;

namespace ReelCabin.Desktop.Tests.Support;

/// <summary>Saves what a test drew, to look at: into the folder REELCABIN_SHOTS names, and nowhere without it.</summary>
internal static class Frames
{
    public static void Save(TopLevel window, string name)
    {
        if (Environment.GetEnvironmentVariable("REELCABIN_SHOTS") is not { Length: > 0 } folder) return;

        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("The window drew no frame.");
        frame.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
    }
}
