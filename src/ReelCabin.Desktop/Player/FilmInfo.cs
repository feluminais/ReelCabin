using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Probing;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Player;

/// <summary>How the film plays, in the corner of the picture for as long as it is wanted. It asks the player once a second.</summary>
internal sealed class FilmInfo : Border
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(1);

    private readonly PlayerModel _model;
    private readonly UiTimer _next;
    private readonly StackPanel _names = new() { Spacing = 2 };
    private readonly StackPanel _values = new() { Spacing = 2 };
    private bool _runs;

    public FilmInfo(PlayerModel model)
    {
        _model = model;
        _next = new UiTimer(model.Parts.Time, () => _ = AskAsync());
        Classes.AddRange(["filmNote", "filmInfo"]);
        IsVisible = false;
        IsHitTestVisible = false;
        Child = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 14, Children = { _names, _values } };
    }

    protected override Type StyleKeyOverride => typeof(Border);

    public void Start()
    {
        if (_runs) return;
        _runs = true;
        _ = AskAsync();
    }

    public void Stop()
    {
        _runs = false;
        _next.Stop();
        IsVisible = false;
    }

    /// <summary>What is known, as names and values. What isn't known has no line.</summary>
    /// <param name="stats">What the player says.</param>
    /// <param name="aheadS">The seconds that have arrived ahead of the picture. Null for a file that is here.</param>
    internal static IReadOnlyList<(string Name, string Value)> Lines(PlayerStats stats, double? aheadS)
    {
        var lines = new List<(string, string)>();
        var video = Joined(" · ",
            stats is { Width: { } width, Height: { } height } ? Text($"{width}×{height}") : null,
            Codec(stats.VideoCodec),
            stats.FramesPerSecond is { } rate ? Text($"{rate:0.###} fps") : null,
            stats.Hdr ? "HDR" : null);
        if (video.Length > 0)
        {
            lines.Add(("Video", video));
            lines.Add(("Decoder", stats.HardwareDecoder is null ? "Processor" : "Graphics card"));
            lines.Add(("Dropped frames", Text($"{stats.DroppedFrames}")));
        }

        var audio = Joined(" ", Codec(stats.AudioCodec), TrackNames.Speakers(stats.AudioChannels));
        if (audio.Length > 0) lines.Add(("Audio", audio));
        if ((stats.VideoBitsPerSecond ?? 0) + (stats.AudioBitsPerSecond ?? 0) is > 0 and var bits) lines.Add(("Bitrate", MediaInfoViewModel.FormatBitRate(bits)));
        if (aheadS is { } ahead) lines.Add(("Buffer", Text($"{ahead:0} s")));
        return lines;

        // "HEVC (H.265)" is one name too many here.
        static string? Codec(string? name) => FfprobeMediaInfoProbe.CodecName(name)?.Split(" (")[0];
        static string Joined(string between, params string?[] parts) => string.Join(between, parts.Where(part => part is not null));
        static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
    }

    private async Task AskAsync()
    {
        if (!_runs) return;
        if (_model is { IsOpen: true, Player: { } player })
        {
            var stats = await player.StatsAsync();
            if (!_runs) return;
            if (_model.Player == player) Show(Lines(stats, _model.Parts.HasFiles ? null : player.Feed.AheadS));
        }

        if (_model.Player is null) IsVisible = false; // the next film's is not known yet
        _next.Start(Every);
    }

    private void Show(IReadOnlyList<(string Name, string Value)> lines)
    {
        Fill(_names, lines.Select(line => line.Name), 0.75);
        Fill(_values, lines.Select(line => line.Value), 1);
        IsVisible = lines.Count > 0;
    }

    private static void Fill(StackPanel column, IEnumerable<string> texts, double opacity)
    {
        var at = 0;
        foreach (var text in texts)
        {
            if (at == column.Children.Count) column.Children.Add(new TextBlock { FontSize = 12, Opacity = opacity, FontFeatures = [FontFeature.Parse("tnum")] });
            ((TextBlock)column.Children[at++]).Text = text;
        }

        while (column.Children.Count > at) column.Children.RemoveAt(column.Children.Count - 1);
    }
}
