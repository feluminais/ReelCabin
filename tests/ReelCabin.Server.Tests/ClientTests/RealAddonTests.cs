using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Addons;
using ReelCabin.Core.Library;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Desktop.Remote;
using ReelCabin.Tests;
using Microsoft.Win32.SafeHandles;

namespace ReelCabin.Server.Tests.ClientTests;

/// <summary>
/// A lower quality the whole way through with a real module: the package is added to an empty data folder, the real server
/// runs it, and the client and its proxy play from it. Not part of a normal run. REELCABIN_QUALITY_ADDON names the
/// package and REELCABIN_QUALITY_FILM a video, which is only read. REELCABIN_QUALITY_OPTIONS can hold the module's
/// settings as "name=value;name=value".
/// </summary>
public sealed class RealAddonTests
{
    private const int PartS = 4;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AFilm_PlaysSeeksAndChangesQuality_AndLeavesNothing()
    {
        var package = Environment.GetEnvironmentVariable("REELCABIN_QUALITY_ADDON");
        var film = Environment.GetEnvironmentVariable("REELCABIN_QUALITY_FILM");
        Assert.SkipWhen(
            string.IsNullOrEmpty(package) || string.IsNullOrEmpty(film),
            "Set REELCABIN_QUALITY_ADDON to an .rcmod file and REELCABIN_QUALITY_FILM to a video to run it.");

        var data = Path.Combine(Path.GetTempPath(), "reelcabin-real-addon-" + Guid.NewGuid().ToString("N"));
        var before = Children();
        var clock = Stopwatch.StartNew();
        var started = DateTime.MaxValue;
        void Say(string what) => TestContext.Current.TestOutputHelper!.WriteLine(
            string.Create(CultureInfo.InvariantCulture, $"{clock.Elapsed.TotalSeconds,6:0.00} s  {what}"));

        var settings = new SettingsStore(Path.Combine(data, "settings.json"));
        await using (var addons = new AddonManager(Path.Combine(data, "addons"), settings, "99.0.0", new ActivityHub()))
        await using (var live = await LiveServer.StartAsync(Ct))
        {
            var read = await addons.ReadAsync(package!, Ct);
            var options = (Environment.GetEnvironmentVariable("REELCABIN_QUALITY_OPTIONS") ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries).Select(pair => pair.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1], StringComparer.Ordinal);
            settings.Save(new AppSettings
            {
                Addons = new Dictionary<string, AddonSettings>(StringComparer.Ordinal) { [read.Manifest.Id] = new() { Options = options } },
            });
            await addons.AddAsync(read, Ct);
            live.Fixture.Quality = addons.Quality;
            Assert.NotNull(live.Fixture.Quality);
            Say("module started");
            started = DateTime.UtcNow;

            using var client = live.NewClient();
            await using var proxy = new StreamProxy(client);
            await using var outbox = new ProgressOutbox(client, Path.Combine(data, "pending-progress.json"), TimeProvider.System);
            var source = new RemotePlaybackSource(client, proxy, outbox);
            var url = (await source.ResolveAsync(await AddAsync(live, film!), Ct))!.Locator;
            using var player = new Player();
            var quality = (await source.QualityOfAsync(url, player, Ct))!;
            Say($"offer: {quality.Menu.Offer.SourceHeight}p {quality.Menu.Offer.SourceBitsPerSecond / 1e6:0.0} Mbps, {string.Join(", ", quality.Menu.Offer.Choices.Select(c => c.Id))}");

            await quality.PickAsync("720p", Ct);
            Say("720p open");
            await player.ReadAsync(0, 3);
            Say("three parts from the start");

            player.Position = TimeSpan.FromSeconds(player.LengthS * 0.9);
            await player.ReadAsync(player.PartAt(player.Position), 3);
            Say("three parts at 90%");

            foreach (var pick in (string[])["480p", "1080p"])
            {
                await quality.PickAsync(pick, Ct);
                await player.ReadAsync(player.PartAt(player.Position), 2);
                Assert.Equal((pick, false), (quality.Menu.Playing, quality.Menu.Changing));
                Say($"{pick}: two parts at 90%");
            }

            Assert.InRange(Children().Except(before).Count(), 0, 1);
            proxy.Release(url);
            await Wait.UntilAsync(() => !Children().Except(before).Any());
            Say("closed, no process left");
        }

