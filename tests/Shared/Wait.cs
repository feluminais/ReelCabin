using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace ReelCabin.Tests;

/// <summary>Waits for background work in tests by checking a condition until it holds or a limit passes.</summary>
internal static class Wait
{
    /// <summary>The limit when a caller gives none.</summary>
    public static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(10);

    /// <summary>
    /// Checks <paramref name="condition"/> every 10 ms until it holds. It is checked once more after the limit has
    /// passed, so a condition that comes true during the last pause still counts.
    /// </summary>
    /// <param name="condition">Checked on the caller's synchronization context, so a UI test can pump.</param>
    /// <param name="limit">How long to keep checking. <see cref="DefaultLimit"/> when null.</param>
    /// <param name="because">What the condition means, for the failure message when its code says little.</param>
    /// <param name="expression">The condition's code, filled in by the compiler.</param>
    /// <exception cref="TimeoutException">The condition still did not hold after the limit.</exception>
    public static async Task UntilAsync(
        Func<bool> condition,
        TimeSpan? limit = null,
        string? because = null,
        [CallerArgumentExpression(nameof(condition))] string expression = "")
    {
        var max = limit ?? DefaultLimit;
        var waited = Stopwatch.StartNew();
        while (!condition())
        {
            if (waited.Elapsed > max)
            {
                var what = because is null ? expression : $"{because} ({expression})";
                throw new TimeoutException(string.Create(CultureInfo.InvariantCulture,
                    $"Still false after {waited.Elapsed.TotalSeconds:0.0} s (limit {max.TotalSeconds:0.###} s): {what}"));
            }

            await Task.Delay(Poll, TestContext.Current.CancellationToken);
        }
    }
}
