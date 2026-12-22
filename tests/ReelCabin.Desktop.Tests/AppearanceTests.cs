using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Controls;

namespace ReelCabin.Desktop.Tests;

public class AppearanceTests
{
    private static readonly ThemeVariant[] Every = [ThemeVariant.Light, ThemeVariant.Dark, .. Appearance.Named];

    [Fact]
    public void Resolve_GivesEachNamedTheme_AndDefaultForAnythingElse()
    {
        foreach (var variant in Appearance.Named) Assert.Same(variant, Appearance.Resolve((string)variant.Key));
        Assert.Same(ThemeVariant.Light, Appearance.Resolve(Appearance.LightId));
        Assert.Same(ThemeVariant.Dark, Appearance.Resolve(Appearance.DarkId));
        Assert.Equal(ThemeVariant.Default, Appearance.Resolve(Appearance.DefaultId));
        Assert.Equal(ThemeVariant.Default, Appearance.Resolve("unknown"));
        Assert.Equal(ThemeVariant.Default, Appearance.Resolve(null));
    }

    // A role added to Dark and forgotten in a named theme would fall back to Dark's colour there.
    [AvaloniaFact]
    public void EveryNamedTheme_DefinesEveryKeyThatDarkDoes()
    {
        var themes = Application.Current!.Resources.ThemeDictionaries;
        var dark = Keys(themes[ThemeVariant.Dark]);
        foreach (var variant in Appearance.Named)
            Assert.Empty(dark.Except(Keys(themes[variant])));
    }

    [AvaloniaTheory]
    [InlineData("SystemControlForegroundBaseHighBrush", "PageBrush")]
    [InlineData("SystemControlForegroundBaseHighBrush", "PanelBrush")]
    [InlineData("SystemControlForegroundBaseHighBrush", "MenuSurfaceBrush")]
    [InlineData("SystemControlForegroundBaseHighBrush", "SelectedNavBrush")]
    [InlineData("MutedTextBrush", "PageBrush")]
    [InlineData("MutedTextBrush", "PanelBrush")]
    [InlineData("MutedTextBrush", "MenuSurfaceBrush")]
    [InlineData("MutedTextBrush", "SelectedNavBrush")]
    [InlineData("ErrorTextBrush", "PanelBrush")]
    [InlineData("ErrorTextBrush", "SelectedNavBrush")] // a hovered "danger" menu item
    [InlineData("WarningTextBrush", "PanelBrush")]
    [InlineData("WarningTextBrush", "WarningSurfaceBrush")]
    [InlineData("LinkTextBrush", "PanelBrush")]
    [InlineData("OnAccentBrush", "AccentBrush")]
    [InlineData("SelectedTextBrush", "TextControlSelectionHighlightColor")]
    [InlineData("AccentButtonForeground", "AccentButtonBackground")]
    [InlineData("AccentButtonForegroundPointerOver", "AccentButtonBackgroundPointerOver")]
    public void TextRoles_ReadAt45To1_OnEveryTheme(string text, string surface)
    {
        foreach (var variant in Every)
        {
            var ratio = Contrast(Colour(text, variant), Colour(surface, variant));
            Assert.True(ratio >= 4.5, $"{variant.Key}: {text} on {surface} is {ratio:0.00}:1");
        }
    }

    [Fact]
    public void RatingCells_ReadAt45To1_AtEveryTenth()
    {
        foreach (var rating in Enumerable.Range(0, 101).Select(i => i / 10.0))
        {
            var ratio = Contrast(RatingColors.DarkText(rating) ? Colors.Black : Colors.White, RatingColors.At(rating));
            Assert.True(ratio >= 4.5, $"{rating:0.0} is {ratio:0.00}:1");
        }
    }

    // The title page's Play button: its resting wash, then the fill that slides in over it (TitleView.axaml).
    [AvaloniaTheory]
    [InlineData(0.34)] // hovered
    [InlineData(0.46)] // pressed
    public void PlayLabel_ReadsAt45To1_OverItsFill_OnEveryTheme(double opacity)
    {
        foreach (var variant in Every)
        {
            var rest = Over(Colour("PageBrush", variant), Colour("AccentBrush", variant), 0.11);
            var ratio = Contrast(Colour("AccentTextBrush", variant), Over(rest, Colour("PlayFillBrush", variant), opacity));
            Assert.True(ratio >= 4.5, $"{variant.Key}: the Play label is {ratio:0.00}:1");
        }

        static Color Over(Color below, Color above, double opacity) => Color.FromRgb(
            Mix(below.R, above.R, opacity), Mix(below.G, above.G, opacity), Mix(below.B, above.B, opacity));

        static byte Mix(byte from, byte to, double t) => (byte)Math.Round(from + (to - from) * t);
    }

