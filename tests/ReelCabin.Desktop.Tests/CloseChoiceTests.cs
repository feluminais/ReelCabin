using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Sharing;

namespace ReelCabin.Desktop.Tests;

/// <summary>"Don't ask again" in the close question: what it saves, and which questions it skips afterwards.</summary>
public sealed class CloseChoiceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-close-choice-").FullName;
    private readonly SettingsStore _settings;
    private CloseAnswer _answer = new(QuitAction.Cancel);
    private int _asked;
    private int _confirmed;

    public CloseChoiceTests() => _settings = new SettingsStore(Path.Combine(_dir, "settings.json"));

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private CloseChoice Choice() => new(
        _settings,
        _ =>
        {
            _asked++;
            return Task.FromResult(_answer);
        },
        _ =>
        {
            _confirmed++;
            return Task.FromResult(false);
        });

    [Theory]
    [InlineData(QuitAction.HideToTray, CloseWhileSharing.HideToTray)]
    [InlineData(QuitAction.Quit, CloseWhileSharing.Quit)]
    public async Task DontAskAgain_SavesTheAnswer_AndSkipsTheQuestionAfterwards(QuitAction action, CloseWhileSharing saved)
    {
        var choice = Choice();
        _answer = new CloseAnswer(action, DontAskAgain: true);

        Assert.Equal(action, await choice.AskOnCloseAsync("Quit?"));
        Assert.Equal(saved, _settings.Load().Sharing.CloseWindow);

        _answer = new CloseAnswer(QuitAction.Cancel);
        Assert.Equal(action, await choice.AskOnCloseAsync("Quit?"));
        Assert.Equal(1, _asked);
    }

    [Fact]
    public async Task WithoutTheTick_NothingIsSaved()
    {
        _answer = new CloseAnswer(QuitAction.HideToTray);

        await Choice().AskOnCloseAsync("Quit?");

        Assert.Equal(CloseWhileSharing.Ask, _settings.Load().Sharing.CloseWindow);
    }

    [Fact]
    public async Task Cancel_IsNeverSaved_EvenTicked()
    {
        _answer = new CloseAnswer(QuitAction.Cancel, DontAskAgain: true);

        Assert.Equal(QuitAction.Cancel, await Choice().AskOnCloseAsync("Quit?"));
        Assert.Equal(CloseWhileSharing.Ask, _settings.Load().Sharing.CloseWindow);
    }

    [Fact]
    public async Task TrayQuit_GoesAheadUnasked_OnlyWhenQuitWasSaved()
    {
        var choice = Choice();

        Assert.False(await choice.ConfirmQuitAsync("Quit?"));
        _settings.Update(s => s with { Sharing = s.Sharing with { CloseWindow = CloseWhileSharing.HideToTray } });
        Assert.False(await choice.ConfirmQuitAsync("Quit?"));
        Assert.Equal(2, _confirmed);

        _settings.Update(s => s with { Sharing = s.Sharing with { CloseWindow = CloseWhileSharing.Quit } });
        Assert.True(await choice.ConfirmQuitAsync("Quit?"));
        Assert.Equal(2, _confirmed);
    }
}
