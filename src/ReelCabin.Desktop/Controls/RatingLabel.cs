using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// A rating as the app shows it: an outlined star, the value with one decimal, and a small outlined tag naming the
/// source it came from. Hidden while <see cref="Value"/> is null. The star and the number take the text colour around it.
/// </summary>
public sealed class RatingLabel : StackPanel
{
    public static readonly StyledProperty<double?> ValueProperty = AvaloniaProperty.Register<RatingLabel, double?>(nameof(Value));

    public static readonly StyledProperty<RatingSource?> SourceProperty = AvaloniaProperty.Register<RatingLabel, RatingSource?>(nameof(Source));

    public static readonly StyledProperty<bool> ColoredSourceProperty = AvaloniaProperty.Register<RatingLabel, bool>(nameof(ColoredSource));

    /// <summary>Off where the star would repeat, as in the second rating of a pair.</summary>
    public static readonly StyledProperty<bool> ShowStarProperty = AvaloniaProperty.Register<RatingLabel, bool>(nameof(ShowStar), true);

    /// <summary>Draws the source's tag smaller, for a narrow card.</summary>
    public static readonly StyledProperty<bool> SmallSourceProperty = AvaloniaProperty.Register<RatingLabel, bool>(nameof(SmallSource));

    public static readonly StyledProperty<bool> IsEditedProperty = AvaloniaProperty.Register<RatingLabel, bool>(nameof(IsEdited));

    public static readonly StyledProperty<bool> AlignInRowsProperty = AvaloniaProperty.Register<RatingLabel, bool>(nameof(AlignInRows));

    public static readonly StyledProperty<int> VotesProperty = AvaloniaProperty.Register<RatingLabel, int>(nameof(Votes));

    public static Geometry Pencil { get; } = Geometry.Parse("M1.3,8.7 L2.0,5.9 7.3,0.7 9.3,2.7 4.1,8.0 Z M6.1,1.9 L8.1,3.9");
    private const double EditMarkSize = 12;
    private static readonly FontFeatureCollection TabularDigits = FontFeatureCollection.Parse("tnum");

    /// <summary>A five-pointed star in a 24 by 24 box.</summary>
    public static readonly Geometry Star = Geometry.Parse(
        "M12,2.5 L14.9,8.4 L21.4,9.3 L16.7,13.9 L17.8,20.4 L12,17.3 L6.2,20.4 L7.3,13.9 L2.6,9.3 L9.1,8.4 Z");

    private Avalonia.Controls.Shapes.Path? _star;
    private TextBlock? _valueText;

    static RatingLabel()
    {
        ValueProperty.Changed.AddClassHandler<RatingLabel>((label, _) => label.Rebuild());
        SourceProperty.Changed.AddClassHandler<RatingLabel>((label, _) => label.Rebuild());
        ColoredSourceProperty.Changed.AddClassHandler<RatingLabel>((label, _) => label.Rebuild());
        ShowStarProperty.Changed.AddClassHandler<RatingLabel>((label, _) => label.Rebuild());
        SmallSourceProperty.Changed.AddClassHandler<RatingLabel>((label, _) => label.Rebuild());
        IsEditedProperty.Changed.AddClassHandler<RatingLabel>((label, _) => label.Rebuild());
        AlignInRowsProperty.Changed.AddClassHandler<RatingLabel>((label, _) => label.Rebuild());
        VotesProperty.Changed.AddClassHandler<RatingLabel>((label, _) => label.Rebuild());
    }

