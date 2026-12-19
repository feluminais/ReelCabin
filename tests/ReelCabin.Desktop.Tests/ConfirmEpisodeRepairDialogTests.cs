using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ReelCabin.Core.Library;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Desktop.Sizing;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

public sealed class ConfirmEpisodeRepairDialogTests
{
    private const string Folder = @"Attack on Titan (2013-2023) BDRip 1080p [Ukr, Jap] [Hurtom]\Season 04 (2020-2023) Part 3 [Ukr, Jap]\";

    private static EpisodeRepair Row(int fileId, string name, RepairKind kind, string current, string proposed, string reason) =>
        new(fileId, Folder + name, kind == RepairKind.Correction ? "auto" : "user", current, [new EpisodeNumber(0, 36)], proposed, null, kind, reason)
        {
            Seen = new CurrentMatch(1, "auto", 1.0, "matched", [], null),
        };

    private static EpisodeRepairProposal Proposal() => new(1069, "Attack on Titan",
        [
            Row(1, "Attack.on.Titan.S04E29.The.Final.Chapters.Special.1.mkv", RepairKind.Correction, "No episode",
                "S00E36 \u00b7 The Final Chapters Special 1", "Numbered past the season's end, and listed in one of the show's episode groups"),
            Row(2, "Attack.on.Titan.S04E30.The.Final.Chapters.Special.2.mkv", RepairKind.Override, "S04E28 \u00b7 The Dawn of Humanity",
                "S00E37 \u00b7 The Final Chapters Special 2", "Numbered past the season's end, and listed in one of the show's episode groups"),
            Row(3, @"OVA-3\Attack on Titan - Lost Girls 01.mkv", RepairKind.Move, "Attack on Titan: Lost Girls (2017)",
                "S00E17 \u00b7 Lost in the Cruel World", "Its place among the OVA folders"),
        ],
        [new EpisodeRepairSkipped(4, Folder + "Attack.on.Titan.S04E31.mkv", "TMDB has no S04E31")],
        75);

    [AvaloniaTheory]
    [InlineData(100)]
    [InlineData(150)]
    public void TheDialog_FitsItsRows_AndTicksOnlyTheAutomaticCorrection(int uiSize)
    {
        var model = new ConfirmEpisodeRepairViewModel(Proposal());
        var dialog = new ConfirmEpisodeRepairDialog(model);
        UiSizes.For(new AppSettings { UiSizePercent = uiSize }, 1920, animations: false).Apply(dialog.Resources, 1);
        dialog.Show();
        try
        {
            Ui.Flush();
            var root = dialog.GetVisualDescendants().OfType<DockPanel>().First();
            Assert.Empty(Overflow.In(root));
            var apply = dialog.FindControl<Button>("ApplyButton")!;
            Assert.Equal("Fix 1 file", apply.Content);
            Assert.True(apply.IsEffectivelyVisible);

            model.Changes[2].Include = true;
            Ui.Flush();
            Assert.Equal("Fix 2 files", apply.Content);
            Assert.Equal(1, model.TickedOverrides);
            Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "No change needed for 75 other files.");

            if (Environment.GetEnvironmentVariable("REELCABIN_FRAMES") is { } frames)
            {
                using var frame = Assert.IsAssignableFrom<Bitmap>(dialog.CaptureRenderedFrame());
                frame.Save(Path.Combine(frames, $"check-episodes-{uiSize}.png"), PngBitmapEncoderOptions.Default);
            }
        }
        finally
        {
            dialog.Close();
        }
    }
}
