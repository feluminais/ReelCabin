using System.Runtime.InteropServices;
using ReelCabin.Core.Players.MpcHc;

namespace ReelCabin.Core.Players.PotPlayer;

/// <summary>
/// PotPlayer's remote-control messages, from the header of its SDK: each is sent to the player's main window as
/// <c>WM_USER</c> with the command in <c>wParam</c> and a value in <c>lParam</c>, and the answer is the result.
/// Times are in milliseconds.
/// </summary>
public static class PotApi
{
    public const int GetTotalTime = 0x5002;
    public const int GetCurrentTime = 0x5004;
    public const int SetCurrentTime = 0x5005;
    public const int GetPlayStatus = 0x5006;
    public const int SetPlayStatus = 0x5007;

    /// <summary>
    /// <c>lParam</c> is a window. The path of the file that plays comes to it as WM_COPYDATA with this command in
    /// <c>dwData</c> and UTF-8 text.
    /// </summary>
    public const int GetPlayFileName = 0x6020;

    /// <summary>What <see cref="GetPlayStatus"/> answers and <see cref="SetPlayStatus"/> takes.</summary>
    public const int Paused = 1;
    public const int Playing = 2;

    /// <summary>The window classes of the 64-bit and the 32-bit player's main window.</summary>
    public static readonly IReadOnlyList<string> WindowClasses = ["PotPlayer64", "PotPlayer"];

    /// <summary>A position for the <c>/seek=</c> switch: <c>hh:mm:ss</c>, whole seconds.</summary>
    public static string FormatSeek(TimeSpan at) =>
        FormattableString.Invariant($"{(int)at.TotalHours:00}:{at.Minutes:00}:{at.Seconds:00}");
}

/// <summary>One PotPlayer's main window, as far as a session needs it.</summary>
public interface IPotWindow : IDisposable
{
    /// <summary>The answer to one request. Null when the window is gone or does not answer in time.</summary>
    long? Ask(int command, long value = 0);

    /// <summary>The full path of the file that plays. Null when there is none or no answer came.</summary>
    Task<string?> FileAsync(CancellationToken ct);
}

/// <summary>A real PotPlayer window, found by its window class.</summary>
public sealed partial class PotWindow : IPotWindow
{
    private const uint WM_USER = 0x0400;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const uint AskTimeoutMs = 1000;
    private static readonly TimeSpan FileTimeout = TimeSpan.FromSeconds(1);

    private readonly nint _hwnd;
    private readonly Lock _gate = new();
    private MessageWindow? _replies;
    private TaskCompletionSource<string>? _file;

    private PotWindow(nint hwnd) => _hwnd = hwnd;

    /// <summary>
    /// The visible main window of a running PotPlayer: of the process <paramref name="processId"/>, or of any when
    /// it is null. Null when there is none.
    /// </summary>
    public static IPotWindow? Find(int? processId)
    {
        foreach (var windowClass in PotApi.WindowClasses)
        {
            nint hwnd = 0;
            while ((hwnd = FindWindowExW(0, hwnd, windowClass, null)) != 0)
            {
                if (!IsWindowVisible(hwnd)) continue;
                GetWindowThreadProcessId(hwnd, out var owner);
                if (processId is not { } wanted || owner == (uint)wanted) return new PotWindow(hwnd);
            }
        }

        return null;
    }

    public long? Ask(int command, long value = 0) =>
        SendMessageTimeoutW(_hwnd, WM_USER, command, (nint)value, SMTO_ABORTIFHUNG, AskTimeoutMs, out var answer) == 0 ? null : answer;

    public async Task<string?> FileAsync(CancellationToken ct)
    {
        TaskCompletionSource<string> reply;
        nint replyTo;
        lock (_gate)
        {
            if (_replies is null)
            {
                _replies = new MessageWindow(utf8: true);
                _replies.CopyDataReceived += OnReply;
            }

            _file = reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            replyTo = _replies.Handle;
        }

        // PotPlayer sends the answer before this call returns. The reply window has a thread of its own to take it.
        if (await Task.Run(() => Ask(PotApi.GetPlayFileName, replyTo), ct).ConfigureAwait(false) is null) return null;

        try
        {
            var path = await reply.Task.WaitAsync(FileTimeout, ct).ConfigureAwait(false);
            return path.Length == 0 ? null : path;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _replies?.Dispose();
            _replies = null;
        }
    }

    private void OnReply(uint command, string payload)
    {
        if (command != PotApi.GetPlayFileName) return;
        lock (_gate) _file?.TrySetResult(payload);
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowExW(nint parent, nint after, string windowClass, string? title);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [LibraryImport("user32.dll")]
    private static partial nint SendMessageTimeoutW(
        nint hwnd, uint msg, nint wParam, nint lParam, uint flags, uint timeoutMs, out nint result);
}
