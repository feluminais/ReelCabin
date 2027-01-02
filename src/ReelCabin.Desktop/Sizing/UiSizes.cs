using Avalonia;
using Avalonia.Controls;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Controls;

namespace ReelCabin.Desktop.Sizing;

/// <summary>
/// The sizes the views are drawn at: one record worked out from the Display settings and the main window's width, then
/// written into the app's resources (<see cref="Apply"/>) under the keys the views read with DynamicResource. App.axaml
/// holds the same keys at their default values, for the designer and the headless tests.
/// </summary>
public sealed record UiSizes(
    double TextScale, double PosterWidth, double PosterGap, double SidebarWidth, double PageGutter, double TitlePosterWidth,
    bool ScrollText = true, bool Motion = true, bool LightPosters = false, bool SmoothScrolling = true, bool ShowVoteCounts = false,
    bool ShowSeriesEpisodeCounts = false)
{
    /// <summary>Window widths, in device-independent pixels, at which the layout steps up once more.</summary>
    public static readonly IReadOnlyList<double> StepWidths = [1400, 1700, 2200, 3000];

    /// <summary>The UI size choices on the Settings page, in percent.</summary>
    public static readonly IReadOnlyList<int> UiSizeChoices = [90, 100, 115, 130, 150];

    public const int MinPosterSizePercent = 75;
    public const int MaxPosterSizePercent = 135;

    public static int EffectivePosterSizePercent(AppSettings settings) =>
        Math.Clamp(settings.PosterSizePercent ?? 100, MinPosterSizePercent, MaxPosterSizePercent);

    // Each step makes text 12% and posters 15% larger: posters carry a wide window, text only has to stay readable
    // from further away.
    private const double TextPerStep = 0.12;
    private const double PosterPerStep = 0.15;

    private const double PageTitleSize = 22;

    // The widest the ratings of a card get at 100%, two of 10.0 with their source tags, in each layout, and the widest
    // vote count beside one ("(999.9K)").
    private static readonly (RatingLayout Layout, double Width, int Counts)[] RatingLayouts =
    [
        (RatingLayout.Line, 170, 2),
        (RatingLayout.CompactLine, 130, 2),
        (RatingLayout.Stacked, 95, 1),
        (RatingLayout.CompactStacked, 70, 1),
    ];

    private const double VoteCountWidth = 52;

    // Font sizes at 100%, by resource key.
    private static readonly (string Key, double Size)[] Fonts =
    [
        ("SmallBadgeSize", 9), // the source tags of ratings on a narrow card
        ("CaptionFontSize", 11),
        ("SmallFontSize", 12),
        ("MetaFontSize", 13),
        ("BodyFontSize", 14),
        ("ControlContentThemeFontSize", 14), // Fluent's own key for text in buttons, boxes and lists
        ("RowTitleFontSize", 17),
        ("DialogTitleFontSize", 18),
        ("EmptyTitleFontSize", 20),
        ("PageTitleFontSize", PageTitleSize),
    ];

    public double PageTitleFontSize => FontSize(PageTitleSize);

    public double PosterHeight => PosterWidth * 1.5;

    public double TitlePosterHeight => TitlePosterWidth * 1.5;

    /// <summary>A tile for videos that are no movies or shows: wide like the videos, in sixteenths so its height is whole.</summary>
    public double WideTileWidth => Math.Round(PosterWidth * 1.45 / 16) * 16;

    public double WideTileHeight => WideTileWidth / 16 * 9;

    /// <summary>The picture, then the name and the line under it, and the space before the next row.</summary>
    public double WideTileCellHeight => Math.Ceiling(WideTileHeight + 64 * TextScale);

    /// <summary>The first layout in which two ratings fit a card, and whether their vote counts fit with them.</summary>
    public (RatingLayout Layout, bool Votes) CardRatings
    {
        get
        {
            foreach (var votes in ShowVoteCounts ? [true, false] : (bool[])[false])
            {
                foreach (var (layout, width, counts) in RatingLayouts)
                {
                    if ((width + (votes ? counts * VoteCountWidth : 0)) * TextScale <= PosterWidth) return (layout, votes);
                }
            }

            return (RatingLayout.CompactStacked, false);
        }
    }

    /// <summary>
    /// The poster, then the name, subtitle and rating lines under it and the 12 px under the card. Stacked ratings take
    /// a fourth line.
    /// </summary>
    public double PosterCellHeight =>
        Math.Ceiling(PosterHeight + (CardRatings.Layout is RatingLayout.Stacked or RatingLayout.CompactStacked ? 106 : 86) * TextScale);

    /// <summary>
    /// Home's Continue watching shelf: poster, name and rating lines without a subtitle line or grid-row bottom margin.
    /// </summary>
    public double ContinueShelfHeight =>
        Math.Ceiling(PosterHeight + (CardRatings.Layout is RatingLayout.Stacked or RatingLayout.CompactStacked ? 76 : 52) * TextScale);

    /// <summary>
    /// Home's Recently added shelf: poster, name, rating and subtitle lines without the grid-row bottom margin.
    /// </summary>
    public double RecentShelfHeight =>
        Math.Ceiling(PosterHeight + (CardRatings.Layout is RatingLayout.Stacked or RatingLayout.CompactStacked ? 98 : 74) * TextScale);

    /// <summary>
    /// How much taller than at 100% the rows of a title page's list are, so their text fits. In eighths, which keep
    /// every size made from it a whole pixel.
    /// </summary>
    public double EpisodeRowScale => Math.Max(1, Math.Ceiling(TextScale * 8 - 0.01) / 8);

    /// <summary>How many steps a window of <paramref name="width"/> takes; 0 when growing is off.</summary>
    public static int StepFor(double width, bool growWithWindow) =>
        growWithWindow ? StepWidths.Count(w => width >= w) : 0;

    /// <param name="animations">Windows' animation effects are on. Without them nothing moves.</param>
    public static UiSizes For(AppSettings settings, double windowWidth, bool animations = true)
    {
        var motion = animations && !settings.LowSpec.NoMotion;
        var step = StepFor(windowWidth, settings.GrowWithWindow);
        var text = Math.Clamp(settings.UiSizePercent, 50, 300) / 100.0 * (1 + TextPerStep * step);
        var poster = (1 + PosterPerStep * step) * (EffectivePosterSizePercent(settings) / 100.0);

        return new UiSizes(
            TextScale: text,
            PosterWidth: Even(176 * poster),
            PosterGap: Math.Round(16 * (1 + PosterPerStep * step)),
            SidebarWidth: Math.Round(220 * text),
            PageGutter: 32 + 8 * step,
            TitlePosterWidth: Even(220 * (1 + PosterPerStep * step)),
            ScrollText: settings.ScrollLongText && motion,
            Motion: motion,
            LightPosters: settings.LowSpec.Light,
            SmoothScrolling: animations && !settings.LowSpec.NoSmoothScrolling,
            ShowVoteCounts: settings.Ratings.ShowVoteCounts,
            ShowSeriesEpisodeCounts: settings.ShowSeriesEpisodeCounts);
    }

    /// <summary>
    /// Writes every size into <paramref name="resources"/>. <paramref name="renderScaling"/> is the window's display
    /// scaling: posters are decoded at the pixel width they are drawn at, never narrower, unless they are
    /// <see cref="LightPosters"/>, which are decoded at their width before scaling.
    /// </summary>
    public void Apply(IResourceDictionary resources, double renderScaling)
    {
        if (LightPosters) renderScaling = 1;

        foreach (var (key, size) in Fonts) resources[key] = FontSize(size);

        resources["PosterWidth"] = PosterWidth;
        resources["PosterHeight"] = PosterHeight;
        resources["PosterDecodeWidth"] = DecodeWidth(PosterWidth, renderScaling);
        resources["PosterGap"] = PosterGap;
        resources["PosterCellHeight"] = PosterCellHeight;
        resources["WideTileWidth"] = WideTileWidth;
        resources["WideTileHeight"] = WideTileHeight;
        resources["WideTileDecodeWidth"] = DecodeWidth(WideTileWidth, renderScaling);
        resources["WideTileCellHeight"] = WideTileCellHeight;
        resources["ContinueShelfHeight"] = ContinueShelfHeight;
        resources["RecentShelfHeight"] = RecentShelfHeight;
        resources["CardRatingLayout"] = CardRatings.Layout;
        resources["CardVotesFit"] = CardRatings.Votes || !ShowVoteCounts;
        resources["ScrollLongText"] = ScrollText;
        resources["SmoothScrolling"] = SmoothScrolling;
        resources["ShowSeriesEpisodeCounts"] = ShowSeriesEpisodeCounts;
        resources["TitlePosterWidth"] = TitlePosterWidth;
        resources["TitlePosterHeight"] = TitlePosterHeight;
        resources["TitlePosterDecodeWidth"] = DecodeWidth(TitlePosterWidth, renderScaling);
        resources["SidebarWidth"] = SidebarWidth;
        resources["EpisodeRowScale"] = EpisodeRowScale;
        resources["EpisodeRowHeight"] = 96 * EpisodeRowScale;
        resources["FileRowHeight"] = 56 * EpisodeRowScale;
        resources["FilesHeaderHeight"] = 48 * EpisodeRowScale;
        resources["EpisodeLabelWidth"] = 56 * EpisodeRowScale;
        resources["EpisodeFrameWidth"] = 128 * EpisodeRowScale;
        resources["EpisodeFrameHeight"] = 72 * EpisodeRowScale;
        resources["EpisodeFactsWidth"] = 160 * EpisodeRowScale;
        resources["EpisodePlayWidth"] = 80 * EpisodeRowScale;
        resources["EpisodeRateWidth"] = 64 * EpisodeRowScale;
        resources["UiScale"] = TextScale;
        var icon = Math.Round(20 * TextScale);
        resources["IconSize"] = icon;
        resources["CheckBoxMinHeight"] = Math.Max(32, icon + 4); // Fluent's own key
        resources["NavItemHeight"] = Math.Round(36 * TextScale);
        // The widest a column of settings or prose gets, so lines stay the same length in characters as text grows.
        resources["ReadingWidth"] = Math.Round(640 * TextScale);
        resources["SettingsWidth"] = Math.Round(760 * TextScale);
        resources["ContentWidth"] = Math.Round(960 * TextScale);
        resources["TitlePageWidth"] = Math.Round(1160 * TextScale);
        resources["SharingWideWidth"] = Math.Round(1180 * TextScale);
        resources["FilterPanelWidth"] = Math.Round(340 * TextScale);
        resources["FilterPanelMaxHeight"] = Math.Round(640 * TextScale);
        resources["FlyoutMaxWidth"] = Math.Round(456 * TextScale);
        resources["SearchPillMaxWidth"] = Math.Min(520, Math.Round(420 * TextScale));
        // The same for the size the guide opens at, and its sidebar.
        resources["GuideWidth"] = Math.Round(780 * TextScale);
        resources["GuideHeight"] = Math.Round(590 * TextScale);
        resources["GuideSidebarWidth"] = Math.Round(190 * TextScale);
        // The title strip stays 40 px (the window buttons are drawn for it), so the search pill stops short of it.
        resources["SearchPillHeight"] = Math.Min(34, Math.Round(28 * TextScale));
        resources["PageMargin"] = new Thickness(PageGutter, 12, PageGutter, 0);
        // A page's scroller reaches back across the right gutter, to the window's edge, and pads its content by it. On the
        // left it reaches back a few pixels, so a hover or focus ring around a control at the page's left edge is not cut.
        resources["PageScrollerMargin"] = new Thickness(-RingRoom, 0, -PageGutter, 0);
        resources["PageScrollerPadding"] = new Thickness(RingRoom, 0, PageGutter, 0);
    }

    /// <summary>How far a ring drawn around a control may reach past its edge and still show.</summary>
    public const double RingRoom = 6;

    private double FontSize(double size) => Math.Round(size * TextScale * 2) / 2;

    private static double Even(double value) => Math.Round(value / 2) * 2;

    // Rounded up to 40 px, so a small change in size reuses the decoded pictures already in the cache.
    private static int DecodeWidth(double width, double renderScaling) =>
        (int)(Math.Ceiling(width * Math.Max(1, renderScaling) / 40) * 40);
}
