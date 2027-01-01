using System.Globalization;
using Avalonia.Controls;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.Player.Panels;

/// <summary>A panel with the film's tracks. Another list of tracks makes other rows, and a pick only moves the check.</summary>
internal abstract class TrackRows(PlayerModel model, Action addFile) : FilmPanel
{
    private object? _shape;

    public sealed override void Refresh()
    {
        var shape = (string.Join(',', model.AudioTracks.Concat(model.SubtitleTracks).Select(t => $"{t.Kind}{t.Id}")), model.Subtitle is not null);
        if (shape.Equals(_shape))
        {
            base.Refresh();
            return;
        }

        _shape = shape;
        Fill();
    }

    protected abstract void Fill();

    protected IEnumerable<Control> Audio(bool stays) =>
        model.AudioTracks.Select(track => Track(track, () => model.Audio?.Id == track.Id, () => model.PickAudio(track), stays));

    /// <summary>Off, and every track. Nothing in a file without any.</summary>
    protected IEnumerable<Control> Subtitles(bool stays)
    {
        var tracks = model.SubtitleTracks;
        if (tracks.Count == 0) return [];
        return tracks.Select(track => Track(track, () => model.Subtitle?.Id == track.Id, () => model.PickSubtitle(track), stays))
            .Prepend(Choice(() => new RowLook("Off", IsOn: model.Subtitle is null), () => model.PickSubtitle(null), stays));
    }

    protected static TextBlock NoSubtitles() => new() { Text = "No subtitles in this file", Classes = { "filmMeta", "filmLine" } };

    protected PanelRow AddFile() => new(RowKind.Action, () => new RowLook("Add file…"), addFile, lead: FilmIcon.Plus);

    private PanelRow Track(PlayerTrack track, Func<bool> isOn, Action pick, bool stays)
    {
        var (name, detail) = (model.NameOf(track), TrackNames.Detail(track));
        return Choice(() => new RowLook(name, detail, isOn()), pick, stays, keepsText: true);
    }
}

/// <summary>The audio tracks or the subtitles alone, from the right-click menu. A pick closes it.</summary>
internal sealed class TrackListPanel(PlayerModel model, TrackKind kind, Action addFile) : TrackRows(model, addFile)
{
    public override string Title => kind == TrackKind.Audio ? "Audio" : "Subtitles";

    public override double WidthIn(double area) => 360;

    public TrackListPanel Filled()
    {
        Refresh();
        return this;
    }

    protected override void Fill()
    {
        Children.Clear();
        AddHeader(Title);
        if (kind == TrackKind.Audio)
        {
            Children.AddRange(Audio(stays: false));
            return;
        }

        var rows = Subtitles(stays: false).ToList();
        Children.AddRange(rows.Count > 0 ? rows : [NoSubtitles()]);
        Children.Add(AddFile());
    }
}

/// <summary>Audio on the left, subtitles on the right, and how each of them plays.</summary>
internal sealed class TracksPanel : TrackRows
{
    private const double OneColumnUnder = 600;

    private readonly PlayerModel _model;
    private readonly StackPanel _audio = new();
    private readonly StackPanel _subtitles = new();
    private readonly Grid _columns = new() { ColumnSpacing = 8 };
    private bool? _isOneColumn;

    public TracksPanel(PlayerModel model, Action addFile) : base(model, addFile)
    {
        _model = model;
        _columns.Children.Add(_audio);
        _columns.Children.Add(_subtitles);
        Children.Add(_columns);
        Refresh();
    }

    public override string Title => "Audio and subtitles";

    public override double WidthIn(double area)
    {
        var one = area < OneColumnUnder;
        if (one != _isOneColumn)
        {
            _isOneColumn = one;
            _columns.ColumnDefinitions = new ColumnDefinitions(one ? "*" : "*,*");
            _columns.RowDefinitions = new RowDefinitions(one ? "Auto,Auto" : "Auto");
            Grid.SetColumn(_subtitles, one ? 0 : 1);
            Grid.SetRow(_subtitles, one ? 1 : 0);
            _subtitles.Margin = new Avalonia.Thickness(0, one ? 10 : 0, 0, 0);
        }

        return one ? 300 : 560;
    }

    protected override void Fill()
    {
        _audio.Children.Clear();
        _audio.Children.Add(Header("Audio"));
        _audio.Children.Add(List(Audio(stays: true)));
        _audio.Children.Add(Rule());
        _audio.Children.Add(new PanelStepper("Delay", "audio delay", () => _model.Tuning.AudioDelayS, _model.SetAudioDelay, 0.1, 0, Seconds));
        _audio.Children.Add(new PanelStepper("Volume boost", "volume boost", () => _model.Settings.VolumeBoost,
            v => _model.SetVolumeBoost((int)Math.Round(v)), PlayerModel.BoostStep, 100, Percent));
        _audio.Children.Add(new PanelRow(RowKind.Switch, () => new RowLook("Reduce loud sounds", IsOn: _model.Settings.ReduceLoudSounds),
            () => _model.SetReduceLoudSounds(!_model.Settings.ReduceLoudSounds)));

        var rows = Subtitles(stays: true).ToList();
        _subtitles.Children.Clear();
        _subtitles.Children.Add(Header("Subtitles"));
        _subtitles.Children.Add(rows.Count > 0 ? List(rows) : NoSubtitles());
        _subtitles.Children.Add(AddFile());
        if (rows.Count == 0) return;
        _subtitles.Children.Add(Rule());
        if (_model.Subtitle is null)
        {
            _subtitles.Children.Add(new PanelRow(RowKind.Switch, () => new RowLook("Show after skipping back", IsOn: _model.Settings.SubtitlesAfterSkip),
                () => _model.SetSubtitlesAfterSkip(!_model.Settings.SubtitlesAfterSkip)));
            return;
        }

        _subtitles.Children.Add(new PanelStepper("Delay", "subtitle delay", () => _model.Tuning.SubtitleDelayS, _model.SetSubtitleDelay, 0.1, 0, Seconds));
        _subtitles.Children.Add(new PanelStepper("Size", "subtitle size", () => _model.Settings.SubtitleScale * 100,
            v => _model.SetSubtitleScale(v / 100), 10, 100, Percent));
        _subtitles.Children.Add(new PanelStepper("Position", "subtitle position", () => _model.Settings.SubtitlePosition,
            v => _model.SetSubtitlePosition((int)Math.Round(v)), 5, 100, Percent));
    }

    private static TextBlock Header(string text) => new() { Text = text, Classes = { "filmHeader" } };

    // Five rows, and the start of the sixth would show that there are more.
    private static ScrollViewer List(IEnumerable<Control> rows)
    {
        var list = new StackPanel();
        list.Children.AddRange(rows);
        return new ScrollViewer { MaxHeight = 176, Content = list };
    }

    private static string Seconds(double value) =>
        string.Create(CultureInfo.InvariantCulture, $"{(value < 0 ? "−" : "")}{Math.Abs(value):0.0} s");

    private static string Percent(double value) => string.Create(CultureInfo.InvariantCulture, $"{value:0}%");
}
