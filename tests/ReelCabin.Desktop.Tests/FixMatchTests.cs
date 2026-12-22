using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using ReelCabin.Desktop.Views;

namespace ReelCabin.Desktop.Tests;

/// <summary>The "Fix match" window: its search, what its rows show and load, and its keys.</summary>
public class FixMatchTests
{
    private readonly FakeSearch _search = new();
    private readonly ActivityHub _hub = new();
    private readonly List<string> _postersAsked = [];
    private readonly List<MatchAnswer?> _answers = [];

    private static SearchCandidate Movie(int id, string name, int? year, string? poster = null) =>
        new(id, TitleKind.Movie, name, null, year, 50, 8.3, poster, $"About {name}.");

    private static SearchCandidate Show(int id, string name, int? year) => new(id, TitleKind.Show, name, null, year, 5, 6.0, null, null);

    private FixMatchPickerViewModel Picker(string name = "Heat", TitleKind kind = TitleKind.Movie, int? year = null, bool automatic = false) =>
        new(_search, Posters.Local(_postersAsked), _hub, new MatchQuestion(name, kind, Year: year, Automatic: automatic), _answers.Add);

    private static async Task<FixMatchPickerViewModel> Found(FixMatchPickerViewModel picker)
    {
        await picker.SearchAsync();
        return picker;
    }

    [AvaloniaFact]
    public async Task KeepUnderShow_SelectsTheShowWithoutRequestingEpisodeMatching()
    {
        _search.Candidates.Add(Show(5, "Mystery", 2001));
        var picker = await Found(Picker("Mystery", TitleKind.Show));
        Assert.True(picker.CanKeepUnderShow);
        picker.KeepUnderShowCommand.Execute(null);
        var answer = Assert.Single(_answers);
        Assert.True(answer!.ShowOnly);
        Assert.Equal(5, answer.Pick!.TmdbId);
    }

    // ---- The search ----

    [AvaloniaFact]
    public async Task StartsOnTheKindAsked_AndTheFilterSearchesAgain()
    {
        _search.Candidates.AddRange([Movie(949, "Heat", 1995), Show(5, "Heat Show", 2001)]);
        var picker = await Found(Picker());

        Assert.Equal(MatchFilter.Movies, picker.Filter);
        Assert.Equal(["Heat"], picker.Results.Select(r => r.Name));
        Assert.Equal("1995 · Movie · 8.3", picker.Results[0].Detail);

        picker.Filter = MatchFilter.All;
        await Ui.WaitUntil(() => picker.Results.Count == 2);
        Assert.Equal(("Heat", null), _search.TitleSearches[^1]);
    }

    [AvaloniaFact]
    public async Task TitlesOfTheYearInTheFileName_ComeFirst()
    {
        _search.Candidates.AddRange([Movie(1, "Heat", 2013), Movie(2, "Heat", 1986), Movie(3, "Heat", 1995)]);

        var picker = await Found(Picker(year: 1995));

        Assert.Equal([3, 1, 2], picker.Results.Select(r => r.Candidate.TmdbId));
        Assert.Same(picker.Results[0], picker.Selected);
    }

    [AvaloniaFact]
    public async Task Searches_AfterATypingPause()
    {
        var picker = await Found(Picker("Klaus"));
        _search.TitleSearches.Clear();

        picker.Query = "H";
        picker.Query = "Heat";
        await Ui.WaitUntil(() => _search.TitleSearches.Count >= 1);
        // The cancelled pause of "H" must not search too. It runs on the real clock and leaves nothing to wait for.
        await Task.Delay(2 * FixMatchPickerViewModel.TypingPauseMs);
        Ui.Flush();

        Assert.Equal(["Heat"], _search.TitleSearches.Select(s => s.Query));
    }

