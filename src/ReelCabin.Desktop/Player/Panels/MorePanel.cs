using ReelCabin.Core.Players.BuiltIn;

namespace ReelCabin.Desktop.Player.Panels;

/// <summary>What the "More" panel opens or does outside itself.</summary>
internal sealed record MoreActions(
    Action Audio, Action Subtitles, Action Speed, Action Episodes, Action Chapters, Action Picture, Action Sleep, Action OtherPlayers,
    Action Mini, Action ToggleInfo, Action RoomWindow)
{
    /// <summary>The controls that have no room in the row now.</summary>
    public required Func<(bool Speed, bool Episodes, bool Mini)> Missing { get; init; }

    public required Func<bool> IsInfoOn { get; init; }
}

/// <summary>
/// What a right-click opens, and the last button of the row: the tracks, the controls that didn't fit in the row, and what is wanted
/// once an evening.
/// </summary>
internal sealed class MorePanel : FilmPanel
{
    private readonly PlayerModel _model;
    private readonly MoreActions _do;
    private object? _shape;

    public MorePanel(PlayerModel model, MoreActions actions)
    {
        (_model, _do) = (model, actions);
        Refresh();
    }

    public override string Title => "More";

    public override double WidthIn(double area) => 270;

    // The rows depend on the film's tracks, on the room in the row and on what is known of the film.
    public override void Refresh()
    {
        var missing = _do.Missing();
        var credits = _model.Parts.Credits is not null && _model.Facts is not null && _model.IsOpen;
        var canSwitchAudio = _model.IsOpen && _model.AudioTracks.Count > 1;
        var shape = (_model.IsOpen, canSwitchAudio, missing, _model.Chapters.Count > 0, credits, _model.InRoom, _model.OtherPlayers.Count > 0);
        if (shape.Equals(_shape))
        {
            base.Refresh();
            return;
        }

        _shape = shape;
        Children.Clear();
        if (canSwitchAudio) Way(() => new RowLook("Audio", _model.Audio is { } heard ? _model.NameOf(heard) : null), _do.Audio);
        if (_model.IsOpen)
        {
            Way(() => new RowLook("Subtitles", _model.Subtitle is { } read ? _model.NameOf(read) : _model.SubtitleTracks.Count == 0 ? "None" : "Off"),
                _do.Subtitles);
        }

        if (missing.Speed && !_model.InRoom)
            Way(() => new RowLook("Speed", PlayerModel.SpeedText(_model.Tuning.Speed)), _do.Speed);
        if (missing.Episodes) Way(() => new RowLook("Episodes"), _do.Episodes);
        if (missing.Mini) Act(() => new RowLook("Mini player"), _do.Mini);
        if (Children.Count > 0) Children.Add(Rule());

        if (_model.Chapters.Count > 0) Way(() => new RowLook("Chapters"), _do.Chapters);
        Way(() => new RowLook("Picture", _model.Tuning.Fit.ToString()), _do.Picture);
        Way(() => new RowLook("Sleep timer", _model.Sleep.Text), _do.Sleep);
        Children.Add(new PanelRow(RowKind.Switch, () => new RowLook("Playback info", IsOn: _do.IsInfoOn()), _do.ToggleInfo));
        if (credits)
        {
            Act(() => new RowLook(_model.Facts?.HasOwnCredits == true ? "Reset credits time" : "Credits start here"),
                () => _ = _model.SetCreditsAsync(_model.Facts?.HasOwnCredits == true ? null : _model.Position.TotalSeconds));
        }

        if (_model.InRoom)
        {
            Children.Add(Rule());
            Act(() => new RowLook("Watch together window"), _do.RoomWindow);
        }

        if (_model.InRoom || _model.OtherPlayers.Count == 0) return;
        Children.Add(Rule());
        Way(() => new RowLook("Open in another player"), _do.OtherPlayers);
    }

    private void Way(Func<RowLook> look, Action open) => Children.Add(new PanelRow(RowKind.Way, look, open, keepsText: true));

    private void Act(Func<RowLook> look, Action act) => Children.Add(new PanelRow(RowKind.Action, look, () =>
    {
        act();
        Close();
    }));
}
