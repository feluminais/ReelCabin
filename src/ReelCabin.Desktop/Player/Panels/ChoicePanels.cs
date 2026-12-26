using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Player.Panels;

/// <summary>A short list to choose from: speeds, fits, the sleep timer, other players.</summary>
internal sealed class ChoicePanel : FilmPanel
{
    private readonly double _width;

    public ChoicePanel(string title, double width, bool hasTitle = true)
    {
        (Title, _width, HasTitle) = (title, width, hasTitle);
    }

    public override string Title { get; }

    private bool HasTitle { get; }

    public override double WidthIn(double area) => _width;

    public ChoicePanel With(IEnumerable<(Func<RowLook> Look, Action Pick)> choices, RowKind kind = RowKind.Choice)
    {
        if (HasTitle) AddHeader(Title);
        foreach (var (look, pick) in choices)
        {
            Children.Add(kind == RowKind.Choice ? Choice(look, pick) : new PanelRow(kind, look, () =>
            {
                pick();
                Close();
            }));
        }

        return this;
    }

    public static ChoicePanel Speeds(PlayerModel model, Action close, Action? back = null) =>
        new ChoicePanel("Speed", 180) { Close = close, GoBack = back }.With(PlayerRules.Speeds.Select(speed => (
            (Func<RowLook>)(() => new RowLook(PlayerModel.SpeedText(speed), IsOn: Math.Abs(model.Tuning.Speed - speed) < 0.001)),
            (Action)(() => model.SetSpeed(speed)))));

    public static ChoicePanel Fits(PlayerModel model, Action close, Action back) =>
        new ChoicePanel("Picture", 270) { Close = close, GoBack = back }.With(Enum.GetValues<VideoFit>().Select(fit => (
            (Func<RowLook>)(() => new RowLook(fit.ToString(), IsOn: model.Tuning.Fit == fit)), (Action)(() => model.SetFit(fit)))));

    public static ChoicePanel SleepTimes(PlayerModel model, Action close, Action back) =>
        new ChoicePanel("Sleep timer", 270) { Close = close, GoBack = back }.With(SleepChoice.All.Select(choice => (
            (Func<RowLook>)(() => new RowLook(choice.Text(model.IsEpisode), IsOn: model.Sleep == choice)), (Action)(() => model.Sleep = choice))));

    public static ChoicePanel Players(PlayerModel model, IReadOnlyList<PlayerChoice> players, Action close, Action? back = null) =>
        new ChoicePanel("Open in another player", back is null ? 220 : 270, hasTitle: back is not null) { Close = close, GoBack = back }.With(
            players.Select(player => ((Func<RowLook>)(() => new RowLook(player.Name)), (Action)(() => model.PlayIn(player.Id)))), RowKind.Action);
}

/// <summary>
/// A list that can be long: chapters, or the episodes of a show with hundreds of them. Its rows are made as they come into view,
/// all as high as each other, so the place of every one is known.
/// </summary>
internal abstract class LongPanel<T> : FilmPanel
{
    private const double HeaderHeight = 32;

    private readonly double _rowHeight;
    private readonly ItemsControl _list;

