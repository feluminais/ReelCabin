using ReelCabin.Core.Remote;

namespace ReelCabin.Desktop.Tests.Support;

/// <summary>The qualities of a film from another PC, changed at once and without a server. The player opens what it is given.</summary>
internal sealed class FakeFilmQuality : IQualitySource, IPlaybackQuality
{
    public static readonly QualityOffer Offer =
        new(2160, 18_400_000, [new("1080p", 1080, 8_000_000), new("720p", 720, 4_000_000), new("480p", 480, 1_500_000)]);

    private readonly Lock _gate = new();
    private IQualityPlayer? _player;
    private QualityMenu _menu = new(Offer, QualityPick.Original, QualityPick.Original, QualityPick.Original, null, false);

    public event Action? Changed;

    /// <summary>What Auto takes here.</summary>
    public string Best { get; set; } = QualityPick.Original;

    /// <summary>What the next change throws.</summary>
    public Exception? Problem { get; set; }

    /// <summary>A change waits for this.</summary>
    public Task Answers { get; set; } = Task.CompletedTask;

    /// <summary>The speed the test finds. A test without one runs until it is cancelled.</summary>
    public ConnectionSpeed? Finds { get; set; }

    /// <summary>Every pick, and the audio that was asked for, as "720p" and "audio 1".</summary>
    public List<string> Asked { get; } = [];

    public bool TestWasCancelled { get; private set; }

    public QualityMenu Menu
    {
        get
        {
            lock (_gate) return _menu;
        }
    }

    public static string UrlOf(string quality, int? audio) => $"http://127.0.0.1:1/{quality}/{audio}/index.m3u8";

    public Task<IPlaybackQuality?> QualityOfAsync(string url, IQualityPlayer player, CancellationToken ct)
    {
        _player = player;
        Set(_ => new QualityMenu(Offer, QualityPick.Original, QualityPick.Original, Best, null, false));
        return Task.FromResult<IPlaybackQuality?>(this);
    }

    public async Task PickAsync(string pick, CancellationToken ct)
    {
        lock (_gate) Asked.Add(pick);
        var target = pick == QualityPick.Auto ? Best : pick;
        await ChangeAsync(menu => menu with { Picked = pick }, target, _player!.AudioTrack, ct);
    }

    public async Task PickAudioAsync(int track, CancellationToken ct)
    {
        lock (_gate) Asked.Add($"audio {track}");
        if (Menu.Playing != QualityPick.Original) await ChangeAsync(menu => menu, Menu.Playing, track, ct);
    }

    public async Task TestAsync(CancellationToken ct)
    {
        try
        {
            if (Finds is null) await Task.Delay(Timeout.Infinite, ct);
        }
        catch (OperationCanceledException)
        {
            TestWasCancelled = true;
            throw;
        }

        if (Problem is { } problem) throw problem;
        Set(menu => menu with { Speed = Finds, Recommended = "1080p" });
    }

    private async Task ChangeAsync(Func<QualityMenu, QualityMenu> pick, string target, int? audio, CancellationToken ct)
    {
        var before = Menu;
        Set(menu => pick(menu) with { Changing = true });
        try
        {
            await Answers.WaitAsync(ct);
            if (Problem is { } problem) throw problem;
            if (target == QualityPick.Original && before.Playing != target)
                await _player!.ReopenAsync(new PlayerSource(FilmRig.Film, true, audio, []), ct);
            else if (target != QualityPick.Original)
                await _player!.ReopenAsync(new PlayerSource(UrlOf(target, audio), false, audio, [new PlayerSubtitle("http://127.0.0.1:1/0.srt", "eng", null, false, false)]), ct);
            Set(menu => menu with { Playing = target, Changing = false });
        }
        catch
        {
            Set(_ => before);
            throw;
        }
    }

    private void Set(Func<QualityMenu, QualityMenu> change)
    {
        lock (_gate) _menu = change(_menu);
        Changed?.Invoke();
    }
}
