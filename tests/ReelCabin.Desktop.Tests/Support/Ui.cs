using System.Diagnostics;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests.Support;

/// <summary>Helpers for tests that wait on work the view models do on the thread pool.</summary>
internal static class Ui
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(15);

    public static void Flush() => Dispatcher.UIThread.RunJobs();

    /// <summary>
    /// Brings the window to what its next frame is drawn from, and no further: the jobs that run before a frame, then
    /// the layout. A job posted at Loaded priority or lower runs after that frame is on screen, so what it puts right
    /// was seen wrong first, and it does not run here.
    /// </summary>
    public static void FirstFrame(Window window)
    {
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Render);
        window.UpdateLayout();
    }

    /// <summary>
    /// Pumps the UI thread until the page the shell opened last is the one on screen. The shell keeps the page before it
    /// there until the new page's load has landed, so a test that looks at the window right after it opened a page
    /// finds the old one.
    /// </summary>
    public static void Arrive(MainWindowViewModel shell)
    {
        var waited = Stopwatch.StartNew();
        while (!ReferenceEquals(shell.ShownPage, shell.CurrentPage))
        {
            if (waited.Elapsed > Limit) throw new TimeoutException("The page opened last did not take the screen.");

            Flush();
            Thread.Sleep(1);
        }

        Flush();
    }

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