    protected LongPanel(double rowHeight)
    {
        _rowHeight = rowHeight;
        _list = new ItemsControl { ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()) };
    }

    protected IReadOnlyList<T> Items { get; private set; } = [];

    /// <summary>What plays now.</summary>
    protected abstract int Current { get; }

    protected abstract Control RowOf(T item);

    protected virtual bool TakesFocus(T item) => true;

    protected void Fill(string? header, IReadOnlyList<T> items)
    {
        Items = items;
        if (header is not null) AddHeader(header);
        _list.ItemTemplate = new FuncDataTemplate<T>((item, _) =>
        {
            if (item is null) return null;
            var row = RowOf(item);
            row.Height = _rowHeight;
            return row;
        });
        _list.ItemsSource = items;
        Children.Add(_list);
    }

    public override double StartAt(double height) =>
        Current < 0 ? 0 : Math.Max(0, (Children.Count > 1 ? HeaderHeight : 0) + (Current + 0.5) * _rowHeight - height / 2);

    public override Control? FirstStop => Realized(Math.Max(0, Current)) ?? base.FirstStop;

    public override void MoveFocus(Control? from, FocusMove move, bool wraps)
    {
        var at = Items.Index().FirstOrDefault(i => ReferenceEquals(Realized(i.Index), from), (-1, default!)).Index;
        if (from is null || at < 0)
        {
            // The header, which is the way back, or nothing yet.
            var first = move == FocusMove.Previous ? -1 : Step(-1, 1);
            if (from is null) first = Math.Max(0, Current);
            Go(first);
            return;
        }

        var next = move switch
        {
            FocusMove.First => Step(-1, 1),
            FocusMove.Last => Step(Items.Count, -1),
            FocusMove.Next => Step(at, 1),
            _ => Step(at, -1),
        };
        if (next < 0 && move == FocusMove.Previous && GoBack is not null) Children[0].Focus(NavigationMethod.Directional);
        else if (next < 0 && wraps) Go(move == FocusMove.Previous ? Step(Items.Count, -1) : Step(-1, 1));
        else Go(next);

        int Step(int start, int by)
        {
            for (var i = start + by; i >= 0 && i < Items.Count; i += by)
            {
                if (TakesFocus(Items[i])) return i;
            }

            return -1;
        }
    }

    private void Go(int index)
    {
        if (index < 0) return;
        _list.ScrollIntoView(index);
        UpdateLayout();
        Realized(index)?.Focus(NavigationMethod.Directional);
    }

    private Control? Realized(int index) =>
        _list.ContainerFromIndex(index)?.GetVisualDescendants().OfType<PanelRow>().FirstOrDefault();
}

internal sealed class ChaptersPanel : LongPanel<FilmMark>
{
    private readonly PlayerModel _model;

    public ChaptersPanel(PlayerModel model) : base(34)
    {
        _model = model;
    }

    public override string Title => "Chapters";

    protected override int Current => _model.ChapterAt;

    public ChaptersPanel Filled()
    {
        Fill(Title, _model.Chapters);
        return this;
    }

    public override double WidthIn(double area) => 320;

    protected override Control RowOf(FilmMark chapter)
    {
        var index = Items.ToList().IndexOf(chapter);
        return Choice(() => new RowLook(chapter.Name ?? "", FilmTime.Text(TimeSpan.FromSeconds(chapter.TimeS), _model.Duration), _model.ChapterAt == index),
            () => _model.SeekTo(TimeSpan.FromSeconds(chapter.TimeS)));
    }
}

/// <summary>Every episode of the show, with the seasons' names between them.</summary>
internal sealed class EpisodesPanel : LongPanel<object>
{
    private readonly PlayerModel _model;

    public EpisodesPanel(PlayerModel model) : base(40)
    {
        _model = model;
    }

    public override string Title => "Episodes";

    protected override int Current => _model.Facts is { Current: >= 0 } facts ? Items.ToList().IndexOf(facts.Episodes[facts.Current]) : -1;

    public EpisodesPanel Filled()
    {
        var episodes = _model.Facts?.Episodes ?? [];
        Fill(null, episodes.GroupBy(e => e.Season).SelectMany(season => season.Cast<object>().Prepend(season.Key)).ToList());
        return this;
    }

    public override double WidthIn(double area) => 360;

    protected override bool TakesFocus(object item) => item is FilmEpisode;

    protected override Control RowOf(object item) => item is FilmEpisode episode
        ? Choice(() => new RowLook(episode.Name.Length > 0 ? episode.Name : episode.Tag, episode.Watched ? "Watched" : null, IsCurrent(episode)),
            () => _model.PlayEpisode(episode), number: episode.Number.ToString(System.Globalization.CultureInfo.InvariantCulture))
        : new TextBlock { Text = (string)item, Classes = { "filmHeader" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };

    private bool IsCurrent(FilmEpisode episode) => _model.Facts is { Current: >= 0 } facts && ReferenceEquals(facts.Episodes[facts.Current], episode);
}