    [AvaloniaTheory]
    [InlineData(UnavailableReason.Offline, "Connect to the internet to search")]
    [InlineData(UnavailableReason.NoKey, "Add a TMDB or OMDb key in Settings")]
    [InlineData(UnavailableReason.KeyRejected, "TMDB rejected the key. Check it in Settings.")]
    [InlineData(UnavailableReason.ServerError, "TMDB isn't answering. Try again later.")]
    [InlineData(UnavailableReason.NotFound, "Not found on TMDB")]
    [InlineData(UnavailableReason.RateLimited, "TMDB request limit reached. Try again later.")]
    public async Task ExplainsWhyThereAreNoResults(UnavailableReason reason, string message)
    {
        _search.Problem = new MetadataProblem(reason, reason == UnavailableReason.NoKey ? null : ApiService.Tmdb);

        var picker = await Found(Picker());

        Assert.Empty(picker.Results);
        Assert.Equal(message, picker.Message);
        Assert.False(picker.PickSelectedCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task WithNothingFound_OrNothingTyped_Says()
    {
        Assert.Equal("No matches", (await Found(Picker())).Message);

        var empty = await Found(Picker(""));

        Assert.Equal("Type to search", empty.Message);
        Assert.All(_search.TitleSearches, s => Assert.Equal("Heat", s.Query)); // the first one's
    }

    // ---- What the rows load ----

    private static TitleDetails Heat => new(
        949, TitleKind.Movie, "Heat", 1995, null, "A thief and a detective.", 8.3, "/heat.jpg", 170, [],
        Facts: new TitleFacts(["Crime", "Drama", "Action"], [], [new PersonRef(1, "Michael Mann")]),
        Cast: [new(1, "Al Pacino"), new(2, "Robert De Niro"), new(3, "Val Kilmer"), new(4, "Jon Voight"), new(5, "Tom Sizemore")]);

    [AvaloniaFact]
    public async Task TheRowsInView_GetTheirPosterPeopleAndLength()
    {
        _search.Candidates.AddRange([Movie(949, "Heat", 1995, "/heat.jpg"), Movie(2, "Heat", 1986, "/two.jpg"), Movie(3, "Heat", 1972, "/three.jpg")]);
        _search.WithCast[(949, TitleKind.Movie)] = Heat;
        var picker = await Found(Picker());

        picker.ShowRows(0, 1);
        await picker.Details;
        await Ui.WaitUntil(() => picker.Results[1].PosterLocalPath is not null); // the posters load on the pool

        var heat = picker.Results[0];
        Assert.Equal("1995 · Movie · 2 h 50 min · Crime, Drama · 8.3", heat.Detail);
        Assert.Equal("Al Pacino, Robert De Niro, Val Kilmer, Jon Voight · Director: Michael Mann", heat.People);
        Assert.Equal("A thief and a detective.", heat.Overview);
        Assert.Equal("local:/heat.jpg", heat.PosterLocalPath);
        Assert.Equal(["/heat.jpg", "/two.jpg"], _postersAsked.Order(StringComparer.Ordinal)); // loaded side by side
        Assert.Equal([949, 2], _search.CastRequests.Select(r => r.TmdbId)); // the row below the fold costs nothing

        picker.ShowRows(0, 2);
        await picker.Details;
        Assert.Equal([949, 2, 3], _search.CastRequests.Select(r => r.TmdbId)); // and no title is asked about twice
    }

    [AvaloniaFact]
    public async Task AShow_SaysHowManySeasonsAndEpisodes()
    {
        _search.Candidates.Add(Show(1396, "Breaking Bad", 2008));
        _search.WithCast[(1396, TitleKind.Show)] = new TitleDetails(
            1396, TitleKind.Show, "Breaking Bad", 2008, 2013, "A teacher.", 8.9, null, null, [0, 1, 2, 3, 4, 5],
            Facts: new TitleFacts(["Drama"], [new PersonRef(1, "Bryan Cranston")], [new PersonRef(2, "Vince Gilligan")], EpisodeCount: 62));
        var picker = await Found(Picker("Breaking Bad", TitleKind.Show));

        picker.ShowRows(0, 0);
        await picker.Details;

        Assert.Equal("2008–2013 · Show · 5 seasons, 62 episodes · Drama · 8.9", picker.Results[0].Detail);
        Assert.Equal("Bryan Cranston · Creator: Vince Gilligan", picker.Results[0].People);
        Assert.Equal("A teacher.", picker.Results[0].Overview);
    }

    [AvaloniaFact]
    public async Task ChangingTheText_CancelsTheDetails_AndAFoundTitleKeepsWhatItHas()
    {
        _search.Candidates.AddRange([Movie(949, "Heat", 1995), Movie(2, "Heat", 1986)]);
        var second = new TaskCompletionSource<CancellationToken>();
        _search.OnDetailsWithCast = async (id, ct) =>
        {
            if (id == 949) return new OnlineAnswer<TitleDetails>(Heat);

            second.TrySetResult(ct);
            await Task.Delay(Timeout.Infinite, ct);
            return new OnlineAnswer<TitleDetails>(null);
        };
        var picker = await Found(Picker());
        picker.ShowRows(0, 1);
        var details = picker.Details;
        await Ui.WaitUntil(() => second.Task.IsCompleted);

        picker.Query = "Heat 1";

        Assert.True((await second.Task).IsCancellationRequested);
        await details;
        Assert.Empty(_hub.Recent);
        await picker.SearchAsync();
        Assert.NotNull(picker.Results[0].People);
        Assert.Null(picker.Results[1].People);
    }

    [AvaloniaTheory]
    [InlineData(UnavailableReason.RateLimited, 1)]
    [InlineData(UnavailableReason.Offline, 1)]
    [InlineData(UnavailableReason.ServerError, 2)] // about one title, so the next is still asked
    [InlineData(UnavailableReason.NotFound, 2)]
    public async Task DetailsStop_WhenTheSourceCannotAnswer(UnavailableReason reason, int asked)
    {
        _search.Candidates.AddRange([Movie(1, "Heat", 1995), Movie(2, "Heat", 1986)]);
        _search.OnDetailsWithCast = (_, _) => Task.FromResult(new OnlineAnswer<TitleDetails>(null, new MetadataProblem(reason, ApiService.Tmdb)));
        var picker = await Found(Picker());

        picker.ShowRows(0, 1);
        await picker.Details;
        picker.ShowRows(0, 1);
        await picker.Details;

        Assert.Equal(asked, _search.CastRequests.Count);
        Assert.Equal(2, picker.Results.Count);
    }

    [AvaloniaFact]
    public async Task Closing_StopsTheSearchWithoutAnError()
    {
        CancellationToken token = default;
        _search.OnSearchTitles = async (_, ct) =>
        {
            token = ct;
            await Task.Delay(Timeout.Infinite, ct);
            return new OnlineAnswer<IReadOnlyList<SearchCandidate>>(null);
        };
        var picker = Picker();
        await Ui.WaitUntil(() => token.CanBeCanceled);

        picker.CancelCommand.Execute(null);
        await Ui.WaitUntil(() => token.IsCancellationRequested);
        Ui.Flush();

        Assert.Equal([null], _answers);
        Assert.Empty(_hub.Recent);
    }

    // ---- The window ----

    private static void Settle(Window window)
    {
        Ui.Flush();
        window.UpdateLayout();
        Ui.Flush();
    }

    private static void Press(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Settle(window);
    }

    private static void Click(Window window, Control control)
    {
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Settle(window);
    }

    private async Task<(FixMatchDialog Dialog, Task<MatchAnswer?> Answer, Window Owner, FixMatchPickerViewModel Picker)> Opened(bool automatic = false)
    {
        var owner = new Window();
        owner.Show();
        FixMatchPickerViewModel? picker = null;
        var answer = new Dialogs { Owner = owner }.ChooseMatchAsync(done => picker = new FixMatchPickerViewModel(
            _search, Posters.Local(_postersAsked), _hub, new MatchQuestion("Heat", TitleKind.Movie, @"Movies\Heat.1995.mkv", 1995, automatic), done));
        Ui.Flush();
        var dialog = Assert.IsType<FixMatchDialog>(Assert.Single(owner.OwnedWindows));
        await Ui.WaitUntil(() => picker!.Results.Count > 0);
        Settle(dialog);
        return (dialog, answer, owner, picker!);
    }

    private static T Named<T>(Window window, string name)
        where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static object? Focused(Window window) => window.FocusManager?.GetFocusedElement();

    [AvaloniaFact]
    public async Task TheKeys_MoveTheSelectionWhileTheCaretStaysInTheBox_AndEnterUsesIt()
    {
        _search.Candidates.AddRange(Enumerable.Range(1, 12).Select(i => Movie(i, $"Heat {i}", 2000 + i, $"/{i}.jpg")));
        var (dialog, answer, owner, picker) = await Opened();
        var box = Named<TextBox>(dialog, "Input");
        Assert.Same(box, Focused(dialog));
        Assert.Same(picker.Results[0], picker.Selected);
        // The posters load on the pool. Once every row asked for has its poster, nothing more is asked without
        // a scroll.
        await Ui.WaitUntil(() => picker.Results.Any(r => r.PosterAsked)
            && picker.Results.Where(r => r.PosterAsked).All(r => r.PosterLocalPath is not null));
        Assert.InRange(_postersAsked.Count, 1, 7); // only the rows in view

        for (var i = 0; i < 9; i++) Press(dialog, PhysicalKey.ArrowDown);

        Assert.Same(box, Focused(dialog));
        Assert.Same(picker.Results[9], picker.Selected);
        var rows = Named<ItemsControl>(dialog, "RowList");
        var scroller = Named<ScrollViewer>(dialog, "Scroller");
        var row = rows.ContainerFromIndex(9)!.Bounds;
        Assert.InRange(row.Bottom, scroller.Offset.Y, scroller.Offset.Y + scroller.Viewport.Height + 0.5);
        await Ui.WaitUntil(() => picker.Results[9].PosterLocalPath is not null);
        Assert.Contains("/10.jpg", _postersAsked);

        dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Ui.Flush();
        Assert.Equal(10, (await answer)?.Pick?.TmdbId);
        owner.Close();
    }

    [AvaloniaFact]
    public async Task AClickSelects_AndUseThisTakesIt()
    {
        _search.Candidates.AddRange([Movie(1, "Heat", 1995), Movie(2, "Heat", 1986)]);
        var (dialog, answer, owner, picker) = await Opened();

        Click(dialog, Named<ItemsControl>(dialog, "RowList").ContainerFromIndex(1)!);

        Assert.Equal([false, true], picker.Results.Select(r => r.IsSelected));
        Assert.Same(Named<TextBox>(dialog, "Input"), Focused(dialog));
        Assert.False(answer.IsCompleted);

        Click(dialog, Named<Button>(dialog, "UseButton"));
        Assert.Equal(2, (await answer)?.Pick?.TmdbId);
        owner.Close();
    }

    [AvaloniaFact]
    public async Task ADoubleClick_TakesTheRow()
    {
        _search.Candidates.AddRange([Movie(1, "Heat", 1995), Movie(2, "Heat", 1986)]);
        var (dialog, answer, owner, _) = await Opened();
        var row = Named<ItemsControl>(dialog, "RowList").ContainerFromIndex(1)!;

        Click(dialog, row);
        dialog.MouseDown(row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), dialog)!.Value, MouseButton.Left); // the second press already closes it
        Ui.Flush();

        Assert.Equal(2, (await answer)?.Pick?.TmdbId);
        owner.Close();
    }

