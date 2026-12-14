using Avalonia;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Controls;

/// <summary>The sizes the graph is laid out with. A library show uses the compact set, so its graph leaves room for the list under it.</summary>
public sealed record GraphMetrics(
    double CellWidth, double CellHeight, double Gap, double RailWidth, double HeaderHeight, double BandGap, int MaxRows, double CellFontSize)
{
    public static GraphMetrics Regular { get; } = new(44, 30, 4, 34, 24, 16, 60, 15);

    public static GraphMetrics Compact { get; } = new(38, 24, 3, 30, 22, 12, 30, 12);

    public double Pitch => CellHeight + Gap;
}

/// <summary>
/// Where the cells of the episode graph go. Each season is a column of cells, one per episode. A season longer than
/// <see cref="GraphMetrics.MaxRows"/> continues in more columns, and columns that don't fit the width wrap into a new band
/// below, so a show with a thousand episodes is a few screens of cells and never a scrolling strip. A column that doesn't
/// start at the same episode as the one before it carries its own episode labels. Nothing here knows about drawing, so
/// it is tested without a window.
/// </summary>
public sealed class GraphLayout
{
    /// <param name="Season">Index into the seasons the layout was computed for.</param>
    /// <param name="Start">The first episode (by position) in this column.</param>
    /// <param name="CellsX">Left edge of the cells.</param>
    /// <param name="Top">Top edge of the first cell.</param>
    /// <param name="Rail">Episode labels sit left of the cells.</param>
    public readonly record struct Column(int Season, int Start, int Count, double CellsX, double Top, bool Rail)
    {
        public int LabelCount { get; init; } = Count;
    }

    public readonly record struct Header(int Season, Rect Bounds);

    public static GraphLayout Empty { get; } = new([], [], default, GraphMetrics.Regular);

    private GraphLayout(IReadOnlyList<Column> columns, IReadOnlyList<Header> headers, Size size, GraphMetrics metrics)
    {
        Columns = columns;
        Headers = headers;
        Size = size;
        Metrics = metrics;
    }

    public IReadOnlyList<Column> Columns { get; }

    public IReadOnlyList<Header> Headers { get; }

    public Size Size { get; }

    public GraphMetrics Metrics { get; }

    public static GraphLayout ForSeasons(IReadOnlyList<GraphSeason> seasons, double width, GraphMetrics metrics, bool labels, double viewportHeight = 0)
    {
        // Shared rails only describe seasons numbered from one without gaps.
        var counts = seasons.Select(s => s.Episodes.Count).ToList();
        var separate = seasons.Any(s => s.Episodes.Where((e, i) => e.Number != i + 1).Any());
        var digits = seasons.SelectMany(s => s.Episodes).Select(e => Math.Max(e.Number, e.Season)).DefaultIfEmpty().Max()
            .ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
        var sized = metrics with
        {
            RailWidth = Math.Max(metrics.RailWidth, 10 + 8 * digits),
            CellWidth = Math.Max(metrics.CellWidth, 10 + 9 * digits),
        };
        if (counts.Count == 0) return Empty;
        var rows = RowsFor(counts, width, viewportHeight, sized, labels);
        return Compute(counts, width, sized with { MaxRows = rows }, labels, separate);
    }

    private static int RowsFor(IReadOnlyList<int> counts, double width, double height, GraphMetrics m, bool labels)
    {
        // The page scrolls vertically, so its measure constraint is infinite. Leave room in
        // the actual viewport for the pinned title, season picker, legends and episode list.
        if (!double.IsFinite(height) || height <= 0) height = 720;
        double Capacity(double fraction) => (height * fraction - m.HeaderHeight + m.Gap) / m.Pitch;
        var preferred = Math.Max(3, (int)Math.Floor(Capacity(0.46)));
        if (counts.Count > 1) return preferred;

        // Keep a single season roughly square even on tall displays. On narrow pages
        // allow a few more rows to avoid a second band with only one column.
        var total = counts[0];
        var rows = Math.Min(preferred, Math.Max(6, (int)Math.Ceiling(Math.Sqrt(2.5 * total))));
        if (!double.IsFinite(width) || total <= rows) return rows;
        var pitch = m.CellWidth + m.Gap + (labels ? m.RailWidth + m.Gap : 0);
        var columns = Math.Max(1, (int)Math.Floor((width + m.Gap) / pitch));
        // Round the upper budget to a whole row. A partial row should not force
        // a nearly full table to wrap into a second one.
        var limit = Math.Max(rows, Math.Round(Capacity(0.60)));
        var bands = Math.Ceiling(total / (columns * limit));
        var needed = (int)Math.Ceiling(total / (columns * bands));
        return Math.Max(rows, needed);
    }