        Assert.Empty(Children().Except(before));
        // What is left is the package, its unpacked files and the settings.
        Assert.DoesNotContain(
            Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories),
            file => new FileInfo(file).CreationTimeUtc > started && !file.EndsWith(".json", StringComparison.Ordinal));
        Directory.Delete(data, recursive: true);
    }

    /// <summary>The processes this one started that are still there.</summary>
    private static HashSet<int> Children() => [.. Process.GetProcesses().Where(process => ParentOf(process) == Environment.ProcessId).Select(process => process.Id)];

    private static int? ParentOf(Process process)
    {
        try
        {
            return NtQueryInformationProcess(process.SafeHandle, 0, out var facts, Marshal.SizeOf<BasicInformation>(), out _) == 0 ? (int)facts.ParentId : null;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            // It ended meanwhile, or belongs to someone else.
            return null;
        }
    }

    [DllImport("ntdll.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtQueryInformationProcess(SafeProcessHandle process, int kind, out BasicInformation facts, int size, out int written);

    private static async Task<int> AddAsync(LiveServer live, string film)
    {
        var fixture = live.Fixture;
        var folder = fixture.Folders.Add(Path.GetDirectoryName(film)!);
        await new LibraryScanner(fixture.Db, new ActivityHub()).ScanAsync(folder, Ct);
        var file = fixture.Files.ByFolder(folder.Id).Single(file => file.RelPath == Path.GetFileName(film));
        Assert.True(fixture.Matches.SetMatch(file.Id, fixture.Movie("Film", 1), [], 1.0, "auto"));
        fixture.Owner.ForgetSnapshot();
        return file.Id;
    }

    /// <summary>Reads what a player reads: the playlist, then the parts from where it is.</summary>
    private sealed class Player : IQualityPlayer, IDisposable
    {
        private readonly HttpClient _http = new();
        private string _folder = "";

        public TimeSpan Position { get; set; }

        public int? AudioTrack => null;

        public double LengthS { get; private set; }

        public int PartAt(TimeSpan position) => (int)(position.TotalSeconds / PartS);

        public async Task ReopenAsync(PlayerSource source, CancellationToken ct)
        {
            var playlist = await _http.GetStringAsync(source.Url, ct);
            _folder = source.Url[..(source.Url.LastIndexOf('/') + 1)];
            LengthS = playlist.Split('\n').Where(line => line.StartsWith("#EXTINF:", StringComparison.Ordinal))
                .Sum(line => double.Parse(line["#EXTINF:".Length..^1], CultureInfo.InvariantCulture));
            Assert.Equal("ftyp", TypeOf(await _http.GetByteArrayAsync(_folder + "init.mp4", ct)));
        }

        public async Task ReadAsync(int first, int count)
        {
            for (var number = first; number < first + count; number++)
            {
                var part = await _http.GetByteArrayAsync(string.Create(CultureInfo.InvariantCulture, $"{_folder}{number}.m4s"), Ct);
                Assert.Equal("moof", TypeOf(part));
                Assert.True(part.Length > 10_000, $"Part {number} has {part.Length} bytes.");
            }
        }

        public void Dispose() => _http.Dispose();

        // An MP4 box begins with its length and its type.
        private static string TypeOf(byte[] box) => Encoding.ASCII.GetString(box, 4, 4);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInformation
    {
        public nint ExitStatus;
        public nint Peb;
        public nint Affinity;
        public nint Priority;
        public nint Id;
        public nint ParentId;
    }
}
