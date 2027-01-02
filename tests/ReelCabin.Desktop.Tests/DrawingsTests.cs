using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;
using SkiaSharp;

namespace ReelCabin.Desktop.Tests;

public class DrawingsTests
{
    [AvaloniaFact]
    public void EveryDrawing_IsThere_AndMakesAPoster()
    {
        Assert.Equal(Drawings.All.Count, Drawings.All.Select(d => d.Key).Distinct().Count());
        Assert.All(Drawings.All, drawing =>
        {
            using var stream = drawing.Open();
            using var picture = SKBitmap.Decode(stream);
            Assert.Equal(picture.Width, picture.Height);
        });

        using var poster = SKBitmap.Decode(Drawings.All[0].ToPoster());
        Assert.Equal((PosterPhoto.Width, PosterPhoto.Height), (poster.Width, poster.Height));
    }

    [AvaloniaFact]
    public async Task TheDialog_ShowsThemInSets_AndClosesOnAClick()
    {
        Drawing? chosen = null;
        var saves = false;
        var picker = new DrawingPickerViewModel("Trips", wide: false, drawing =>
        {
            chosen = drawing;
            return Task.FromResult(saves);
        });
        var dialog = new DrawingDialog(picker);
        var closed = false;
        dialog.Closed += (_, _) => closed = true;
        dialog.Show();
        Ui.Flush();
        await Ui.WaitUntil(() => dialog.GetVisualDescendants().OfType<DrawingImage>().All(i => i.Source is not null), TimeSpan.FromSeconds(20));
        Assert.Equal(Drawings.All.Count, dialog.GetVisualDescendants().OfType<DrawingImage>().Count());
        var beach = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.DataContext is DrawingChoice { Drawing.Key: "beach" });

        beach.Command!.Execute(beach.CommandParameter);
        Ui.Flush();
        Assert.True(picker.HasMessage); // it couldn't be saved, so the dialog stays
        Assert.False(closed);

        saves = true;
        beach.Command.Execute(beach.CommandParameter);
        Ui.Flush();
        Assert.Equal("beach", chosen!.Key);
        Assert.True(closed);
    }
}
