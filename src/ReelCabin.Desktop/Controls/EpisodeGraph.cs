using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Controls;

/// <summary>The episode under the pointer, and where its cell is in the graph's own coordinates. Null when the pointer is on none.</summary>
public sealed class GraphHoverEventArgs(GraphEpisode? episode, Rect cell) : EventArgs
{
    public GraphEpisode? Episode { get; } = episode;

    public Rect Cell { get; } = cell;
}

/// <summary>A press on a cell (season and episode number) or on a season's heading (episode null).</summary>
public sealed class GraphChosenEventArgs(int season, int? episode) : EventArgs
{
    public int Season { get; } = season;

    public int? Episode { get; } = episode;
}

/// <summary>
/// The episode graph: a column of cells for each season (see <see cref="GraphLayout"/>), coloured by rating or by how far
/// the viewer got (<see cref="Mode"/>). One control draws every cell, so a show with a thousand episodes costs a thousand
/// rectangles and not a thousand elements. The text of a cell is cached by its string, so a repaint formats nothing new.
/// It is not focusable and acts on the pointer only: <see cref="HoverChanged"/> tells the page which episode to describe,
/// and <see cref="Chosen"/> which season or episode was pressed.
/// </summary>
public sealed class EpisodeGraph : Control
{
    /// <summary>How strongly the outline of an episode with no file shows. The legend's swatch uses the same value.</summary>
    public const double NoFileOpacity = 0.7;

    /// <summary>Room inside the control's bounds for the hover ring, which inflates 2.5 px past each cell.</summary>
    public const double RingPad = 3;

    public static readonly StyledProperty<IReadOnlyList<GraphSeason>?> SeasonsProperty =
        AvaloniaProperty.Register<EpisodeGraph, IReadOnlyList<GraphSeason>?>(nameof(Seasons));

    public static readonly StyledProperty<GraphMode> ModeProperty =
        AvaloniaProperty.Register<EpisodeGraph, GraphMode>(nameof(Mode), GraphMode.Ratings);

    /// <summary>The season the page lists below the graph. Its heading is marked.</summary>
    public static readonly StyledProperty<int?> SelectedSeasonProperty =
        AvaloniaProperty.Register<EpisodeGraph, int?>(nameof(SelectedSeason));

    /// <summary>Cells and headings can be pressed: the pointer becomes a hand over them.</summary>
    public static readonly StyledProperty<bool> IsChoosableProperty =
        AvaloniaProperty.Register<EpisodeGraph, bool>(nameof(IsChoosable));

    /// <summary>Smaller cells, so the graph of a library show leaves room for the list under it.</summary>
    public static readonly StyledProperty<bool> IsCompactProperty =
        AvaloniaProperty.Register<EpisodeGraph, bool>(nameof(IsCompact));

    private enum Ink { White, Black, Normal, OnAccent, Muted, Warning, Accent }

    private static readonly Typeface CellFace = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Typeface LabelFace = new(FontFamily.Default, FontStyle.Normal, FontWeight.Normal);
    private static readonly Cursor Hand = new(StandardCursorType.Hand);
    private const double PencilScale = 0.7;
    private const double FallbackDot = 2.5;
    private static readonly IPen DarkPencil = new ImmutablePen(Brushes.Black, 1 / PencilScale);
    private static readonly IPen LightPencil = new ImmutablePen(Brushes.White, 1 / PencilScale);

    private readonly Dictionary<(string Text, Ink Ink), FormattedText> _cellText = [];
    private readonly Dictionary<(string Text, bool Selected), FormattedText> _labels = [];
    private GraphLayout _layout = GraphLayout.Empty;
    private double _layoutWidth = double.NaN;
    private double _viewportHeight;

    private (int Season, int Episode)? _hover;
    private IBrush _labelBrush = Brushes.Gray;
    private IBrush _outlineBrush = Brushes.White;
    private IBrush _accent = Brushes.Teal;
    private IBrush _accentText = Brushes.Teal;
    private IBrush _onAccent = Brushes.White;
    private IBrush _surface = Brushes.Gray;
    private IBrush _divider = Brushes.Gray;
    private IBrush _warningSurface = Brushes.Gold;
    private IBrush _warningText = Brushes.Black;
    private IBrush _text = Brushes.Black;
    private IBrush _surfaceAccent = Brushes.Teal;
    private Pen _noFilePen = new(Brushes.Gray, 1);
    private Pen _accentPen = new(Brushes.Teal, 1);

