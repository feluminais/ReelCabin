using System.Globalization;
using Avalonia.Controls;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.Player.Panels;

/// <summary>Audio on the left, subtitles on the right, and how each of them plays.</summary>
internal sealed class TracksPanel : FilmPanel
{
    private const double OneColumnUnder = 600;

    private readonly PlayerModel _model;
    private readonly Action _addFile;
    private readonly StackPanel _audio = new();
    private readonly StackPanel _subtitles = new();
    private readonly Grid _columns = new() { ColumnSpacing = 8 };
    private bool? _isOneColumn;
    private object? _shape;

    public TracksPanel(PlayerModel model, Action addFile)
    {
        (_model, _addFile) = (model, addFile);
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

    // Another list of tracks makes other rows. A pick only moves the check.
    public override void Refresh()
    {
        var shape = (string.Join(',', _model.AudioTracks.Concat(_model.SubtitleTracks).Select(t => $"{t.Kind}{t.Id}")), _model.Subtitle is not null);
        if (!shape.Equals(_shape))
        {
            _shape = shape;
            Fill();
        }
        else
        {
            base.Refresh();
        }
    }

    private void Fill()
    {
        _audio.Children.Clear();
        _audio.Children.Add(Header("Audio"));
        _audio.Children.Add(List(_model.AudioTracks.Select(track => Track(track, () => _model.Audio?.Id == track.Id, () => _model.PickAudio(track)))));
        _audio.Children.Add(Rule());
        _audio.Children.Add(new PanelStepper("Delay", "audio delay", () => _model.Tuning.AudioDelayS, _model.SetAudioDelay, 0.1, 0, Seconds));
        _audio.Children.Add(new PanelStepper("Volume boost", "volume boost", () => _model.Settings.VolumeBoost,
            v => _model.SetVolumeBoost((int)Math.Round(v)), PlayerModel.BoostStep, 100, Percent));
        _audio.Children.Add(new PanelRow(RowKind.Switch, () => new RowLook("Reduce loud sounds", IsOn: _model.Settings.ReduceLoudSounds),
            () => _model.SetReduceLoudSounds(!_model.Settings.ReduceLoudSounds)));

        var tracks = _model.SubtitleTracks;
        _subtitles.Children.Clear();
        _subtitles.Children.Add(Header("Subtitles"));
        if (tracks.Count == 0)
        {
            _subtitles.Children.Add(new TextBlock { Text = "No subtitles in this file", Classes = { "filmMeta", "filmLine" } });
        }
        else
        {
            var off = Choice(() => new RowLook("Off", IsOn: _model.Subtitle is null), () => _model.PickSubtitle(null), stays: true);
            _subtitles.Children.Add(List(tracks.Select(track => Track(track, () => _model.Subtitle?.Id == track.Id, () => _model.PickSubtitle(track))).Prepend(off)));
        }

        _subtitles.Children.Add(new PanelRow(RowKind.Action, () => new RowLook("Add file…"), _addFile, lead: FilmIcon.Plus));
        if (tracks.Count == 0) return;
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

    private PanelRow Track(PlayerTrack track, Func<bool> isOn, Action pick)
    {
        var (name, detail) = (_model.NameOf(track), TrackNames.Detail(track));
        return Choice(() => new RowLook(name, detail, isOn()), pick, stays: true);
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
