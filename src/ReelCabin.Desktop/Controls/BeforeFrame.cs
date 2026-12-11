using Avalonia.Threading;

namespace ReelCabin.Desktop.Controls;

/// <summary>
/// Posts work that changes what a view looks like (where it is scrolled to, a size worked out from its layout) so it
/// runs before the frame that shows the view. <see cref="DispatcherPriority.Loaded"/> is below the render job, so work
/// posted there runs after that frame: the view is drawn once without the change and then jumps. The work calls
/// <c>UpdateLayout()</c> itself when it needs sizes, since no layout pass has run yet. A focus move changes nothing
/// that is drawn before it and can stay at Loaded.
/// </summary>
internal static class BeforeFrame
{
    public static void Post(Action work) => Dispatcher.UIThread.Post(work, DispatcherPriority.Render);
}