    static EpisodeGraph()
    {
        AffectsMeasure<EpisodeGraph>(SeasonsProperty, IsCompactProperty, ModeProperty);
        AffectsRender<EpisodeGraph>(SeasonsProperty, ModeProperty, SelectedSeasonProperty);
        ModeProperty.Changed.AddClassHandler<EpisodeGraph>((graph, _) => graph.OnModeChanged());
        SeasonsProperty.Changed.AddClassHandler<EpisodeGraph>((graph, _) => graph.OnSeasonsChanged());
        IsCompactProperty.Changed.AddClassHandler<EpisodeGraph>((graph, _) => graph.OnSizesChanged());
    }

    public EpisodeGraph()
    {
        ActualThemeVariantChanged += (_, _) =>
        {
            ReadBrushes();
            _cellText.Clear();
            _labels.Clear();
            InvalidateVisual();
        };
    }

    public IReadOnlyList<GraphSeason>? Seasons
    {
        get => GetValue(SeasonsProperty);
        set => SetValue(SeasonsProperty, value);
    }

    public GraphMode Mode
    {
        get => GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    public int? SelectedSeason
    {
        get => GetValue(SelectedSeasonProperty);
        set => SetValue(SelectedSeasonProperty, value);
    }

    public bool IsCompact
    {
        get => GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    public bool IsChoosable
    {
        get => GetValue(IsChoosableProperty);
        set => SetValue(IsChoosableProperty, value);
    }

    /// <summary>The pointer moved onto another episode, or off the cells.</summary>
    public event EventHandler<GraphHoverEventArgs>? HoverChanged;

    /// <summary>A cell or a season heading was pressed.</summary>
    public event EventHandler<GraphChosenEventArgs>? Chosen;

    public GraphLayout Layout => _layout;

    internal GraphEpisode? EpisodeAt(Point point) =>
        _layout.HitTest(new Point(point.X - RingPad, point.Y - RingPad)) is { } cell && Seasons is { } seasons
            ? seasons[cell.Season].Episodes[cell.Episode]
            : null;

    internal Rect CellRect(GraphLayout.Column column, int row) => Pad(_layout.CellRect(column, row));

    internal Rect? CellFor(int season, int episode)
    {
        if (Seasons is not { } seasons) return null;

        foreach (var column in _layout.Columns)
        {
            var series = seasons[column.Season];
            if (series.Number != season) continue;
            for (var row = 0; row < column.Count; row++)
                if (series.Episodes[column.Start + row].Number == episode) return Pad(_layout.CellRect(column, row));
        }

        return null;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Relayout(Math.Max(0, availableSize.Width - 2 * RingPad));
        return _layout.Size == default ? default : new Size(_layout.Size.Width + 2 * RingPad, _layout.Size.Height + 2 * RingPad);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // The page may give a different width than it measured with. Wrap to the width the control really has.
        if (Relayout(Math.Max(0, finalSize.Width - 2 * RingPad))) InvalidateMeasure();
        return finalSize;
    }

    internal void SetViewportHeight(double height)
    {
        if (_viewportHeight.Equals(height)) return;
        _viewportHeight = height;
        _layoutWidth = double.NaN;
        Hover(null);
        InvalidateMeasure();
    }

    private bool Relayout(double width)
    {
        var seasons = Seasons ?? [];
        if (width.Equals(_layoutWidth)) return false;

        _layoutWidth = width;
        _layout = GraphLayout.ForSeasons(seasons, width, IsCompact ? GraphMetrics.Compact : GraphMetrics.Regular,
            labels: Mode != GraphMode.Progress, viewportHeight: _viewportHeight); // a progress cell already shows its episode number
        return true;
    }

    private void OnSizesChanged()
    {
        _layoutWidth = double.NaN;
        _cellText.Clear();
        _hover = null;
    }

    // The labels come and go with the mode, which moves the columns.
    private void OnModeChanged()
    {
        _layoutWidth = double.NaN;
        _hover = null;
        HoverChanged?.Invoke(this, new GraphHoverEventArgs(null, default));
    }

    private void OnSeasonsChanged()
    {
        // Avalonia draws a hidden control without measuring it, so the old layout would index into the new seasons.
        _layout = GraphLayout.Empty;
        _layoutWidth = double.NaN;
        _hover = null;
        HoverChanged?.Invoke(this, new GraphHoverEventArgs(null, default));
    }

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size)); // so the gaps between cells are part of the control for the pointer
        var seasons = Seasons;
        if (seasons is null || _layout.Columns.Count == 0) return;

        using var pad = context.PushTransform(Matrix.CreateTranslation(RingPad, RingPad));
        var progress = Mode == GraphMode.Progress;
        var m = _layout.Metrics;
        foreach (var (index, bounds) in _layout.Headers)
        {
            var number = seasons[index].Number;
            var selected = SelectedSeason == number;
            DrawText(context, Label($"S{number}", selected), bounds.X, bounds.Y, bounds.Width, bounds.Height - 2);
            if (selected) context.DrawRectangle(_accent, null, new Rect(bounds.X + 6, bounds.Bottom - 4, bounds.Width - 12, 2), 1, 1);
        }

