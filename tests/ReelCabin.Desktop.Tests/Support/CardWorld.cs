using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests.Support;

/// <summary>
/// Pages of cards over a <see cref="FakeLibrary"/> with a real <see cref="CardMenu"/>. Every dialog the menu opens is
/// answered by a field a test sets, and records what it was asked.
/// </summary>
internal sealed class CardWorld
{
    public CardWorld()
    {
        Hub.SetOnline(true);
        Hub.SetKeyState(KeyState.Ok);
        Titles = new Titles(Library, Hub)
        {
            ConfirmDelete = preview =>
            {
                DeletesAsked.Add(preview);
                return Task.FromResult(DeleteAnswer);
            },
        };
    }

    public ActivityHub Hub { get; } = new();

    public FakeLibrary Library { get; } = new();

    public Titles Titles { get; }

    public FakePosterSource PosterSource { get; } = new();

    public AppCapabilities Capabilities { get; set; } = AppCapabilities.Local;

    public List<int> Opened { get; } = [];

    public List<int> Played { get; } = [];

    public int SettingsOpened { get; private set; }

    // ---- What the dialogs answer, and what they were asked ----

    /// <summary>What the name dialog answers. Null cancels.</summary>
    public string? NameAnswer { get; set; }

    /// <summary>Answers the name question instead of <see cref="NameAnswer"/>, for a test with a real dialog.</summary>
    public Func<NamePrompt, Task<string?>>? AskName { get; set; }

    public List<NamePrompt> NamesAsked { get; } = [];

    public bool ConfirmAnswer { get; set; } = true;

    public List<string> Confirmations { get; } = [];

    public bool DeleteAnswer { get; set; } = true;

    public List<DeletePreview> DeletesAsked { get; } = [];

    public Func<PosterPickerViewModel, Task>? OnChoosePoster { get; set; }

    public MatchAnswer? MatchAnswer { get; set; }

    public List<(string Name, TitleKind Kind, bool OfferAutomatic)> MatchesAsked { get; } = [];

    public List<string> Messages { get; } = [];

    public Func<Task<byte[]?>> PickImage { get; set; } = () => Task.FromResult<byte[]?>(null);

    public CardDialogs Dialogs => new(
        prompt =>
        {
            NamesAsked.Add(prompt);
            return AskName?.Invoke(prompt) ?? Task.FromResult(NameAnswer);
        },
        (question, _) =>
        {
            Confirmations.Add(question);
            return Task.FromResult(ConfirmAnswer);
        },
        picker => OnChoosePoster?.Invoke(picker) ?? Task.CompletedTask,
        question =>
        {
            MatchesAsked.Add((question.Name, question.Kind, question.Automatic));
            return Task.FromResult(MatchAnswer);
        },
        message =>
        {
            Messages.Add(message);
            return Task.CompletedTask;
        },
        () => PickImage())
    {
        ChooseCollectionPoster = picker => OnChooseCollectionPoster?.Invoke(picker) ?? Task.CompletedTask,
        ChooseDrawing = picker => OnChooseDrawing?.Invoke(picker) ?? Task.CompletedTask,
        EditCollectionLook = look => Task.FromResult(OnEditCollectionLook?.Invoke(look) ?? false),
        SetAside = Titles.Dialogs.SetAside,
    };

    public Func<CollectionPosterPickerViewModel, Task>? OnChooseCollectionPoster { get; set; }
    public Func<DrawingPickerViewModel, Task>? OnChooseDrawing { get; set; }

    /// <summary>Changes the look as a person would, and answers whether it was saved.</summary>
    public Func<CollectionLookViewModel, bool>? OnEditCollectionLook { get; set; }

    public CollectionLooks CollectionLooks { get; set; } = new();

    /// <summary>A viewer with collections of their own, as the app wires one.</summary>
    public bool CollectsAsViewer { get; set; }

    public TitleServices Services() => Titles.Services() with
    {
        Capabilities = Capabilities,
        Owner = Capabilities.CanEditLibrary ? Library : null, // as the app wires a viewer
        Collections = Capabilities.CanEditLibrary || CollectsAsViewer ? Library : null,
        Dialogs = Dialogs,
        PosterSource = PosterSource,
        CollectionLooks = CollectionLooks,
    };