    public RatingLabel()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 4;
        VerticalAlignment = VerticalAlignment.Center;
        Rebuild();
    }

    public double? Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public RatingSource? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public bool ColoredSource
    {
        get => GetValue(ColoredSourceProperty);
        set => SetValue(ColoredSourceProperty, value);
    }

    public bool ShowStar
    {
        get => GetValue(ShowStarProperty);
        set => SetValue(ShowStarProperty, value);
    }

    public bool SmallSource
    {
        get => GetValue(SmallSourceProperty);
        set => SetValue(SmallSourceProperty, value);
    }

    public bool IsEdited
    {
        get => GetValue(IsEditedProperty);
        set => SetValue(IsEditedProperty, value);
    }

    /// <summary>Reserve room for a two-digit score and an edit mark in lists sharing a rating column.</summary>
    public bool AlignInRows
    {
        get => GetValue(AlignInRowsProperty);
        set => SetValue(AlignInRowsProperty, value);
    }

    public int Votes
    {
        get => GetValue(VotesProperty);
        set => SetValue(VotesProperty, value);
    }

    /// <summary>"8.4", the way the label shows a value.</summary>
    public static string Format(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);

    public static string FormatVotes(int votes) => votes switch
    {
        >= 1_000_000 => string.Create(CultureInfo.CurrentCulture, $"({votes / 1_000_000.0:0.#}M)"),
        >= 1_000 => string.Create(CultureInfo.CurrentCulture, $"({votes / 1_000.0:0.#}K)"),
        _ => string.Create(CultureInfo.CurrentCulture, $"({votes:N0})"),
    };

    private void Rebuild()
    {
        Children.Clear();
        _star = null;
        _valueText = null;
        IsVisible = Value is not null;
        if (Value is not { } value) return;

        if (ShowStar)
        {
            _star = new Avalonia.Controls.Shapes.Path
            {
                Data = Star,
                Stretch = Stretch.Uniform,
                StrokeThickness = 1.6,
                StrokeJoin = PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Center,
            };
            FitStar();
            Children.Add(_star);
        }

        _valueText = new TextBlock { Text = Format(value), VerticalAlignment = VerticalAlignment.Center };
        if (AlignInRows)
        {
            _valueText.FontFeatures = TabularDigits;
            _valueText.TextAlignment = TextAlignment.Right;
            FitValue();
        }

        Children.Add(_valueText);
        if (Source is { } source) Children.Add(SourcePill.For(source, ColoredSource, SmallSource));
        if (IsEdited)
        {
            var pencil = new Avalonia.Controls.Shapes.Path
            {
                Data = Pencil,
                Width = EditMarkSize,
                Height = EditMarkSize,
                Stretch = Stretch.Uniform,
                StrokeThickness = 1,
                StrokeJoin = PenLineJoin.Round,
                VerticalAlignment = VerticalAlignment.Center,
                [!Avalonia.Controls.Shapes.Path.StrokeProperty] = new DynamicResourceExtension("MutedTextBrush"),
            };
            ToolTip.SetTip(pencil, "Edited rating");
            Children.Add(pencil);
        }
        else if (AlignInRows)
            Children.Add(new Border { Width = EditMarkSize, IsHitTestVisible = false });

        if (Votes > 0)
        {
            var count = new TextBlock { Text = FormatVotes(Votes), VerticalAlignment = VerticalAlignment.Center };
            count[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("MutedTextBrush");
            count[!TextBlock.FontSizeProperty] = new DynamicResourceExtension("CaptionFontSize");
            var description = Votes == 1 ? "1 vote" : string.Create(CultureInfo.CurrentCulture, $"{Votes:N0} votes");
            AutomationProperties.SetName(count, description);
            ToolTip.SetTip(count, description);
            Children.Add(count);
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextElement.ForegroundProperty || change.Property == TextElement.FontSizeProperty) FitStar();
        if (change.Property == TextElement.FontSizeProperty || change.Property == TextElement.FontFamilyProperty
            || change.Property == TextElement.FontWeightProperty || change.Property == TextElement.FontStyleProperty
            || change.Property == TextElement.FontStretchProperty) FitValue();
    }

    private void FitValue()
    {
        if (!AlignInRows || _valueText is not { } text) return;

        var typeface = new Typeface(GetValue(TextElement.FontFamilyProperty), GetValue(TextElement.FontStyleProperty),
            GetValue(TextElement.FontWeightProperty), GetValue(TextElement.FontStretchProperty));
        var widest = new FormattedText("10.0", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface,
            GetValue(TextElement.FontSizeProperty), Brushes.Transparent);
        widest.SetFontFeatures(TabularDigits);
        text.MinWidth = Math.Ceiling(widest.Width);
    }

    // The star is drawn in the text colour, a little smaller than the text.
    private void FitStar()
    {
        if (_star is null) return;

        var size = GetValue(TextElement.FontSizeProperty) * 0.85;
        _star.Width = size;
        _star.Height = size;
        _star.Stroke = GetValue(TextElement.ForegroundProperty);
    }
}

