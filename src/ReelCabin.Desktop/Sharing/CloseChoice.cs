using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.Sharing;

/// <summary>The close question's answer, and whether "Don't ask again" was ticked.</summary>
public sealed record CloseAnswer(QuitAction Action, bool DontAskAgain = false);

/// <summary>
/// The questions closing asks while sharing is on, skipped once "Don't ask again" saved an answer
/// (<see cref="SharingSettings.CloseWindow"/>). The Sharing page sets it back to asking.
/// </summary>
/// <param name="settings">Where the saved answer is kept.</param>
/// <param name="ask">Asks the close question with Cancel, Quit and Hide to tray.</param>
/// <param name="confirm">Asks the tray menu's Quit question. True to quit.</param>
public sealed class CloseChoice(SettingsStore settings, Func<string, Task<CloseAnswer>> ask, Func<string, Task<bool>> confirm)
{
    /// <summary>For the window's close button: the saved answer, or the owner's.</summary>
    public async Task<QuitAction> AskOnCloseAsync(string question)
    {
        switch (await SavedAsync())
        {
            case CloseWhileSharing.HideToTray: return QuitAction.HideToTray;
            case CloseWhileSharing.Quit: return QuitAction.Quit;
        }

        var answer = await ask(question);
        var keep = answer.Action switch
        {
            QuitAction.HideToTray => CloseWhileSharing.HideToTray,
            QuitAction.Quit => CloseWhileSharing.Quit,
            _ => CloseWhileSharing.Ask,
        };
        if (answer.DontAskAgain && keep != CloseWhileSharing.Ask) await SaveAsync(keep);
        return answer.Action;
    }

    /// <summary>For the tray menu's Quit: a saved Quit goes ahead without asking.</summary>
    public async Task<bool> ConfirmQuitAsync(string question) =>
        await SavedAsync() == CloseWhileSharing.Quit || await confirm(question);

    private Task<CloseWhileSharing> SavedAsync() => Task.Run(() => settings.Load().Sharing.CloseWindow);

    // The answer still applies to this close when it can't be saved: the question just comes back next time.
    private async Task SaveAsync(CloseWhileSharing keep)
    {
        try
        {
            await Task.Run(() => settings.Update(s => s with { Sharing = s.Sharing with { CloseWindow = keep } }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"Couldn't save the close choice: {ex}");
        }
    }
}
