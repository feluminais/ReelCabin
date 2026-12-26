using Avalonia.Controls;
using ReelCabin.Desktop.Player.Panels;

namespace ReelCabin.Desktop.Player;

// What stands in the middle in place of the film.
public partial class PlayerView
{
    private ProblemPage? _problem;

    private void ShowProblem(FilmProblem? problem)
    {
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

    private IEnumerable<Control> CentreStops() => _problem is { IsVisible: true } problem ? [problem.Retry, problem.Elsewhere] : [];

    private IEnumerable<Control> SideStops() => [];

    private void ShowLobby(bool on)
    {
    }

    private void UpdateCard()
    {
    }

    private void OnMini(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => ToMini();

    private void ToMini()
    {
    }

    private void OnChat(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
    }

    private void ToggleInfo() => _showsInfo = !_showsInfo;
}