        foreach (var column in _layout.Columns)
        {
            var season = seasons[column.Season];

            for (var row = 0; row < column.Count; row++)
            {
                var episode = season.Episodes[column.Start + row];
                var rect = _layout.CellRect(column, row);
                if (progress) DrawProgressCell(context, episode, rect);
                else DrawRatingCell(context, episode, rect);

                if (column.Rail)
                {
                    DrawText(context, Label($"E{episode.Number}", false), column.CellsX - m.RailWidth - m.Gap, rect.Y,
                        m.RailWidth, rect.Height);
                }
            }

            // Only sequentially numbered seasons share a rail.
            for (var row = column.Count; row < column.LabelCount; row++)
                DrawText(context, Label($"E{column.Start + row + 1}", false), column.CellsX - m.RailWidth - m.Gap,
                    _layout.CellRect(column, row).Y, m.RailWidth, m.CellHeight);
        }

        if (_hover is { } h)
        {
            var column = ColumnOf(h);
            var rect = _layout.CellRect(column, h.Episode - column.Start).Inflate(1.5);
            context.DrawRectangle(null, new Pen(_outlineBrush, 2), rect, 6, 6);
        }
    }

    private void DrawRatingCell(DrawingContext context, GraphEpisode episode, Rect rect)
    {
        if (episode.Hidden)
        {
            using (context.PushOpacity(0.4)) DrawRatingCellCore(context, episode, rect);
        }
        else
        {
            DrawRatingCellCore(context, episode, rect);
        }
    }

    private void DrawRatingCellCore(DrawingContext context, GraphEpisode episode, Rect rect)
    {
        context.DrawRectangle(RatingColors.Fill(episode.RoundedRating), null, rect, 5, 5);
        var dark = RatingColors.DarkText(episode.RoundedRating);
        DrawText(context, CellText(episode.RatingText, dark ? Ink.Black : Ink.White), rect.X, rect.Y, rect.Width, rect.Height);
        if (episode.IsFallback)
        {
            // The other source's rating, in the corner the pencil leaves free.
            context.DrawEllipse(dark ? Brushes.Black : Brushes.White, null, new Point(rect.X + FallbackDot + 2, rect.Y + FallbackDot + 2),
                FallbackDot, FallbackDot);
        }

        if (episode.IsEdited)
        {
            // In the corner, small enough to clear the digits of "10.0".
            using var corner = context.PushTransform(
                Matrix.CreateScale(PencilScale, PencilScale) * Matrix.CreateTranslation(rect.Right - 8, rect.Y + 1));
            context.DrawGeometry(null, dark ? DarkPencil : LightPencil, RatingLabel.Pencil);
        }
    }

    // Watched is the accent. Started is part accent, in proportion. Not watched is a plain tile. No file is an outline in the muted colour.
    private void DrawProgressCell(DrawingContext context, GraphEpisode episode, Rect rect)
    {
        if (episode.Hidden)
        {
            using (context.PushOpacity(0.4)) DrawProgressCellCore(context, episode, rect);
        }
        else
        {
            DrawProgressCellCore(context, episode, rect);
        }
    }

    private void DrawProgressCellCore(DrawingContext context, GraphEpisode episode, Rect rect)
    {
        var text = episode.Number.ToString(CultureInfo.InvariantCulture);
        var inner = rect.Deflate(0.5);
        switch (episode.State)
        {
            case EpisodeState.Watched:
                context.DrawRectangle(_accent, null, rect, 5, 5);
                DrawText(context, CellText(text, Ink.OnAccent), rect.X, rect.Y, rect.Width, rect.Height);
                break;
            case EpisodeState.Started:
                context.DrawRectangle(_surface, new Pen(_divider, 1), inner, 5, 5);
                using (context.PushClip(new Rect(rect.X, rect.Y, rect.Width * Math.Clamp(episode.Progress, 0.08, 1), rect.Height)))
                    context.DrawRectangle(_surfaceAccent, null, rect, 5, 5);
                DrawText(context, CellText(text, Ink.Normal), rect.X, rect.Y, rect.Width, rect.Height);
                break;
            case EpisodeState.WatchedNoFile:
                context.DrawRectangle(null, _accentPen, inner, 5, 5);
                DrawText(context, CellText(text, Ink.Accent), rect.X, rect.Y, rect.Width, rect.Height);
                break;
            case EpisodeState.NoFile:
                context.DrawRectangle(null, _noFilePen, inner, 5, 5);
                DrawText(context, CellText(text, Ink.Muted), rect.X, rect.Y, rect.Width, rect.Height);
                break;
            case EpisodeState.Missing:
                context.DrawRectangle(_warningSurface, null, rect, 5, 5);
                DrawText(context, CellText(text, Ink.Warning), rect.X, rect.Y, rect.Width, rect.Height);
                break;
            default:
                context.DrawRectangle(_surface, new Pen(_divider, 1), inner, 5, 5);
                DrawText(context, CellText(text, Ink.Normal), rect.X, rect.Y, rect.Width, rect.Height);
                break;
        }
    }

    private GraphLayout.Column ColumnOf((int Season, int Episode) cell) =>
        _layout.Columns.First(c => c.Season == cell.Season && cell.Episode >= c.Start && cell.Episode < c.Start + c.Count);

    private static void DrawText(DrawingContext context, FormattedText text, double x, double y, double width, double height) =>
        context.DrawText(text, new Point(x + (width - text.Width) / 2, y + (height - text.Height) / 2));

    private FormattedText CellText(string text, Ink ink)
    {
        if (_cellText.TryGetValue((text, ink), out var cached)) return cached;

        var brush = ink switch
        {
            Ink.White => Brushes.White,
            Ink.Black => Brushes.Black,
            Ink.OnAccent => _onAccent,
            Ink.Muted => _labelBrush,
            Ink.Warning => _warningText,
            Ink.Accent => _accentText,
            _ => _text,
        };
        return _cellText[(text, ink)] = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, CellFace, _layout.Metrics.CellFontSize, brush);
    }

    private FormattedText Label(string text, bool selected)
    {
        if (_labels.TryGetValue((text, selected), out var cached)) return cached;

        return _labels[(text, selected)] = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            selected ? CellFace : LabelFace, 12, selected ? _accentText : _labelBrush);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ReadBrushes();
    }

    private void ReadBrushes()
    {
        _labelBrush = FindBrush("MutedTextBrush") ?? Brushes.Gray;
        _outlineBrush = FindBrush("SystemControlForegroundBaseHighBrush") ?? Brushes.White;
        _text = _outlineBrush;
        _accent = FindBrush("AccentBrush") ?? Brushes.Teal;
        _accentText = FindBrush("AccentTextBrush") ?? _accent;
        _onAccent = FindBrush("OnAccentBrush") ?? Brushes.White;
        _surface = FindBrush("PanelBrush") ?? Brushes.Gray;
        _divider = FindBrush("DividerBrush") ?? Brushes.Gray;
        _warningSurface = FindBrush("WarningSurfaceBrush") ?? Brushes.Gold;
        _warningText = FindBrush("WarningTextBrush") ?? Brushes.Black;
        _noFilePen = new Pen(_labelBrush is ISolidColorBrush muted ? new SolidColorBrush(muted.Color, NoFileOpacity) : _labelBrush, 1);
        _accentPen = new Pen(_accent, 1);
        _surfaceAccent = _accent is ISolidColorBrush solid ? new SolidColorBrush(solid.Color, 0.45) : _accent;
    }

    private IBrush? FindBrush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var found) ? found as IBrush : null;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        var point = new Point(p.X - RingPad, p.Y - RingPad);
        var cell = _layout.HitTest(point);
        Hover(cell);
        Cursor = IsChoosable && (cell is not null || _layout.HitTestHeader(point) is not null) ? Hand : null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsChoosable || Seasons is not { } seasons || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        var p = e.GetPosition(this);
        var point = new Point(p.X - RingPad, p.Y - RingPad);
        if (_layout.HitTest(point) is { } cell)
        {
            Chosen?.Invoke(this, new GraphChosenEventArgs(seasons[cell.Season].Number, seasons[cell.Season].Episodes[cell.Episode].Number));
            e.Handled = true;
        }
        else if (_layout.HitTestHeader(point) is { } season)
        {
            Chosen?.Invoke(this, new GraphChosenEventArgs(seasons[season].Number, null));
            e.Handled = true;
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Hover(null);
        Cursor = null;
    }

    /// <summary>Puts the hover on a cell (or none) and tells the page, when it moved.</summary>
    public void Hover((int Season, int Episode)? cell)
    {
        if (cell == _hover) return;

        _hover = cell;
        InvalidateVisual();
        if (cell is not { } c || Seasons is null)
        {
            HoverChanged?.Invoke(this, new GraphHoverEventArgs(null, default));
            return;
        }

        var column = ColumnOf(c);
        HoverChanged?.Invoke(this, new GraphHoverEventArgs(Seasons[c.Season].Episodes[c.Episode], Pad(_layout.CellRect(column, c.Episode - column.Start))));
    }

    private static Rect Pad(Rect rect) => rect.Translate(new Vector(RingPad, RingPad));
}
