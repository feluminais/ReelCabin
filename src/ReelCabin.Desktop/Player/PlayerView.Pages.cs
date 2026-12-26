using Avalonia;
using Avalonia.Controls;
using ReelCabin.Desktop.Player.Panels;

namespace ReelCabin.Desktop.Player;

// What stands in the middle in place of the film.
public partial class PlayerView
{
    private const double NewsTop = 52;

    private ProblemPage? _problem;
    private FilmProblem? _problemRead;
    private NextCard? _card;
    private Fade? _cardFade;
    private FilmInfo? _info;

    private void ShowProblem(FilmProblem? problem)
    {
        if (problem is not null && problem != _problemRead) Heard.Say(problem.Step is { } step ? $"{problem.Title}. {step}" : problem.Title, atOnce: true);
        _problemRead = problem;
        if (_showsInfo)
        {
            if (problem is null) _info!.Start();
            else _info!.Stop();
        }

        if (problem is null)
        {
            if (_problem is { } shown) shown.IsVisible = false;
            return;
        }

        if (_problem is null)
        {
            _problem = new ProblemPage(() => _ = _model?.RetryAsync(), OpenElsewhere);
            Centre.Children.Add(_problem);
        }

        _problem.IsVisible = true;
        _problem.Show(problem, problem.CanRetry && _model!.CanPlayAgain, _model!.OtherPlayers.Count > 0 && _model.CanPlayAgain && !_model.InRoom);
    }

    private void OpenElsewhere(Button opener)
    {
        if (_model is { } model) TogglePanel(opener, m => ChoicePanel.Players(m, m.OtherPlayers, CloseIt));
    }

    private IEnumerable<Control> CentreStops() =>
        _problem is { IsVisible: true } problem ? [problem.Retry, problem.Elsewhere] : _lobby?.Stops ?? [];

    private IEnumerable<Control> CardStops() => _card is { IsVisible: true } card ? [card.Press] : [];

    // On its own while it is new, and with the controls after that. It stays where it is when they come, so it can be aimed at.
    private void UpdateCard()
    {
        if (_model is not { } model) return;
        var on = model.CardIsDue && (model.CardIsNew || _controls == Controls.Shown);
        if (on && _card is null)
        {
            _card = new NextCard(model) { IsVisible = false };
            Area.Children.Insert(Area.Children.IndexOf(News), _card);
            _cardFade = new Fade(_card, model.Parts.Time);
        }

        if (on) _card!.Refresh();
        _cardFade?.Set(on);
        PlaceBubbles();
        if (_showsInfo) PlaceNews();
    }

    private void PutCardAway()
    {
        _cardFade?.Snap(false);
        _card?.Forget();
    }

    private void OnMini(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => ToMini();

    private void ToMini()
    {
        if (_model is not { Problem: null, IsBeforeStart: false }) return;
        ClosePanel();
        MiniRequested?.Invoke();
    }

    private void ToggleInfo()
    {
        if (_model is not { } model) return;
        _showsInfo = !_showsInfo;
        if (_showsInfo && _info is null)
        {
            _info = new FilmInfo(model);
            _info.SizeChanged += (_, _) => PlaceNews();
            News.PropertyChanged += (_, e) =>
            {
                if (_showsInfo && e.Property == IsVisibleProperty) PlaceNews();
            };
            Area.Children.Insert(Area.Children.IndexOf(News), _info);
        }

        if (_showsInfo) _info!.Start();
        else _info?.Stop();
        PlaceNews();
    }

    // The news is in the middle of the same line. In a narrow window it goes below the info, or takes its place when the card is there.
    private void PlaceNews()
    {
        var top = NewsTop;
        if (_info is { } info)
        {
            News.Measure(Area.Bounds.Size);
            var meet = info.IsVisible && News.IsVisible && (Area.Bounds.Width - News.DesiredSize.Width) / 2 < info.Bounds.Right;
            var below = info.Bounds.Bottom + 4;
            var isTaken = _card is { IsVisible: true } card && below + News.DesiredSize.Height - News.Margin.Top > card.Bounds.Top;
            info.Opacity = meet && isTaken ? 0 : 1;
            if (meet && !isTaken) top = below;
        }

        if (News.Margin.Top != top) News.Margin = new Thickness(8, top, 8, 0);
    }
}
