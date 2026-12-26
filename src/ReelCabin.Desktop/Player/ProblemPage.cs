using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace ReelCabin.Desktop.Player;

/// <summary>What stands in place of a film that can't go on.</summary>
internal sealed class ProblemPage : StackPanel
{
    private readonly TextBlock _title = new() { Classes = { "filmHeading" }, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly TextBlock _step = new() { FontSize = 14, Opacity = 0.8, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };

    public ProblemPage(Action retry, Action<Button> openElsewhere)
    {
        MaxWidth = 420;
        Margin = new Avalonia.Thickness(16);
        Spacing = 6;
        Retry = new Button { Content = "Retry", Classes = { "accent" } };
        Retry.Click += (_, _) => retry();
        Elsewhere = new Button { Content = "Open in another player" };
        Elsewhere.Click += (_, _) => openElsewhere(Elsewhere);
        AutomationProperties.SetLiveSetting(_title, AutomationLiveSetting.Assertive);
        Children.AddRange([_title, _step, new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 8,
            Margin = new Avalonia.Thickness(0, 12, 0, 0),
            Children = { Retry, Elsewhere },
        }]);
    }

    public Button Retry { get; }

    public Button Elsewhere { get; }

    public void Show(FilmProblem problem, bool canRetry, bool canOpenElsewhere)
    {
        _title.Text = problem.Title;
        _step.Text = problem.Step;
        _step.IsVisible = problem.Step is not null;
        Retry.IsVisible = canRetry;
        Elsewhere.IsVisible = canOpenElsewhere;
        Elsewhere.Classes.Set("accent", !canRetry); // the one thing to do here
    }
}
