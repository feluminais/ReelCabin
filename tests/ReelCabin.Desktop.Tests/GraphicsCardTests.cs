using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Desktop.Player;

namespace ReelCabin.Desktop.Tests;

/// <summary>
/// The built-in player on a real graphics card, without a window. They run only with REELCABIN_GPU_TESTS set: 1 for the card with
/// the most memory, or a part of a card's name, such as Intel. Run them while nobody uses the PC. A driver that stumbles takes the
/// whole screen with it.
/// </summary>
public sealed class GraphicsCardTests
{
    private const int Width = 1280;
    private const int Height = 720;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ClosedFilms_GiveEverythingBack()
    {
        var players = Players(out var luid);

        // The first few settle what the driver and the process keep for good.
        for (var i = 0; i < 4; i++) await OpenAsync(players, luid);
        var before = await HeldAsync();
        var running = Stopwatch.StartNew();
        var opened = 0;
        for (; opened < 50 && running.Elapsed < TimeSpan.FromSeconds(9); opened++) await OpenAsync(players, luid);
        await Task.Delay(500, Ct);
        var after = await HeldAsync();

        TestContext.Current.TestOutputHelper?.WriteLine($"{opened} films in {running.Elapsed.TotalSeconds:0.0} s: {before} -> {after}");
        Assert.True(opened >= 10, $"Only {opened} films in the time a run may take.");
        Assert.InRange(after.Threads, 0, before.Threads + 6);

        // The driver keeps some for each Direct3D device a process ever had: 2 on an RTX 4080, also when no film was drawn on it.
        // Each film leaves 4 there, and 8 on an Intel UHD 770.
        Assert.InRange(after.Handles, 0, before.Handles + (10 * opened));
        Assert.InRange(after.GraphicsMb, 0, before.GraphicsMb + 32);
    }

    private static BuiltInPlayers Players(out long luid)
    {
        var card = Environment.GetEnvironmentVariable("REELCABIN_GPU_TESTS");
        Assert.SkipWhen(string.IsNullOrEmpty(card), "REELCABIN_GPU_TESTS isn't set.");
        var players = PlayerViewTests.Players(new Dictionary<string, string>(StringComparer.Ordinal) { ["ao"] = "null", ["hwdec"] = "d3d11va" });
        players.PictureWanted += _ => { }; // it isn't offered while nothing shows its picture
        Assert.SkipUnless(players.IsAvailable, "scripts/Get-Libmpv.ps1 hasn't fetched libmpv.");
        luid = Cards().First(c => card == "1" || c.Name.Contains(card!, StringComparison.OrdinalIgnoreCase)).Luid;
        return players;
    }

    // Windows lists the cards here, the ones with memory of their own first.
    private static List<(string Name, long Luid)> Cards()
    {
        using var all = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\DirectX")!;
        var cards = new List<(string Name, long Luid, long Memory)>();
        foreach (var name in all.GetSubKeyNames())
        {
            using var card = all.OpenSubKey(name);
            if (card?.GetValue("AdapterLuid") is long luid && card.GetValue("DedicatedVideoMemory") is long and > 0 and var memory)
            {
                cards.Add(((string)card.GetValue("Description")!, luid, memory));
            }
        }

        return [.. cards.OrderByDescending(c => c.Memory).Select(c => (c.Name, c.Luid))];
    }

    // Opens the film, draws a few frames of it and closes it.
    private static async Task OpenAsync(BuiltInPlayers players, long luid)
    {
        var device = D3D11.CreateDevice(luid);
        var drawn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var player = players.Create(new PlaybackTracks());
        void Attach(BuiltInPlayer p) => Draw(p, device, drawn);
        players.PictureWanted += Attach;
        try
        {
            await player.StartAsync(PlayerViewTests.Film, TimeSpan.FromSeconds(10), Ct);
            await drawn.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        }
        finally
        {
            players.PictureWanted -= Attach;
            await player.DisposeAsync();
            D3D11.Release(device);
        }
    }

    private static void Draw(BuiltInPlayer player, nint device, TaskCompletionSource drawn)
    {
        var wake = new AutoResetEvent(false);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stop = false;
        var picture = player.OpenPicture(device, () => wake.Set(), () =>
        {
            Volatile.Write(ref stop, true);
            wake.Set();
            return ended.Task;
        });
        if (picture is null) return;
        new Thread(() =>
        {
            var (texture, mutex, _) = D3D11.CreateShared(device, Width, Height);
            for (var frames = 0; !Volatile.Read(ref stop);)
            {
                wake.WaitOne();
                if (Volatile.Read(ref stop) || !picture.Update()) continue;
                if (D3D11.Acquire(mutex, 0, 100))
                {
                    if (picture.RenderTo(texture, onTime: true) && ++frames == 3) drawn.TrySetResult();
                    D3D11.ReleaseTo(mutex, 0);
                }

                picture.Presented();
            }

            picture.Dispose();
            D3D11.Release(mutex);
            D3D11.Release(texture);
            ended.SetResult();
        }) { IsBackground = true, Name = "Test screen" }.Start();
    }

    private static async Task<(int Threads, int Handles, double GraphicsMb)> HeldAsync()
    {
        // An ended thread keeps its handle until its object is collected.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        using var process = Process.GetCurrentProcess();
        var start = new ProcessStartInfo("powershell.exe") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[]
        {
            "-NoProfile", "-Command",
            $@"((Get-Counter '\GPU Process Memory(pid_{process.Id}_*)\Dedicated Usage').CounterSamples | Measure-Object CookedValue -Sum).Sum",
        })
        {
            start.ArgumentList.Add(argument);
        }

        using var counter = Process.Start(start)!;
        var bytes = await counter.StandardOutput.ReadToEndAsync(Ct);
        await counter.WaitForExitAsync(Ct);
        return (process.Threads.Count, process.HandleCount, double.Parse(bytes, CultureInfo.CurrentCulture) / (1024 * 1024));
    }
}
