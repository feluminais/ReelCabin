using System.Runtime.CompilerServices;
using Avalonia.Headless;
using Avalonia.Threading;

namespace ReelCabin.Desktop.Tests.Support;

/// <summary>Helpers for tests that wait on work the view models do on the thread pool.</summary>
internal static class Ui
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    public static void Flush() => Dispatcher.UIThread.RunJobs();

    public static Task WaitForFramesUntil(
        Func<bool> done, [CallerArgumentExpression(nameof(done))] string expression = "") => WaitUntil(() =>
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        return done();
    }, expression: expression);

    /// <summary>Pumps the UI thread until <paramref name="done"/> holds, so queued results get applied.</summary>
    public static Task WaitUntil(
        Func<bool> done, TimeSpan? limit = null, [CallerArgumentExpression(nameof(done))] string expression = "")
    {
        // No pump before the first check, so a test off the UI thread still passes when the condition already holds.
        var pump = false;
        return Wait.UntilAsync(() =>
        {
            if (pump) Flush();
            pump = true;
            return done();
        }, limit ?? Limit, expression: expression);
    }
}
