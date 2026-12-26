namespace ReelCabin.Core.Credits;

/// <summary>
/// The keyframes of a video's last minutes. An encoder puts one at each cut, so the same closing sequence leaves the
/// same pattern in every episode that ends with it.
/// </summary>
/// <param name="LeftS">How long before the end each keyframe is, longest first.</param>
/// <param name="Bytes">How much there is from each keyframe to the next.</param>
/// <param name="Cut">Whether the gap after each keyframe is the video's own, not one the encoder uses throughout.</param>
public sealed record EndPattern(IReadOnlyList<double> LeftS, IReadOnlyList<long> Bytes, IReadOnlyList<bool> Cut)
{
    /// <summary>How much of the end is kept.</summary>
    public const double WindowS = 260;

    // A shorter repeat is a logo.
    private const double ShortestS = 20;

    // A repeat that starts this close to where the kept part does goes on before it.
    private const double EdgeS = 10;

    // Two and a half frames at 24 a second: episodes are cut to the frame, and their times are rounded.
    private const double SameS = 0.06;
    private const double StepS = 0.04;
    private const int ShiftsTried = 10;

    // An encoder that puts keyframes at a fixed distance makes any two videos look alike, so this many gaps have to be
    // the video's own, and the sizes have to rise and fall together.
    private const int CutsNeeded = 5;
    private const double SizeSpread = 0.45;

    private const double CommonShare = 0.04;

    /// <returns>Null when there are too few keyframes to compare.</returns>
    public static EndPattern? Of(VideoIndex index)
    {
        var keys = index.Keyframes;
        if (keys.Count < 21) return null;

        var gaps = Enumerable.Range(0, keys.Count - 1).Select(i => keys[i + 1].AtS - keys[i].AtS).ToList();
        var common = gaps.GroupBy(g => Math.Round(g, 2)).Where(g => g.Count() > gaps.Count * CommonShare).Select(g => g.Key).ToList();
        var last = Enumerable.Range(0, keys.Count - 1).Where(i => index.DurationS - keys[i].AtS < WindowS).ToList();
        return last.Count < 6
            ? null
            : new EndPattern(
                last.Select(i => Math.Round(index.DurationS - keys[i].AtS, 3)).ToList(),
                last.Select(i => Math.Max(0, keys[i + 1].Position - keys[i].Position)).ToList(),
                last.Select(i => common.All(c => Math.Abs(gaps[i] - c) > SameS)).ToList());
    }

    /// <summary>Where the longest part that <paramref name="other"/> has too begins, in seconds before this video's end.</summary>
    /// <returns>Null when there is none, or when it begins before the part that is kept.</returns>
    public double? RepeatedIn(EndPattern other)
    {
        ArgumentNullException.ThrowIfNull(other);

        (double Length, double LeftS)? best = null;
        foreach (var shift in Shifts(other))
        {
            var run = new List<(int Here, int There)>();
            var missed = 0;
            for (var i = 0; i < LeftS.Count; i++)
            {
                if (other.At(LeftS[i] + shift) is { } there)
                {
                    run.Add((i, there));
                    missed = 0;
                }
                else if (++missed > 1)
                {
                    Keep(Longest(other, run));
                    run.Clear();
                    missed = 0;
                }
            }

            Keep(Longest(other, run));
        }

        return best is { } b && b.LeftS < LeftS[0] - EdgeS ? b.LeftS : null;

        void Keep((double Length, double LeftS)? found)
        {
            if (found is { } f && f.Length >= ShortestS && (best is null || f.Length > best.Value.Length)) best = f;
        }
    }

    // The shifts that put the most keyframes of one on keyframes of the other.
    private IEnumerable<double> Shifts(EndPattern other)
    {
        var votes = new Dictionary<int, int>();
        foreach (var here in LeftS)
        {
            foreach (var there in other.LeftS)
            {
                var step = (int)Math.Round((there - here) / StepS);
                for (var near = step - 1; near <= step + 1; near++) votes[near] = votes.GetValueOrDefault(near) + 1;
            }
        }

        return votes.OrderByDescending(v => v.Value).ThenBy(v => v.Key).Take(ShiftsTried).Select(v => v.Key * StepS);
    }

    private int? At(double leftS)
    {
        // Longest first, so the list goes down.
        int low = 0, high = LeftS.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (LeftS[middle] > leftS) low = middle + 1;
            else high = middle;
        }

        int? nearest = low == LeftS.Count ? low - 1 : low;
        if (low > 0 && low < LeftS.Count && LeftS[low - 1] - leftS < leftS - LeftS[low]) nearest = low - 1;
        return Math.Abs(LeftS[nearest.Value] - leftS) < SameS ? nearest : null;
    }

    // The longest part of a run whose sizes go together as well.
    private (double Length, double LeftS)? Longest(EndPattern other, List<(int Here, int There)> run)
    {
        (double Length, double LeftS)? best = null;
        var from = 0;
        var ratios = new List<double>();
        var cuts = 0;
        for (var i = 1; i < run.Count; i++)
        {
            var (here, there) = (Sum(Bytes, run[i - 1].Here, run[i].Here), Sum(other.Bytes, run[i - 1].There, run[i].There));
            var ratio = here > 0 && there > 0 ? Math.Log2((double)here / there) : double.NaN;
            if (!(Math.Abs(ratio) <= 1))
            {
                from = i;
                ratios.Clear();
                cuts = 0;
                continue;
            }

            ratios.Add(ratio);
            for (var k = run[i - 1].Here; k < run[i].Here; k++)
            {
                if (!Cut[k]) continue;
                cuts++;
                break;
            }

            var length = LeftS[run[from].Here] - LeftS[run[i].Here];
            if (cuts >= CutsNeeded && length > (best?.Length ?? 0) && Spread(ratios) <= SizeSpread) best = (length, LeftS[run[from].Here]);
        }

        return best;
    }

    private static long Sum(IReadOnlyList<long> bytes, int from, int to)
    {
        long sum = 0;
        for (var i = from; i < to; i++) sum += bytes[i];
        return sum;
    }

    private static double Spread(List<double> values)
    {
        var mean = values.Average();
        return Math.Sqrt(values.Average(v => (v - mean) * (v - mean)));
    }
}