    private CardMenu? _menu;

    public CardMenu Menu => _menu ??= new CardMenu(Services(), () => SettingsOpened++);

    public PageActions Actions => new(Opened.Add, Played.Add, _ => { });

    public async Task<TitleGridViewModel> Grid(TitleKind kind = TitleKind.Movie)
    {
        await Menu.RefreshCollectionsAsync();
        var grid = new TitleGridViewModel(kind, Library, Hub, Posters.None(), Actions, Capabilities, Menu,
            owner: Capabilities.CanEditLibrary ? Library : null);
        await grid.RefreshAsync();
        return grid;
    }

    public FakeWatchlist Watchlist { get; } = new();

    public List<(int TmdbId, TitleKind Kind)> OpenedOnline { get; } = [];

    public async Task<CollectionsViewModel> Collections()
    {
        await Menu.RefreshCollectionsAsync();
        var page = new CollectionsViewModel(
            Library, Watchlist, Hub, Posters.None(), Opened.Add, (id, kind) => OpenedOnline.Add((id, kind)), Menu,
            looks: CollectionLooks);
        await page.RefreshAsync();
        return page;
    }

    public async Task<ListViewModel> List(ListKind kind)
    {
        await Menu.RefreshCollectionsAsync();
        var list = new ListViewModel(kind, Library, Hub, Posters.None(), Actions, Capabilities, Menu);
        await list.RefreshAsync();
        return list;
    }

    public async Task<HomeViewModel> Home()
    {
        if (Library.FolderRows.Count == 0) Library.FolderRows.Add(FakeLibrary.Folder(1, @"D:\Films")); // Home shows rows only then
        var home = new HomeViewModel(Library, Hub, Posters.None(), Actions, () => { }, () => { }, Capabilities, Menu);
        await home.RefreshAsync();
        return home;
    }

    /// <summary>Movies 1 to n named "Film 001" and on.</summary>
    public void AddFilms(int count)
    {
        for (var i = 1; i <= count; i++) Library.TitleCards.Add(FakeLibrary.Card(i, $"Film {i:000}"));
    }

    /// <summary>Puts titles already added into a collection, as the library would report them.</summary>
    public void AddCollection(int id, string name, params int[] titleIds) => Library.CollectionRows.Add((id, name, titleIds));
}

internal sealed class FakePosterSource : IPosterSource
{
    public List<string> Posters { get; } = [];

    public MetadataUnavailableException? Failure { get; set; }

    public List<(int TmdbId, TitleKind Kind)> Asked { get; } = [];

    public Task<IReadOnlyList<string>> GetPostersAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        Asked.Add((tmdbId, kind));
        return Failure is null ? Task.FromResult<IReadOnlyList<string>>(Posters.ToList()) : Task.FromException<IReadOnlyList<string>>(Failure);
    }
}

internal static class Menus
{
    /// <summary>The words of the entries, with "-" for a separator.</summary>
    public static string[] Headers(this IEnumerable<MenuEntry> entries) =>
        entries.Select(e => e.IsSeparator ? "-" : e.Header).ToArray();

    public static MenuEntry Entry(this IEnumerable<MenuEntry> entries, string header) => entries.Single(e => e.Header == header);

    public static Task Choose(this IEnumerable<MenuEntry> entries, string header) => entries.Entry(header).Run!();

    public static PosterCardViewModel Card(this TitleGridViewModel grid, string name) =>
        grid.Items.OfType<PosterCardViewModel>().Single(c => c.Name == name);

    public static string[] Names(this TitleGridViewModel grid) => grid.Items.Select(i => i.Name).ToArray();

    /// <summary>A card of the open collection, from the library's group or the watchlist's.</summary>
    public static PosterCardViewModel Card(this CollectionsViewModel page, string name) =>
        page.Items.Concat(page.Saved).OfType<PosterCardViewModel>().Single(c => c.Name == name);

    public static string[] Names(this CollectionsViewModel page) => page.Items.Select(i => i.Name).ToArray();

    public static string[] SavedNames(this CollectionsViewModel page) => page.Saved.Select(i => i.Name).ToArray();
}
