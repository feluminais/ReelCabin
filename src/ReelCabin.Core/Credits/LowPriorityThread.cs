using System.Runtime.InteropServices;

namespace ReelCabin.Core.Credits;

/// <summary>
/// Runs work on a thread that Windows gives the processor and the disks last (background processing mode), so a read
/// waits for whatever else the PC does.
/// </summary>
internal static partial class LowPriorityThread
{
    private const int BackgroundBegin = 0x00010000;

    public static Task<T> Run<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        // The mode ends with the thread. A read that hangs on a lost network folder doesn't keep the app from closing.
        new Thread(() =>
        {
            if (OperatingSystem.IsWindows()) SetThreadPriority(GetCurrentThread(), BackgroundBegin);
            try
            {
                done.SetResult(work());
            }
            catch (Exception e)
            {
                done.SetException(e);
            }
        }) { IsBackground = true, Name = "Credits" }.Start();
        return done.Task;
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentThread();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetThreadPriority(nint thread, int priority);
}
