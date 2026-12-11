using ReelCabin.Core.Activity;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop;

/// <summary>A yes or no answer, and whether "Don't ask again" was ticked.</summary>
public sealed record AskedAnswer(bool Yes, bool DontAskAgain = false);

/// <summary>Opens a title's page on another site in the browser, asking first until a Yes came with "Don't ask again".</summary>
/// <param name="settings">Where that is kept (<see cref="AppSettings.SkippedQuestions"/>).</param>
/// <param name="ask">Asks the question, with the address under it.</param>
/// <param name="open">Opens the address.</param>
/// <param name="hub">Told when the browser can't be started or the answer can't be saved.</param>
public sealed class SiteOpener(SettingsStore settings, Func<string, string, Task<AskedAnswer>> ask, Action<string> open, ActivityHub hub)
{
    /// <param name="title">The title the page is about.</param>
    /// <param name="site">The site's name, "IMDb".</param>
    /// <param name="url">The page.</param>
    public async Task OpenAsync(string title, string site, string url)
    {
        if (!await Task.Run(() => settings.Load().SkippedQuestions.HasFlag(SkippableQuestions.OpenSite)))
        {
            var answer = await ask($"Open \"{title}\" on {site}?", url);
            if (!answer.Yes) return;
            if (answer.DontAskAgain) await SkipAsync();
        }

        try
        {
            open(url);
        }
        catch (Exception e)
        {
            hub.Log(ActivityLevel.Error, $"Couldn't open the browser: {e.Message}");
        }
    }

    // The page still opens when this can't be saved: the question just comes back next time.
    private async Task SkipAsync()
    {
        try
        {
            await Task.Run(() => settings.Update(s => s with { SkippedQuestions = s.SkippedQuestions | SkippableQuestions.OpenSite }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            hub.Log(ActivityLevel.Error, $"Couldn't save settings: {e.Message}", "Make sure you can write to the ReelCabin data folder.");
        }
    }
}
