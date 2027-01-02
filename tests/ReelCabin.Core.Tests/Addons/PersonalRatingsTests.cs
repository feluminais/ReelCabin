using ReelCabin.Addons;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Addons;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Tests;

namespace ReelCabin.Core.Tests.Addons;

public sealed class PersonalRatingsTests : IAsyncLifetime
{
    private static readonly RatingTarget Film = new(RatingTarget.KeyOf(TitleKind.Movie, 603), "The Matrix", 1999, "/matrix.jpg");

    private readonly string _root = Directory.CreateTempSubdirectory("reelcabin-ratings-").FullName;
    private readonly ActivityHub _hub = new(TimeProvider.System);
    private readonly AddonManager _addons;
    private readonly PersonalRatings _ratings;

    public PersonalRatingsTests()
    {
        _addons = new AddonManager(
            Path.Combine(_root, "addons"), new SettingsStore(Path.Combine(_root, "settings.json")), "1.0.0", _hub);
        _ratings = new PersonalRatings(_addons, _hub, TimeProvider.System);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _addons.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task WithoutTheModule_NothingIsRated()
    {
        Assert.False(_ratings.IsOn);
        Assert.False(await _ratings.SetAsync(Film, 90));
        Assert.Null(_ratings.Of(Film.Key));
    }

    [Fact]
    public async Task ARating_IsKeptReplacedAndTakenBack()
    {
        await AddAsync("ok");
        var changes = 0;
        _ratings.Changed += () => changes++;

        Assert.True(await _ratings.SetAsync(Film, 90));
        Assert.Equal(90, _ratings.Of(Film.Key));
        Assert.Equal(("The Matrix", 1999, "/matrix.jpg"), _ratings.All.Select(r => (r.Name, r.Year, r.PosterPath)).Single());

        await _ratings.SetAsync(Film, 91);
        await _ratings.SetAsync(Film, 91); // the same again changes nothing
        Assert.Equal(91, Assert.Single(_ratings.All).Value);

        await _ratings.SetAsync(Film, null);
        Assert.Null(_ratings.Of(Film.Key));
        Assert.Equal(3, changes);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(250, 100)]
    public async Task ARating_StaysWithinTheScale(int given, int kept)
    {
        await AddAsync("ok");

        await _ratings.SetAsync(Film, given);

        Assert.Equal(kept, _ratings.Of(Film.Key));
    }

    [Fact]
    public async Task AnEpisode_IsRatedApartFromItsShow()
    {
        await AddAsync("ok");
        var episode = new RatingTarget(RatingTarget.KeyOf(TitleKind.Show, 1399, 1, 9), "Game of Thrones", 2011, null, "Baelor");

        await _ratings.SetAsync(episode, 97);

        Assert.Equal(97, _ratings.Of(RatingTarget.KeyOf(TitleKind.Show, 1399, 1, 9)));
        Assert.Null(_ratings.Of(RatingTarget.KeyOf(TitleKind.Show, 1399)));
        Assert.Null(_ratings.Of(RatingTarget.KeyOf(TitleKind.Movie, 1399)));
    }

    [Fact]
    public async Task TheModuleOff_HidesTheRatingsAndOnBringsThemBack()
    {
        await AddAsync("ok");
        await _ratings.SetAsync(Film, 90);

        await _addons.TurnOffAsync("test", Ct);
        await UntilAsync(() => !_ratings.IsOn);
        Assert.Null(_ratings.Of(Film.Key));

        await _addons.TurnOnAsync("test", Ct);
        await UntilAsync(() => _ratings.IsOn);
        Assert.Equal(90, _ratings.Of(Film.Key));
    }

    [Fact]
    public async Task TheModuleRemovedAndAddedAgain_StillHasTheRatings()
    {
        await AddAsync("ok");
        Assert.False(_addons.KeepsData("test"));
        await _ratings.SetAsync(Film, 90);
        Assert.True(_addons.KeepsData("test"));

        await _addons.RemoveAsync("test", Ct);
        await UntilAsync(() => !_ratings.IsOn);
        await AddAsync("ok");

        Assert.Equal(90, _ratings.Of(Film.Key));
    }

    [Fact]
    public async Task ARatingThatCantBeKept_IsNotShownAndTheModuleStaysOn()
    {
        await AddAsync("full-disk");

        Assert.False(await _ratings.SetAsync(Film, 90));

        Assert.Null(_ratings.Of(Film.Key));
        Assert.True(_ratings.IsOn);
        Assert.Contains(_hub.Recent, e => e.Message.Contains("The Matrix", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AModuleThatBreaksWhileRating_GoesAway()
    {
        await AddAsync("throw-rate");

        Assert.False(await _ratings.SetAsync(Film, 90));

        await UntilAsync(() => !_ratings.IsOn);
        Assert.Equal(AddonState.Failed, Assert.Single(_addons.All).State);
    }

    [Fact]
    public async Task RatingsThatCantBeRead_LeaveRatingOff()
    {
        var package = await _addons.ReadAsync(AddonPackages.Pack(_root, "unreadable-ratings"), Ct);
        var told = new TaskCompletionSource();
        _ratings.Changed += told.SetResult; // once: it does not go round and round

        await _addons.AddAsync(package, Ct);
        await told.Task.WaitAsync(Ct);

        Assert.False(_ratings.IsOn);
        Assert.Equal(AddonState.On, Assert.Single(_addons.All).State);
    }

    private async Task AddAsync(string behaviour)
    {
        await _addons.AddAsync(await _addons.ReadAsync(AddonPackages.Pack(_root, behaviour), Ct), Ct);
        await UntilAsync(() => _ratings.IsOn);
    }

    private static async Task UntilAsync(Func<bool> reached)
    {
        for (var tries = 0; !reached(); tries++)
        {
            Assert.True(tries < 500, "It never happened.");
            await Task.Delay(10, Ct);
        }
    }
}