/// <summary>
/// How the ratings under a poster are laid out. <see cref="Sizing.UiSizes"/> picks one for the tile and text size, so
/// every card of a page has the same one and two ratings always fit.
/// </summary>
public enum RatingLayout
{
    /// <summary>Side by side behind one star.</summary>
    Line,

    /// <summary>Side by side without the star, with smaller source tags.</summary>
    CompactLine,

    /// <summary>One under the other, each with its star.</summary>
    Stacked,

    /// <summary>One under the other, without stars and with smaller source tags.</summary>
    CompactStacked,
}

/// <summary>The ratings of a card, each as a <see cref="RatingLabel"/>, laid out as <see cref="Arrangement"/> says.</summary>
public sealed class RatingLine : WrapPanel
{
    public static readonly StyledProperty<IReadOnlyList<RatingPick>?> RatingsProperty =
        AvaloniaProperty.Register<RatingLine, IReadOnlyList<RatingPick>?>(nameof(Ratings));

    public static readonly StyledProperty<RatingLayout> ArrangementProperty =
        AvaloniaProperty.Register<RatingLine, RatingLayout>(nameof(Arrangement));

    /// <summary>Off where the vote counts don't fit the card even with each rating on its own line.</summary>
    public static readonly StyledProperty<bool> ShowVotesProperty = AvaloniaProperty.Register<RatingLine, bool>(nameof(ShowVotes), true);

    static RatingLine()
    {
        RatingsProperty.Changed.AddClassHandler<RatingLine>((line, _) => line.Rebuild());
        ArrangementProperty.Changed.AddClassHandler<RatingLine>((line, _) => line.Rebuild());
        ShowVotesProperty.Changed.AddClassHandler<RatingLine>((line, _) => line.Rebuild());
    }

    public RatingLine()
    {
        ItemSpacing = 6;
        LineSpacing = 2;
    }

    public IReadOnlyList<RatingPick>? Ratings
    {
        get => GetValue(RatingsProperty);
        set => SetValue(RatingsProperty, value);
    }

    public RatingLayout Arrangement
    {
        get => GetValue(ArrangementProperty);
        set => SetValue(ArrangementProperty, value);
    }

    public bool ShowVotes
    {
        get => GetValue(ShowVotesProperty);
        set => SetValue(ShowVotesProperty, value);
    }

    private void Rebuild()
    {
        var compact = Arrangement is RatingLayout.CompactLine or RatingLayout.CompactStacked;
        var stacked = Arrangement is RatingLayout.Stacked or RatingLayout.CompactStacked;
        Orientation = stacked ? Orientation.Vertical : Orientation.Horizontal;

        Children.Clear();
        foreach (var rating in Ratings ?? [])
        {
            Children.Add(new RatingLabel
            {
                Value = rating.Value,
                Source = rating.Icon,
                ColoredSource = rating.ColoredIcon,
                SmallSource = compact,
                // A number without a source tag keeps its star, or nothing would say it is a rating.
                ShowStar = rating.Icon is null || !compact && (stacked || Children.Count == 0),
                IsEdited = rating.IsEdited,
                Votes = ShowVotes ? rating.Votes : 0,
                // Every label starts at the left, whatever width its neighbour takes.
                HorizontalAlignment = HorizontalAlignment.Left,
            });
        }
    }
}

