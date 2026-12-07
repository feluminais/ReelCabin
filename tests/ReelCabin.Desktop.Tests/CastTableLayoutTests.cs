using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>
/// The expanded cast table keeps a fixed max width regardless of actor or role length, wraps long names and roles onto
/// new lines, and hides episode counts when the anti-spoiler setting is off.
/// </summary>
public class CastTableLayoutTests
{
    private readonly ActivityHub _hub = new();
    private readonly FakeLibrary _library = new();
    private readonly Titles _t;

    public CastTableLayoutTests()
    {
        _hub.SetOnline(true);
        _hub.SetKeyState(KeyState.Ok);
        _t = new Titles(_library, _hub);
    }

    private static void Settle(Window window)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < 3; i++) Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private async Task<(ScrollViewer CastBox, Window Window, ReelCabin.Desktop.ViewModels.TitleViewModel Page)> ShowCastWindow(
        bool showEpisodes = true)
    {
        var cast = new List<CastMember>
        {
            new(1, "Al Pacino", "Short", 90),
            new(2, "Bartholomew Maximilian Fitzwilliam-Worthington III", "Chief Executive Administrative Officer of the Municipal Committee", 85),
            new(3, "Rhea Seehorn", "Kim Wexler", 63),
            new(4, "Jonathan Banks", "Mike Ehrmantraut", 63),
            new(5, "Patrick Fabian", "Howard Hamlin", 57),
            new(6, "Michael Mando", "Nacho Varga", 55),
            new(7, "Giancarlo Esposito", "Gus Fring", 54),
            new(8, "Tony Dalton", "Lalo Salamanca", 27),
            new(9, "Michael McKean", "Chuck McGill", 34),
            new(10, "Kerry Condon", "Stacey Ehrmantraut", 18),
        };
        _library.Details[1] = FakeLibrary.Show(1, "Better Call Saul") with { TmdbId = null };
        _library.Next[1] = 10;
        var page = _t.Page(1);
        await page.RefreshAsync();
        var window = new Window { Width = 1100, Height = 700, Content = new TitleView { DataContext = page } };
        window.Show();
        Settle(window);

        page.Facts.ShowEpisodes = showEpisodes;
        page.Facts.ShowFacts(60059, TitleKind.Show, new TitleFacts(["Crime", "Drama"], [new PersonRef(1, "Bob Odenkirk")], []));
        page.Facts.ShowCast(60059, TitleKind.Show, cast);
        page.Facts.ToggleCommand.Execute(null);
        Settle(window);

        var castBox = window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "CastBox");
        return (castBox, window, page);
    }

    [AvaloniaFact]
    public async Task CastTable_DoesNotResize_AndWrapsLongNamesAndRoles()
    {
        var (castBox, window, page) = await ShowCastWindow();
        try
        {
            var initialWidth = castBox.Bounds.Width;
            Assert.Equal(640, initialWidth, 1.0);

            var shot = Environment.GetEnvironmentVariable("REELCABIN_CAST_SHOT");
            if (shot is not null)
            {
                using var frame = Assert.IsAssignableFrom<Bitmap>(window.CaptureRenderedFrame());
                frame.Save(shot, PngBitmapEncoderOptions.Default);
            }

            var rows = castBox.GetVisualDescendants().OfType<Grid>()
                .Where(g => g.DataContext is ReelCabin.Desktop.ViewModels.FactLink)
                .ToList();
            Assert.True(rows.Count >= 2,
                $"Expected >=2 rows, got {rows.Count}. CastBox={castBox.Bounds}, FullCast={page.Facts.FullCast.Count}, Descendants={castBox.GetVisualDescendants().Count()}");

            var shortRow = rows.First(r => ((ReelCabin.Desktop.ViewModels.FactLink)r.DataContext!).Name == "Al Pacino");
            var longRow = rows.First(r => ((ReelCabin.Desktop.ViewModels.FactLink)r.DataContext!).Name.StartsWith("Bartholomew", StringComparison.Ordinal));
            Assert.True(longRow.Bounds.Height > shortRow.Bounds.Height,
                $"Expected wrapped row ({longRow.Bounds.Height}) to be taller than single-line row ({shortRow.Bounds.Height}).");

            var longNameButton = longRow.GetVisualDescendants().OfType<Button>().Single();
            Assert.True(longNameButton.Bounds.Width <= 200.5,
                $"Expected actor name button width ({longNameButton.Bounds.Width}) to stay within the 200px column.");

            // Filtering to a short name must not shrink the table.
            page.Facts.CastFilter = "Al Pacino";
            Settle(window);
            Assert.Equal(initialWidth, castBox.Bounds.Width, 1.0);

            // Filtering to a long name must not widen the table.
            page.Facts.CastFilter = "Bartholomew";
            Settle(window);
            Assert.Equal(initialWidth, castBox.Bounds.Width, 1.0);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CastTable_HidesEpisodeCounts_WhenAntiSpoilerSettingIsOff()
    {
        var (castBox, window, _) = await ShowCastWindow(showEpisodes: false);
        try
        {
            var episodeTexts = castBox.GetVisualDescendants().OfType<TextBlock>()
                .Where(t => Grid.GetColumn(t) == 2 && t.DataContext is ReelCabin.Desktop.ViewModels.FactLink)
                .ToList();
            Assert.NotEmpty(episodeTexts);
            Assert.All(episodeTexts, t => Assert.False(t.IsVisible));
        }
        finally
        {
            window.Close();
        }
    }
}