    [AvaloniaFact]
    public void RowEdgeButton_DoesNotShrinkWhenPressed()
    {
        var button = new Button();
        button.Classes.Add("rowEdge");
        button.Classes.Add("previous");
        button.Classes.Add("shown");
        var window = new Window { Width = 200, Height = 200, Content = button };
        window.Show();
        try
        {
            ((IPseudoClasses)button.Classes).Add(":pressed");
            window.UpdateLayout();
            Assert.Equal(Matrix.Identity, button.RenderTransform?.Value ?? Matrix.Identity);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void RowEdgeButton_AtEnd_DimsTheChevronAndSkipsHoverAccent()
    {
        var icon = new Avalonia.Controls.Shapes.Path();
        icon.Classes.Add("icon");
        var button = new Button { Content = icon };
        button.Classes.Add("rowEdge");
        button.Classes.Add("next");
        button.Classes.Add("shown");
        var window = new Window { Width = 200, Height = 200, Content = button };
        window.Show();
        try
        {
            ((IPseudoClasses)button.Classes).Add(":pointerover");
            window.UpdateLayout();
            Assert.Equal(1.0, icon.Opacity);
            Assert.Equal(Colour("AccentTextBrush", window.ActualThemeVariant), ((ISolidColorBrush)icon.Stroke!).Color);

            button.Classes.Add("atEnd");
            window.UpdateLayout();
            Assert.Equal(0.5, icon.Opacity);
            Assert.Equal(Colour("MutedTextBrush", window.ActualThemeVariant), ((ISolidColorBrush)icon.Stroke!).Color);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void FocusedTextBox_KeepsBottomHairline()
    {
        var box = new TextBox { Width = 200, PlaceholderText = "Search title" };
        var window = new Window { Width = 260, Height = 80, Content = box };
        window.Show();
        try
        {
            box.Focus();
            window.UpdateLayout();
            var border = box.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_BorderElement");
            Assert.Equal(new Thickness(0, 0, 0, 1), border.BorderThickness);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SearchField_UsesTheQuietOutlineUntilFocused()
    {
        var box = new TextBox { Classes = { "searchField" }, PlaceholderText = "Search title" };
        var window = new Window { Content = box, RequestedThemeVariant = ThemeVariant.Dark };
        window.Show();
        try
        {
            window.UpdateLayout();
            var border = box.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_BorderElement");
            Assert.Equal(Colour("DividerBrush", ThemeVariant.Dark), ((ISolidColorBrush)border.BorderBrush!).Color);
            box.Focus();
            window.UpdateLayout();
            Assert.Equal(Colour("TextControlBorderBrushFocused", ThemeVariant.Dark), ((ISolidColorBrush)border.BorderBrush!).Color);
            Assert.Equal(new Thickness(1), border.BorderThickness);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(RatingSource.Imdb, false, "IMDb")]
    [InlineData(RatingSource.Tmdb, false, "TMDB")]
    [InlineData(RatingSource.Imdb, true, "IMDb")]
    [InlineData(RatingSource.Tmdb, true, "TMDB")]
    public void SourcePill_UsesOutlineOrOfficialColorsWithoutTmdbPill_OnEveryTheme(RatingSource source, bool colored, string expectedName)
    {
        foreach (var variant in Every)
        {
            var pill = SourcePill.For(source, colored);
            var window = new Window { Content = pill, RequestedThemeVariant = variant };
            window.Show();
            try
            {
                window.UpdateLayout();
                Assert.Equal(expectedName, AutomationProperties.GetName(pill));
                var paths = pill.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().ToList();
                var mark = Assert.Single(paths);
                Assert.DoesNotContain(pill.GetVisualDescendants().OfType<Border>(), b => b != pill); // no trailing dot/pill on TMDB

                if (colored)
                {
                    var expectedBg = source == RatingSource.Imdb ? Color.Parse("#F5C518") : Color.Parse("#0D253F");
                    Assert.Equal(expectedBg, ((ISolidColorBrush)pill.Background!).Color);
                    Assert.Equal(new Thickness(0), pill.BorderThickness);
                    Assert.Null(mark.Stroke);
                }
                else
                {
                    Assert.Equal(Colors.Transparent, ((ISolidColorBrush)pill.Background!).Color);
                    Assert.Equal(new Thickness(1), pill.BorderThickness);
                    Assert.Equal(Colour("ButtonBorderBrush", variant), ((ISolidColorBrush)pill.BorderBrush!).Color);
                    Assert.Null(mark.Stroke);
                    Assert.Equal(Colour("MutedTextBrush", variant), ((ISolidColorBrush)mark.Fill!).Color);
                }
            }
            finally
            {
                window.Close();
            }
        }
    }

    private static HashSet<object> Keys(IThemeVariantProvider theme) => ((IResourceDictionary)theme).Keys.ToHashSet();

    private static Color Colour(string key, ThemeVariant variant)
    {
        Assert.True(Application.Current!.TryGetResource(key, variant, out var found), $"{variant.Key}: no {key}");
        return ((ISolidColorBrush)found!).Color;
    }

    private static double Contrast(Color a, Color b)
    {
        static double Channel(byte c)
        {
            var v = c / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);

        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