    [AvaloniaFact]
    public async Task Enter_RightAfterTyping_SearchesInsteadOfTakingAnOldResult()
    {
        _search.Candidates.Add(Movie(1, "Heat", 1995));
        var (dialog, answer, owner, picker) = await Opened();
        picker.Query = "Alien";

        Press(dialog, PhysicalKey.Enter);

        Assert.False(answer.IsCompleted);
        // Enter starts the search, which asks from the pool.
        await picker.EnterCommand.ExecutionTask!;
        Assert.Equal("Alien", _search.TitleSearches[^1].Query);
        dialog.Close();
        Assert.Null(await answer);
        owner.Close();
    }

    [AvaloniaFact]
    public async Task Enter_AsAnOlderSearchLands_SearchesInsteadOfTakingItsResult()
    {
        var heat = new TaskCompletionSource();
        _search.OnSearchTitles = async (query, _) =>
        {
            if (query == "Heat") await heat.Task;
            return new OnlineAnswer<IReadOnlyList<SearchCandidate>>([Movie(query.Length, query, 1995)]);
        };
        var picker = Picker();
        var older = picker.SearchAsync();

        picker.Query = "Alien";
        heat.SetResult();
        await older;
        Assert.Equal(["Heat"], picker.Results.Select(r => r.Name)); // shown while the pause for "Alien" runs

        picker.EnterCommand.Execute(null);

        Assert.Empty(_answers);
        await picker.EnterCommand.ExecutionTask!;
        Assert.Equal(["Alien"], picker.Results.Select(r => r.Name));
    }