    /// <param name="episodeCounts">Episodes per season, in order.</param>
    /// <param name="width">The width to fill before wrapping. Infinity for one band.</param>
    /// <param name="labels">False leaves the episode labels out, for cells that already carry their episode number.</param>
    /// <param name="separate">Give each column its own labels for absolute or sparse episode numbers.</param>
    public static GraphLayout Compute(IReadOnlyList<int> episodeCounts, double width, GraphMetrics? metrics = null, bool labels = true, bool separate = false)
    {
        var m = metrics ?? GraphMetrics.Regular;
        // Only split seasons need grouping. Put the space before the next season's labels.
        var seasonGap = episodeCounts.Any(count => count > m.MaxRows) ? 10 : 0;
        var columns = new List<Column>();
        var headers = new List<Header>();
        double x = 0, bandTop = 0, right = 0;
        var bandRows = 0;
        var railIndex = -1;
        var bandStart = -1; // the Start of the column before this one in the band; -1 at the start of a band

        for (var season = 0; season < episodeCounts.Count; season++)
        {
            var total = episodeCounts[season];
            if (total <= 0) continue;
            var parts = (int)Math.Ceiling((double)total / m.MaxRows);
            if (bandStart >= 0) x += seasonGap;
            // Keep a split season together if it would fit on a fresh row.
            var railWidth = labels ? m.RailWidth + m.Gap : 0;
            var fullWidth = parts * (m.CellWidth + railWidth + m.Gap) - m.Gap;
            var shared = !separate && bandStart == 0 ? railWidth : 0;
            var wrapSeason = parts > 1 && fullWidth <= width && x + fullWidth - shared > width;
            var firstIndex = columns.Count;
            for (var start = 0; start < total;)
            {
                // Spread a long season evenly, so episode 61 does not occupy a column alone.
                var count = (int)Math.Ceiling((double)(total - start) / parts--);
                var rail = labels && (separate || bandStart != start);
                var span = (rail ? m.RailWidth + m.Gap : 0) + m.CellWidth;
                if (bandStart >= 0 && (x + span > width || (start == 0 && wrapSeason)))
                {
                    bandTop += m.HeaderHeight + bandRows * m.Pitch - m.Gap + m.BandGap;
                    x = 0;
                    bandRows = 0;
                    rail = labels;
                    span = (rail ? m.RailWidth + m.Gap : 0) + m.CellWidth;
                }

                columns.Add(new Column(season, start, count, x + (rail ? m.RailWidth + m.Gap : 0), bandTop + m.HeaderHeight, rail));
                x += span + m.Gap;
                right = Math.Max(right, x - m.Gap);
                bandRows = Math.Max(bandRows, count);
                if (rail) railIndex = columns.Count - 1;
                else if (labels && columns[railIndex].Count < count)
                {
                    // A shared E1, E2, ... rail continues down to the tallest neighbour.
                    var first = columns[railIndex];
                    columns[railIndex] = first with { LabelCount = Math.Max(first.LabelCount, count) };
                }
                bandStart = start;
                start += count;
            }

            // A season has one heading, spanning its columns in the first band.
            var firstColumn = columns[firstIndex];
            var lastIndex = firstIndex;
            while (lastIndex + 1 < columns.Count && columns[lastIndex + 1].Top == firstColumn.Top) lastIndex++;
            var headerWidth = columns[lastIndex].CellsX + m.CellWidth - firstColumn.CellsX;
            headers.Add(new Header(season, new Rect(firstColumn.CellsX, firstColumn.Top - m.HeaderHeight, headerWidth, m.HeaderHeight)));
        }

        var height = columns.Count == 0 ? 0 : bandTop + m.HeaderHeight + bandRows * m.Pitch - m.Gap;
        return new GraphLayout(columns, headers, new Size(right, height), m);
    }

    public Rect CellRect(Column column, int row) =>
        new(column.CellsX, column.Top + row * Metrics.Pitch, Metrics.CellWidth, Metrics.CellHeight);

    /// <summary>The season whose heading is under a point, or null.</summary>
    public int? HitTestHeader(Point point)
    {
        foreach (var header in Headers)
            if (header.Bounds.Contains(point)) return header.Season;

        return null;
    }

    /// <summary>The cell under a point: its season and its position in that season. Null on a gap, a label or empty space.</summary>
    public (int Season, int Episode)? HitTest(Point point)
    {
        foreach (var column in Columns)
        {
            var dx = point.X - column.CellsX;
            var dy = point.Y - column.Top;
            if (dx < 0 || dx >= Metrics.CellWidth || dy < 0) continue;

            var row = (int)(dy / Metrics.Pitch);
            if (row >= column.Count || dy - row * Metrics.Pitch >= Metrics.CellHeight) continue;

            return (column.Season, column.Start + row);
        }

        return null;
    }
}