/// <summary>The official IMDb and TMDB source badges, rendered either as theme-tinted outlines or brand colours.</summary>
public static class SourcePill
{
    private static readonly IBrush ImdbGold = new SolidColorBrush(Color.Parse("#F5C518"));
    private static readonly IBrush TmdbNavy = new SolidColorBrush(Color.Parse("#0D253F"));
    private static readonly IBrush TmdbGradient = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
        GradientStops =
        [
            new GradientStop(Color.Parse("#90CEA1"), 0),
            new GradientStop(Color.Parse("#01B4E4"), 1),
        ],
    };

    // Condensed heavy IMDb wordmark on a 42 by 14 box (EvenOdd counters for D and b).
    private static readonly Geometry ImdbWordmark = Geometry.Parse(
        "F0 M2,1 H5.5 V13 H2 Z " +
        "M7,1 H10.6 L13,8.2 L15.4,1 H19 V13 H16.1 V5.8 L14.1,13 H11.9 L9.9,5.8 V13 H7 Z " +
        "M20.6,1 H25.6 Q29.8,1 29.8,4.6 V9.4 Q29.8,13 25.6,13 H20.6 Z " +
        "M23.8,3.6 V10.4 H25.2 Q26.6,10.4 26.6,8.8 V5.2 Q26.6,3.6 25.2,3.6 Z " +
        "M31.2,1 H34.4 V5.2 C35.1,4.6 35.9,4.4 36.8,4.4 C39.2,4.4 40.0,5.8 40.0,8.7 C40.0,11.6 39.1,13 36.8,13 C35.7,13 35.0,12.7 34.4,12.2 V13 H31.2 Z " +
        "M34.4,7.2 V10.4 C34.8,10.8 35.3,11 36.0,11 C36.9,11 37.3,10.3 37.3,8.8 C37.3,7.3 36.9,6.6 36.0,6.6 C35.3,6.6 34.8,6.8 34.4,7.2 Z");

    // Wide geometric uppercase TMDB wordmark on a 48 by 14 box (EvenOdd counters for D and B, no pill).
    private static readonly Geometry TmdbWordmark = Geometry.Parse(
        "F0 M2,1.5 H11.6 V4.2 H8.3 V12.5 H5.3 V4.2 H2 Z " +
        "M13,1.5 H16.2 L18.7,8.0 L21.2,1.5 H24.4 V12.5 H21.6 V6.1 L19.6,11.8 H17.8 L15.8,6.1 V12.5 H13 Z " +
        "M26.2,1.5 H30.6 C33.8,1.5 35.4,3.7 35.4,7 C35.4,10.3 33.8,12.5 30.6,12.5 H26.2 Z " +
        "M29.1,4.0 V10.0 H30.5 C32.0,10.0 32.5,8.9 32.5,7 C32.5,5.1 32.0,4.0 30.5,4.0 Z " +
        "M37.0,1.5 H41.8 C44.2,1.5 45.6,2.7 45.6,4.5 C45.6,5.8 44.8,6.6 43.7,6.9 C45.0,7.2 46.0,8.1 46.0,9.6 C46.0,11.5 44.4,12.5 42.0,12.5 H37.0 Z " +
        "M39.8,3.7 V5.9 H41.5 C42.4,5.9 42.8,5.4 42.8,4.8 C42.8,4.1 42.4,3.7 41.5,3.7 Z " +
        "M39.8,8.0 V10.3 H41.7 C42.7,10.3 43.1,9.8 43.1,9.15 C43.1,8.5 42.7,8.0 41.7,8.0 Z");

    public static string Name(RatingSource source) => source == RatingSource.Imdb ? "IMDb" : "TMDB";

    public static Border For(RatingSource source, bool colored = false, bool small = false)
    {
        var imdb = source == RatingSource.Imdb;
        var canvasWidth = imdb ? 42.0 : 48.0;
        var mark = new Avalonia.Controls.Shapes.Path
        {
            Data = imdb ? ImdbWordmark : TmdbWordmark,
        };

        if (colored)
        {
            mark.Fill = imdb ? Brushes.Black : TmdbGradient;
        }
        else
        {
            // Solid glyph fill inside a bordered frame avoids subpixel stroke mush on 11 px badges.
            mark[!Avalonia.Controls.Shapes.Shape.FillProperty] = new DynamicResourceExtension("MutedTextBrush");
        }

        var canvas = new Canvas
        {
            Width = canvasWidth,
            Height = 14,
            Children = { mark },
        };

        var viewbox = new Viewbox
        {
            Stretch = Stretch.Uniform,
            Child = canvas,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        viewbox[!Layoutable.HeightProperty] = new DynamicResourceExtension(small ? "SmallBadgeSize" : "CaptionFontSize");

        var badge = new Border
        {
            Background = colored ? (imdb ? ImdbGold : TmdbNavy) : Brushes.Transparent,
            BorderThickness = colored ? new Thickness(0) : new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = small ? new Thickness(2, 1) : new Thickness(4, 1.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = viewbox,
            [ToolTip.TipProperty] = imdb ? "Rating from IMDb" : "Rating from TMDB",
            [AutomationProperties.NameProperty] = Name(source),
        };
        if (!colored)
            badge[!Border.BorderBrushProperty] = new DynamicResourceExtension("ButtonBorderBrush");
        return badge;
    }
}