    [AvaloniaFact]
    public async Task Escape_ClearsTheText_ThenCloses()
    {
        _search.Candidates.Add(Movie(1, "Heat", 1995));
        var (dialog, answer, owner, picker) = await Opened();

        Press(dialog, PhysicalKey.Escape);
        Assert.Equal("", picker.Query);
        Assert.False(answer.IsCompleted);

        dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Ui.Flush();
        Assert.Null(await answer);
        owner.Close();
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MatchAutomatically_IsOfferedOnlyForAnEarlierPick(bool automatic)
    {
        _search.Candidates.Add(Movie(1, "Heat", 1995));
        var (dialog, answer, owner, _) = await Opened(automatic);
        var button = Named<Button>(dialog, "AutomaticButton");
        Assert.Equal(automatic, button.IsEffectivelyVisible);

        if (automatic) Click(dialog, button);
        else Click(dialog, Named<Button>(dialog, "CancelButton"));

        Assert.Same(automatic ? MatchAnswer.Automatic : null, await answer);
        owner.Close();
    }

    // What arrives late fills the place kept for it.
    [AvaloniaFact]
    public async Task ARow_KeepsItsHeight_WhenTheDetailsArrive()
    {
        _search.Candidates.AddRange([Movie(949, "Heat", 1995), Movie(2, "Heat", 1986)]);
        _search.WithCast[(949, TitleKind.Movie)] = Heat;
        var (dialog, _, owner, picker) = await Opened();
        var second = Named<ItemsControl>(dialog, "RowList").ContainerFromIndex(1)!;
        var before = second.Bounds;

        await Ui.WaitUntil(() => picker.Results[0].People is not null);
        Settle(dialog);

        Assert.Equal(before, second.Bounds);
        dialog.Close();
        owner.Close();
    }
}
