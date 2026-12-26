namespace ReelCabin.Core.Credits;

/// <summary>
/// How many bits a video spends on each stretch between two keyframes. White text on black takes a fraction of what a
/// picture takes, so credits show in it without a frame being decoded.
/// </summary>
internal sealed class BitRate
{
    // A cut can put two keyframes side by side. Stretches shorter than this are joined to the next.
    private const double ShortestS = 1;

    // The logos and the credits of the start and the end would shift what counts as usual for the video.
    private const double BodyFrom = 0.05;
    private const double BodyTo = 0.85;

    /// <param name="Rate">In bits a second.</param>
    public readonly record struct Stretch(double FromS, double ToS, double Rate)
    {
        public double LengthS => ToS - FromS;
    }

    private readonly Stretch[] _body;

    private BitRate(List<Stretch> stretches, double durationS)
    {
        Stretches = stretches;
        _body = stretches.Where(s => s.FromS > durationS * BodyFrom && s.FromS < durationS * BodyTo).OrderBy(s => s.Rate).ToArray();
        Usual = Quantile(0.5);
    }

    /// <summary>In order of time.</summary>
    public IReadOnlyList<Stretch> Stretches { get; }

    /// <summary>The rate that half of the story stays below.</summary>
    public double Usual { get; }

    /// <returns>Null when the video has too few keyframes to say what is usual in it.</returns>
    public static BitRate? Of(VideoIndex index)
    {
        var keys = index.Keyframes;
        var stretches = new List<Stretch>(keys.Count);
        for (var i = 0; i < keys.Count - 1;)
        {
            var next = i + 1;
            while (next < keys.Count - 1 && keys[next].AtS - keys[i].AtS < ShortestS) next++;
            var (length, bytes) = (keys[next].AtS - keys[i].AtS, keys[next].Position - keys[i].Position);
            if (length > 0 && bytes >= 0) stretches.Add(new Stretch(keys[i].AtS, keys[next].AtS, bytes * 8 / length));
            i = next;
        }

        var rate = new BitRate(stretches, index.DurationS);
        return stretches.Count >= 30 && rate.Usual > 0 ? rate : null;
    }

    /// <summary>The rate that this share of the story, by time, stays below.</summary>
    public double Quantile(double share)
    {
        var left = _body.Sum(s => s.LengthS) * share;
        foreach (var stretch in _body)
        {
            left -= stretch.LengthS;
            if (left <= 0) return stretch.Rate;
        }

        return 0;
    }

    /// <summary>The average between two times. Null when no stretch covers any of it.</summary>
    public double? Between(double fromS, double toS)
    {
        double bits = 0, covered = 0;
        foreach (var s in Stretches)
        {
            var part = Math.Min(s.ToS, toS) - Math.Max(s.FromS, fromS);
            if (part <= 0) continue;
            bits += s.Rate * part;
            covered += part;
        }

        return covered > 0 ? bits / covered : null;
    }

    public static double Median(IReadOnlyCollection<double> values) => values.Order().ElementAt(values.Count / 2);
}
