using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using ReelCabin.Core.Remote;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Player.Panels;

/// <summary>The qualities a film from another PC can be had in, and what the connection carries. Its numbers move only while it is open.</summary>
internal sealed class QualityPanel : FilmPanel
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(1);

    private readonly PlayerModel _model;
    private readonly UiTimer _next;
    private readonly TextBlock _numbers = new() { Classes = { "filmMeta" }, VerticalAlignment = VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
    private readonly Button _test = new() { Classes = { "filmSmall" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _warning = new() { Classes = { "filmWarning" }, IsVisible = false };
    private Action? _cancelTest;
    private bool _isClosed;

    // Shown in place of what arrives, from a test until the panel closes.
    private bool _hasTested;

    public QualityPanel(PlayerModel model)
    {
        _model = model;
        _next = new UiTimer(model.Parts.Time, () => _ = AskAsync());
        _test.Click += (_, _) => _ = TestAsync();
        AutomationProperties.SetLiveSetting(_warning, AutomationLiveSetting.Assertive);
        AddHeader(Title);
        DockPanel.SetDock(_test, Dock.Right);
        Children.Add(new DockPanel { Margin = new Thickness(8, 0, 8, 8), HorizontalSpacing = 12, MinHeight = 28, Children = { _test, _numbers } });
        Children.Add(_warning);
        Children.Add(Row(QualityPick.Auto, "Auto", menu => menu.Picked == QualityPick.Auto
            ? menu.Changing ? null : PlayerModel.HeightOf(menu, menu.Playing)
            : menu.Recommended is { } best ? PlayerModel.HeightOf(menu, best) : null));
        if (model.Quality is { } offered)
        {
            Children.Add(Row(QualityPick.Original, "Original", menu => MediaInfoViewModel.FormatBitRate(menu.Offer.SourceBitsPerSecond)));
            foreach (var choice in offered.Offer.Choices) Children.Add(Row(choice.Id, choice.Id, _ => MediaInfoViewModel.FormatBitRate(choice.BitsPerSecond)));
        }

        ShowTest();
        _ = AskAsync();
    }

    public override string Title => "Quality";

    public override double WidthIn(double area) => 340;

    public override void OnClosed()
    {
        _isClosed = true;
        _next.Stop();
        _cancelTest?.Invoke();
    }

    private PanelRow Row(string id, string name, Func<QualityMenu, string?> meta) => Choice(
        () => _model.Quality is { } menu
            ? new RowLook(name, meta(menu), menu.Picked == id) { Mark = menu.Recommended == id ? "Recommended" : null }
            : new RowLook(name),
        () => _ = PickAsync(id), stays: true);

    private async Task PickAsync(string id)
    {
        Warn(null);
        if (await _model.PickQualityAsync(id) is not { } problem) return;
        if (_isClosed) _model.SayQuality(problem);
        else Warn(problem);
    }

    private async Task TestAsync()
    {
        if (_cancelTest is { } cancel)
        {
            cancel();
            return;
        }

        Warn(null);
        using var stop = new CancellationTokenSource();
        _cancelTest = stop.Cancel;
        ShowTest();
        var problem = await _model.TestSpeedAsync(stop.Token);
        _cancelTest = null;
        if (_isClosed) return;
        if (!stop.IsCancellationRequested)
        {
            _hasTested = problem is null;
            Warn(problem);
        }

        ShowTest();
        await AskAsync();
    }

    private void ShowTest()
    {
        _test.Content = _cancelTest is null ? "Test speed" : "Cancel";
        if (_cancelTest is not null) _numbers.Text = "Testing…";
    }

    private void Warn(string? problem)
    {
        _warning.Text = problem;
        _warning.IsVisible = problem is not null;
    }

    private async Task AskAsync()
    {
        if (_isClosed || _cancelTest is not null) return;
        if (_hasTested && _model.Quality?.Speed is { } speed)
        {
            _next.Stop();
            AutomationProperties.SetLiveSetting(_numbers, AutomationLiveSetting.Polite); // asked for, unlike the numbers of each second
            _numbers.Text = string.Create(CultureInfo.InvariantCulture, $"{MediaInfoViewModel.FormatBitRate(speed.BitsPerSecond)} · {speed.Delay.TotalMilliseconds:0} ms");
            return;
        }

        if (_model is { IsOpen: true, Player: { } player })
        {
            var stats = await player.StatsAsync();
            if (_isClosed || _cancelTest is not null || _hasTested || _model.Player != player) return;
            var rate = (stats.VideoBitsPerSecond ?? 0) + (stats.AudioBitsPerSecond ?? 0);
            var buffer = string.Create(CultureInfo.InvariantCulture, $"Buffer {player.Feed.AheadS:0} s");
            _numbers.Text = rate > 0 ? $"{MediaInfoViewModel.FormatBitRate(rate)} · {buffer}" : buffer;
        }

        _next.Start(Every);
    }
}
