using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Players;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Desktop.ViewModels;
using SkiaSharp;

namespace ReelCabin.Desktop.Tests;

/// <summary>
/// The library the frame baselines show: films and shows in a <see cref="FakeLibrary"/>, posters drawn into a temp
/// folder, and the shell the app composes over them. Every date is fixed, at midday so no time zone moves it a day.
/// </summary>
internal sealed class GoldenWorld : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-golden-").FullName;
    private readonly Dictionary<string, string> _posters = [];

    /// <param name="themeId">
    /// The theme the settings name (<see cref="Appearance.LightId"/> or <see cref="Appearance.DarkId"/>), so the
    /// Settings page picks the theme the frame is drawn in.
    /// </param>
    public GoldenWorld(string themeId)
    {
        // A TMDB key is saved and works: the guide stays closed until asked, and every page shows TMDB data.
        new SettingsStore(SettingsPath).Save(new AppSettings { TmdbKey = "golden-frames-key", ThemeId = themeId });
        Hub.SetOnline(true);
        Hub.SetKeyState(KeyState.Ok);
        Titles = new Titles(Library, Hub)
        {
            Posters = new PosterLoader((path, _, _) => Task.FromResult(_posters.GetValueOrDefault(path))),
        };
        Library.FolderRows.Add(FakeLibrary.Folder(1, @"D:\Films"));
        Library.FolderRows.Add(FakeLibrary.Folder(2, @"D:\Shows"));
        Fill();
    }

    public ActivityHub Hub { get; } = new();

    public FakeLibrary Library { get; } = new();

    public Titles Titles { get; }

    public FakeWatchlist Watchlist { get; } = new();

    public string SettingsPath => Path.Combine(_dir, "settings.json");

    /// <summary>The show the title baselines open: three seasons, rated, some episodes watched or missing.</summary>
    public const int ShowId = 40;

    /// <summary>The film the film baseline opens: half watched, with a poster, genres and an overview.</summary>
    public const int FilmId = 13;

    /// <summary>
    /// The main window's view model, built as <see cref="HomeViewModelTests"/> builds it, with the watchlist and the
    /// guide the app gives an owner. No player is found: a found one would show this PC's paths and icons.
    /// </summary>
    public MainWindowViewModel Shell()
    {
        var store = new SettingsStore(SettingsPath);
        var settings = new SettingsViewModel(store, new PlayerDetector(_ => false, () => [], Hub), Hub,
            () => Task.FromResult<string?>(null), _ => { });
        return new MainWindowViewModel(Library, new StatusBarViewModel(Hub), new ActivityPanelViewModel(Hub), Hub,
            new FoldersViewModel(Library, new IdleFolderActions(), Hub, () => Task.FromResult<string?>(null),
                _ => Task.FromResult(true)),
            settings, Titles.Posters, Titles.Services() with { Watchlist = Watchlist }, timeProvider: Titles.Clock,
            guide: new GuideViewModel(store, settings, Hub));
    }

    private static readonly DateTime Added = new(2026, 3, 1, 12, 0, 0);

    private static readonly (string Name, int Year, double Rating)[] Films =
    [
        ("Arrival", 2016, 7.6),
        ("The Assassination of Jesse James by the Coward Robert Ford", 2007, 7.4),
        ("Blade Runner 2049", 2017, 7.6),
        ("Columbus", 2017, 7.2),
        ("Dune: Part Two", 2024, 8.1),
        ("Ex Machina", 2014, 7.6),
        ("First Reformed", 2017, 7.0),
        ("Her", 2013, 7.9),
        ("In the Mood for Love", 2000, 8.1),
        ("Leave No Trace", 2018, 7.1),
        ("Moon", 2009, 7.6),
        ("Paterson", 2016, 7.3),
        ("Past Lives", 2023, 7.8),
        ("Stalker", 1979, 8.0),
    ];

    private static readonly (string Name, int Year, int? End, double Rating)[] Shows =
    [
        ("Brassic", 2019, null, 7.9),
        ("Dark", 2017, 2020, 8.4),
        ("Halt and Catch Fire", 2014, 2017, 8.0),
        ("Mr. Robot", 2015, 2019, 8.2),
    ];

    private void Fill()
    {
        for (var i = 0; i < Films.Length; i++)
        {
            var (name, year, rating) = Films[i];
            var id = i + 1;
            // Columbus has no poster: its card shows the placeholder with its name.
            var poster = name == "Columbus" ? null : Poster(id);
            var watched = id % 3 == 0;
            Library.TitleCards.Add(FakeLibrary.Card(id, name, year: year, poster: poster, added: Added.AddDays(-id)) with
            {
                Rating = rating,
                Watched = watched,
                State = new CardState(CanPlay: true, Resumes: false, AnyWatched: watched, AllWatched: watched, OnDisk: true,
                    HiddenByEdit: false),
            });
        }

        for (var i = 0; i < Shows.Length; i++)
        {
            var (name, year, end, rating) = Shows[i];
            var id = ShowId + i;
            Library.TitleCards.Add(FakeLibrary.Card(id, name, TitleKind.Show, year, Poster(id), Added.AddDays(-2 * i)) with
            {
                EndYear = end,
                Rating = rating,
            });
        }

        Library.Recent.AddRange(Library.TitleCards.Where(c => c.TitleId is 2 or 4 or 5 or 8 or 13 or ShowId or ShowId + 1));
        Library.Continue.Add(Resume(5, "Dune: Part Two", null, null, 3100, 9960, 0));
        Library.Continue.Add(Resume(ShowId, "Brassic", "S02E05", "The Raid", 900, 2700, 1) with { Kind = TitleKind.Show });
        Library.Continue.Add(Resume(13, "Past Lives", null, null, 4200, 6360, 2));
        Library.Continue.Add(Resume(ShowId + 3, "Mr. Robot", "S01E02", "eps1.1_ones-and-zer0es.mpeg", 0, 2940, 3) with
        {
            Kind = TitleKind.Show,
            IsNext = true,
        });

        AddShowPage();
        AddFilmPage();
        AddCollections();
        AddWatchlist();
        AddSearch();
    }

    private void AddFilmPage()
    {
        Library.Details[FilmId] = FakeLibrary.Movie(FilmId, "Past Lives", position: 4200) with
        {
            Year = 2023,
            Overview = "Nora and Hae Sung, two deeply connected childhood friends, are separated after Nora's family " +
                       "emigrates from South Korea. Twenty years later, they are reunited for one fateful week.",
            Rating = 7.8,
            PosterPath = Poster(FilmId),
            Facts = new TitleFacts(["Drama", "Romance"], [], []),
        };
        Library.Next[FilmId] = FilmId * 10; // its one file, which Movie names after the id
    }

    private void AddCollections()
    {
        Library.CollectionRows.Add((1, "Slow cinema", [14, 9, 7, 12]));
        Library.CollectionRows.Add((2, "Science fiction", [1, 3, 6, 11, 5]));
        Library.CollectionRows.Add((3, "Comfort shows", [ShowId, ShowId + 2]));
        Library.CollectionRows.Add((4, "Rainy Sunday", [8]));
    }

    private void AddWatchlist()
    {
        (int TmdbId, TitleKind Kind, string Name, int Year, double Rating, int? LibraryId, string Genre)[] entries =
        [
            (501, TitleKind.Movie, "Aftersun", 2022, 7.7, null, "Drama"),
            (502, TitleKind.Show, "Severance", 2022, 8.4, null, "Science Fiction"),
            (503, TitleKind.Movie, "Drive My Car", 2021, 7.6, null, "Drama"),
            (504, TitleKind.Movie, "Perfect Days", 2023, 7.8, null, "Drama"),
            (505, TitleKind.Movie, "Ex Machina", 2014, 7.6, 6, "Science Fiction"),
            (506, TitleKind.Show, "The Bear", 2022, 8.1, null, "Comedy"),
        ];
        foreach (var (tmdbId, kind, name, year, rating, libraryId, genre) in entries)
        {
            Watchlist.Listed.Add(new WatchlistEntry(tmdbId, kind, name, year, null, Poster(tmdbId), rating,
                Added.AddDays(tmdbId - 510), libraryId, new TitleFacts([genre], [], [])));
        }
    }

    // "dark" finds one show in the library and three films online.
    private void AddSearch()
    {
        Library.LocalSearch = query => Library.TitleCards
            .Where(c => c.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var (tmdbId, name, year, rating) in new[] { (601, "Dark City", 1998, 7.3), (602, "The Dark Knight", 2008, 8.5),
                     (603, "Dark Waters", 2019, 7.1) })
            Titles.Search.Candidates.Add(new SearchCandidate(tmdbId, TitleKind.Movie, name, null, year, 30, rating, Poster(tmdbId), null));
    }

    private ContinueItem Resume(
        int titleId, string name, string? label, string? episode, double position, double duration, int order) =>
        new(titleId, titleId * 10, TitleKind.Movie, name, label, episode, Poster(titleId), position, duration, false, false,
            Added.AddHours(-order), Rating: 7.8);

    // Brassic: season 1 watched, season 2 half-way with one episode without a file, season 3 not in the library yet.
    private void AddShowPage()
    {
        var tmdbId = 100 + ShowId;
        int[] counts = [6, 8, 6];
        string[][] names =
        [
            ["Pilot", "The Pikey Tooth Fairy", "The Gold", "The Cards", "The Lock-In", "The Raid on the Cannabis Farm"],
            ["Dylan's Back", "The Wedding", "Prison Break", "The Party", "The Raid", "The Clinic", "The Funeral", "Christmas"],
            ["Return of the Mack", "The Boat", "Stag Do", "The Wake", "Vinnie's Birthday", "The Heist"],
        ];
        var seasons = new List<SeasonView>();
        for (var s = 1; s <= counts.Length; s++)
        {
            var episodes = new List<EpisodeRow>();
            for (var e = 1; e <= counts[s - 1]; e++)
            {
                int? fileId = s == 3 || (s == 2 && e == 7) ? null : 1000 + s * 100 + e;
                var watched = s == 1 || (s == 2 && e < 5);
                var position = s == 2 && e == 5 ? 900 : 0;
                episodes.Add(FakeLibrary.Episode(s * 100 + e, s, e, names[s - 1][e - 1], fileId, watched, position) with
                {
                    AirDate = $"20{18 + s}-0{e % 9 + 1}-15",
                    RuntimeMin = 45,
                });
            }

            seasons.Add(FakeLibrary.Season(ShowId, s, [.. episodes]));
            Titles.Search.Seasons[(tmdbId, s)] = new SeasonDetails(s, Enumerable.Range(1, counts[s - 1])
                .Select(e => new EpisodeDetails(s, e, names[s - 1][e - 1], 45, new DateOnly(2018 + s, e % 9 + 1, 15),
                    $"Vinnie and the gang, episode {e}.", 6.5 + (s * 7 + e * 3) % 25 / 10.0, 120 + e, Still(s, e)))
                .ToList());
        }

        Library.Details[ShowId] = FakeLibrary.Show(ShowId, "Brassic", [.. seasons]) with
        {
            Year = 2019,
            EndYear = null,
            Overview = "Vinnie and his oldest friends live on the wrong side of the law in a small northern town, chasing one " +
                       "scheme after another while trying to keep their lives, their families and each other together.",
            Rating = 7.9,
            PosterPath = Poster(ShowId),
            Facts = new TitleFacts(["Comedy", "Crime", "Drama"], [], []),
        };
        Library.Next[ShowId] = 1205;
    }

    private string Poster(int id) => Picture($"/poster{id}.jpg", 342, 513, id);

    private string Still(int season, int episode) => Picture($"/still{season}{episode}.jpg", 300, 169, season * 10 + episode);

    // A two-colour picture whose colours follow the id, so neighbouring cards can be told apart in a frame.
    private string Picture(string path, int width, int height, int seed)
    {
        if (_posters.ContainsKey(path)) return path;

        var file = Path.Combine(_dir, path.TrimStart('/').Replace(".jpg", ".png", StringComparison.Ordinal));
        var hue = seed * 47 % 360;
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint())
        {
            paint.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, height),
                [SKColor.FromHsl(hue, 55, 45), SKColor.FromHsl((hue + 40) % 360, 60, 18)], SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, width, height, paint);
            paint.Shader = null;
            paint.Color = SKColor.FromHsl((hue + 180) % 360, 50, 70);
            canvas.DrawCircle(width * 0.5f, height * 0.38f, width * 0.22f, paint);
        }

        using (var data = bitmap.Encode(SKEncodedImageFormat.Png, 100))
        using (var stream = File.Create(file))
            data.SaveTo(stream);
        _posters[path] = file;
        return path;
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
