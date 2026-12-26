using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace ReelCabin.Desktop.Player;

/// <summary>
/// "1:12:04 / 2:21:20". It takes the room of its widest text once, so a time that moves on is drawn again and moves nothing
/// around it. Given less room, it leaves the length out.
/// </summary>
public sealed class FilmTime : Control
{
    public static readonly StyledProperty<TimeSpan> AtProperty = AvaloniaProperty.Register<FilmTime, TimeSpan>(nameof(At));

    public static readonly StyledProperty<TimeSpan> LengthProperty = AvaloniaProperty.Register<FilmTime, TimeSpan>(nameof(Length));

    public static readonly StyledProperty<bool> CountsDownProperty = AvaloniaProperty.Register<FilmTime, bool>(nameof(CountsDown));

    private static readonly FontFeatureCollection EvenDigits = [FontFeature.Parse("tnum")];

    private bool _short;

    static FilmTime()
    {
        AffectsRender<FilmTime>(AtProperty, LengthProperty, CountsDownProperty, TextElement.ForegroundProperty);
        AffectsMeasure<FilmTime>(LengthProperty, CountsDownProperty);
    }

    /// <summary>The second the film is at. Set to whole seconds, or it is drawn again for nothing.</summary>
    public TimeSpan At
    {
        get => GetValue(AtProperty);
        set => SetValue(AtProperty, value);
    }

    /// <summary>How long the film is. Nothing shows until it is known.</summary>
    public TimeSpan Length
    {
        get => GetValue(LengthProperty);
        set => SetValue(LengthProperty, value);
    }

    /// <summary>What is left in place of the length: "1:12:04 / −1:09:16".</summary>
    public bool CountsDown
    {
        get => GetValue(CountsDownProperty);
        set => SetValue(CountsDownProperty, value);
    }

    /// <summary>A place in a film, with hours where the film has them.</summary>
    public static string Text(TimeSpan at, TimeSpan length)
    {
        var s = (long)Math.Max(0, at.TotalSeconds);
        return length.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{s / 60}:{s % 60:00}");
    }

    public override void Render(DrawingContext context)
    {
        if (Length <= TimeSpan.Zero) return;
        var text = Text(At, Length);
        if (!_short) text += Rest(CountsDown ? Length - At : Length);
        var laid = LaidOut(text);
        context.DrawText(laid, new Point(0, (Bounds.Height - laid.Height) / 2));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Length <= TimeSpan.Zero) return default;
        var widest = Text(Length, Length);
        var full = LaidOut(widest + Rest(Length));
        _short = full.Width > availableSize.Width;
        return new Size(Math.Ceiling(_short ? LaidOut(widest).Width : full.Width), full.Height);
    }

    private string Rest(TimeSpan time) => (CountsDown ? " / −" : " / ") + Text(time, Length);

    private FormattedText LaidOut(string text)
    {
        var laid = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(GetValue(TextElement.FontFamilyProperty), weight: GetValue(TextElement.FontWeightProperty)),
            GetValue(TextElement.FontSizeProperty), GetValue(TextElement.ForegroundProperty));
        laid.SetFontFeatures(EvenDigits);
        return laid;
    }
}
