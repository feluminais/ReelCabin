using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Storage;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>A page that shows cards a menu can edit.</summary>
public interface ICardPage
{
    /// <summary>
    /// After an edit made to these items from a menu or the selection bar: drops the selection, shows what changed and
    /// keeps the focus near the first of them.
    /// </summary>
    Task AfterEditAsync(IReadOnlyList<PosterItemViewModel> items);

    /// <summary>Raised to put the focus back on a card: the one with this key, else the one at this place. It moves only if the focus was lost.</summary>
    event Action<string?, int>? FocusRequested;
}

/// <summary>A collection and what is in it, for "Add to collection".</summary>
public sealed record CollectionName(int Id, string Name)
{
    /// <summary>The state this was read in, which an edit names so a change made elsewhere since is noticed.</summary>
    public int Revision { get; init; }

    /// <summary>Its library titles, hidden ones too.</summary>
    public IReadOnlySet<int> TitleIds { get; init; } = new HashSet<int>();

    /// <summary>Its watchlist titles whose files are not in the library.</summary>
    public IReadOnlySet<SavedRef> Saved { get; init; } = new HashSet<SavedRef>();

    /// <summary>Whether the card's title is in the collection.</summary>
    public bool Holds(PosterCardViewModel card) =>
        CardMenu.SavedOf(card) is { } saved ? Saved.Contains(saved) : TitleIds.Contains(card.TitleId);
}

/// <summary>
/// What the right-click menu of a card and the selection bar offer, and what each entry does. Only entries that apply
/// are offered. A viewer of a shared library gets no entry that edits it, only their own progress and collections. One
/// serves every page of cards.
/// </summary>
public sealed partial class CardMenu
{
    public const string RemoveFromRecent = "Remove from Recently added";
    public const string RemoveFromContinue = "Remove from Continue watching";

    private const string NameUsed = "Name already used";
    private const string CollectionGone = "The change was not saved because the collection was deleted elsewhere.";
    private const int MaxCollectionName = CollectionStore.MaxNameLength;
    private const int MaxMenuName = 48;

    private readonly TitleServices _s;
    private readonly Action _openSettings;
    private readonly BackgroundQuery _query;
    private readonly BackgroundQuery _playersQuery;

    public CardMenu(TitleServices services, Action openSettings)
    {
        _s = services;
        _openSettings = openSettings;
        _query = new BackgroundQuery(services.Hub, "the collections");
        _playersQuery = new BackgroundQuery(services.Hub, "the players");
    }

    private bool CanEdit => _s.Owner is not null;

    internal bool CanCollect => _s.Collections is not null;

    private CardDialogs Dialogs => _s.Dialogs;

    /// <summary>Every collection, by name, for "Add to collection".</summary>
    public IReadOnlyList<CollectionName> Collections { get; private set; } = [];

    /// <summary>Reads the collections again. Call on the UI thread when the library changes.</summary>
    public Task RefreshCollectionsAsync() => !CanCollect
        ? Task.CompletedTask
        : _query.RunAsync(
            () => _s.Library.Collections(includeHidden: true)
                .Select(c => new CollectionName(c.Id, c.Name)
                {
                    Revision = c.Revision,
                    TitleIds = c.Titles.Select(t => t.TitleId).ToHashSet(),
                    Saved = c.Saved.ToHashSet(),
                })
                .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList(),
            found => Collections = found);

    /// <summary>Every player a file can be opened in, for "Play in".</summary>
    public IReadOnlyList<PlayerChoice> Players { get; private set; } = [];

    /// <summary>Looks for the players again. Call on the UI thread.</summary>
    public Task RefreshPlayersAsync() => Task.WhenAll(
        _playersQuery.RunAsync(_s.Players, found => Players = found),
        _s.RefreshEditedTracksAsync());

    /// <summary>
    /// The menu of one title card, most used first: opening and playing, watched state, collections, edits, the file,
    /// then what hides or removes the title.
    /// </summary>
    public IReadOnlyList<MenuEntry> ForCard(PosterCardViewModel card, ICardPage page)
    {
        IReadOnlyList<PosterCardViewModel> cards = [card];
        var play = new List<MenuEntry>
        {
            new("Open", () =>
            {
                card.OpenTitleCommand.Execute(null);
                return Task.CompletedTask;
            }),
        };
        var file = new List<MenuEntry>();
        if (card.State.CanPlay)
        {
            var header = card.State.Resumes ? "Resume" : "Play";
            var playIn = PlayerChoice.Menu(Players, header + " in", player => PlayAsync(card, player)).FirstOrDefault();
            play.Add(new MenuEntry(header, () => PlayAsync(card)) { Split = playIn });
            if (card.State.Resumes)
                play.Add(new MenuEntry("Play from start", () => PlayAsync(card, fromStart: true)));
            if (Players.Any(p => p.SupportsTrackPreferences))
            {
                play.Add(new MenuEntry("Set audio & subtitles", () => _s.EditTitleTracksAsync(card.TitleId, card.Name, card.FileId))
                {
                    Badge = _s.HasEditedTracks(card.TitleId) ? "edited" : null,
                });
            }
        }

        if (_s.FilesHere && (card.FileId is not null || card.State.OnDisk))
            file.Add(new MenuEntry("Media info", () => _s.ShowMediaInfoAsync(card.TitleId, card.Name, card.FileId)));

        // A Continue watching card stands for its file. Any other for every file of the title.
        if (_s.FilesHere && (card.FileId is not null || card.State.OnDisk || card.State.CanRemoveMissing))
            file.Add(new MenuEntry(TitleServices.RevealEntry, () => _s.RevealAsync(library =>
                card.FileId is { } id ? [id] : library.FileIdsOf(card.TitleId))));

        List<MenuEntry> edits = CanEdit
            ?
            [
                new MenuEntry("Rename", () => RenameAsync(card, page)),
                new MenuEntry("Change poster", () => ChangePosterAsync(card, page)),
            ]
            : [];
        if (CanEdit && HasFile(card))
        {
            edits.Add(new MenuEntry("Fix match", () => FixMatchAsync(card, page)));
            edits.Add(new MenuEntry(AsideActions.One, () => SetAsideAsync(cards, page)));
        }

        var remove = new List<MenuEntry>();
        if (CanEdit) remove.AddRange(HideEntries(cards, page));
        // A viewer may take a card off their own list too.
        if (card.CanRemove) remove.Add(new MenuEntry(RemoveFromRecent, () => DismissRecentAsync(card, page)));
        if (card.Source is ContinueItem) remove.Add(new MenuEntry(RemoveFromContinue, () => DismissContinueAsync(card, page)));
        if (CanEdit) remove.AddRange(DeleteEntries(cards, page));

        return MenuEntry.Grouped(
            play,
            [.. WatchedEntries(cards, page, one: true), .. ResetEntries(cards, page)],
            RateEntries(card),
            CollectionEntries(cards, page),
            edits,
            file,
            remove);
    }

    /// <summary>
    /// What can be done with several title cards at once: the selection bar, which leaves the separators out, and the
    /// menu inside a selection.
    /// </summary>
    public IReadOnlyList<MenuEntry> ForSelection(IReadOnlyList<PosterCardViewModel> cards, ICardPage page)
    {
        if (cards.Count == 0) return [];
        if (!CanEdit) return [.. CollectionEntries(cards, page)];

        return MenuEntry.Grouped(
            [.. WatchedEntries(cards, page, one: false), .. ResetEntries(cards, page)],
            CollectionEntries(cards, page),
            cards.Any(HasFile) ? [new MenuEntry(AsideActions.Many, () => SetAsideAsync(cards, page))] : [],
            [.. HideEntries(cards, page), .. DeleteEntries(cards, page)]);
    }

    /// <summary>The menu of a collection's tile.</summary>
    /// <param name="titles">What the collection holds, whose posters can be its photo.</param>
    public IReadOnlyList<MenuEntry> ForCollection(CollectionTileViewModel tile, ICardPage page, IReadOnlyList<PosterCardViewModel>? titles = null)
    {
        if (!CanCollect) return [];

        var entries = new List<MenuEntry>
        {
            new("Open", () =>
            {
                tile.OpenCommand.Execute(null);
                return Task.CompletedTask;
            }),
            MenuEntry.Separator,
            new("Rename", () => RenameCollectionAsync(tile.Id, tile.Name, [tile], page)),
        };
        if (CanEdit)
        {
            var customization = new List<MenuEntry>
            {
                new("Choose photo", () => ChooseCollectionPhotoAsync(tile.Id, [tile], page)),
                new("Choose drawing", () => ChooseCollectionDrawingAsync(tile, page)),
            };
            if (titles?.Any(t => t.PosterPath is not null) == true)
                customization.Add(new("Choose poster from collection", () => ChooseCollectionPosterAsync(tile, titles, page)));
            if (tile.HasPhoto)
                customization.Add(new("Remove picture", () => EditAsync(
                    "remove the collection's photo", library => library.SetCollectionImage(tile.Id, null), [tile], page)));
            customization.Add(new("Folder colour", () => EditCollectionLookAsync(tile, page)));
            entries.Add(new("Customization") { Submenu = () => customization });
        }

        entries.Add(MenuEntry.Separator);
        entries.Add(new("Delete collection", () => DeleteCollectionAsync(tile.Id, tile.Name, [tile], page)) { IsDanger = true });
        return entries;
    }

    /// <summary>A picture from this PC, placed in the photo editor, as the collection's tile.</summary>
    public async Task ChooseCollectionPhotoAsync(int id, IReadOnlyList<PosterItemViewModel> items, ICardPage page)
    {
        byte[]? picture;
        try
        {
            picture = await Dialogs.PickImage();
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Warning, $"Couldn't read the picture: {e.Message}");
            // The app's own refusals say why in words. Anything else is the system's.
            await Dialogs.Message(e is InvalidDataException ? e.Message : "Couldn't read that picture. Choose a different file.");
            return;
        }

        if (picture is not null) await EditAsync("change the collection's photo", library => library.SetCollectionImage(id, picture), items, page);
    }

    // A copy of a title's poster, so the collection keeps it when the title leaves.
    private async Task ChooseCollectionPosterAsync(CollectionTileViewModel tile, IReadOnlyList<PosterCardViewModel> titles, ICardPage page)
    {
        var saved = false;
        await Dialogs.ChooseCollectionPoster(new CollectionPosterPickerViewModel(tile.Name, titles, _s.Posters, _s.Hub, async picture =>
            saved = await BackgroundWrite.RunAsync(_s.Hub, "change the collection's photo", () => _s.Edits.SetCollectionImage(tile.Id, picture))));
        if (saved) await page.AfterEditAsync([tile]);
    }
    private async Task ChooseCollectionDrawingAsync(CollectionTileViewModel tile, ICardPage page)
    {
        var saved = false;
        await Dialogs.ChooseDrawing(new DrawingPickerViewModel(tile.Name, wide: false, async drawing =>
            saved = await BackgroundWrite.RunAsync(
                _s.Hub, "change the collection's picture", () => _s.Edits.SetCollectionImage(tile.Id, drawing.ToPoster()))));
        if (saved) await page.AfterEditAsync([tile]);
    }

    private async Task EditCollectionLookAsync(CollectionTileViewModel tile, ICardPage page)
    {
        var model = new CollectionLookViewModel(tile, _s.CollectionLooks.App);
        if (!await Dialogs.EditCollectionLook(model) || model.Editor.Look.Color == tile.Look.Color) return;

        await EditAsync("change the folder's colour", library => library.SetCollectionLook(tile.Id, model.Editor.Look), [tile], page);
    }

    public async Task RenameCollectionAsync(int id, string name, IReadOnlyList<PosterItemViewModel> items, ICardPage page)
    {
        var revision = RevisionOf(id);
        var typed = await Dialogs.AskName(new NamePrompt("Rename collection", name, "Save")
        {
            MaxLength = MaxCollectionName,
            Check = text => IsNameUsed(text, id) ? NameUsed : null,
        });
        if (string.IsNullOrWhiteSpace(typed) || typed == name) return;

        await EditCollectionAsync("rename the collection", library => library.RenameCollection(id, typed, revision), items, page);
    }

    public async Task DeleteCollectionAsync(int id, string name, IReadOnlyList<PosterItemViewModel> items, ICardPage page)
    {
        var revision = RevisionOf(id);
        var question = $"Delete collection \"{name}\"? Titles stay in the library.";
        if (!await Dialogs.Confirm(question, "Delete")) return;

        await EditCollectionAsync("delete the collection", library => library.DeleteCollection(id, revision), items, page);
    }

    /// <summary>"Rate". A card that stands for an episode says it rates the show.</summary>
    public IEnumerable<MenuEntry> RateEntries(PosterCardViewModel card) =>
        _s.RateEntry(card.Rated, card.Source is ContinueItem { Kind: TitleKind.Show } or UpcomingEpisode ? "Rate show" : "Rate");

    private IEnumerable<MenuEntry> WatchedEntries(IReadOnlyList<PosterCardViewModel> cards, ICardPage page, bool one)
    {
        // A Continue watching card stands for one file, so it is that file the entry marks, never the whole show. It is
        // listed because it isn't watched yet.
        var episodes = cards.All(c => c.FileId is not null) && cards.Any(c => c.Kind == TitleKind.Show);
        var noun = !episodes ? "" : one ? "episode " : "episodes ";
        if (cards.Any(c => c.FileId is not null || !IsWatched(c)))
            yield return new MenuEntry($"Mark {noun}watched", () => MarkAsync(cards, true, page));
        if (cards.Any(c => c.FileId is null && CanUnmark(c)))
            yield return new MenuEntry("Mark unwatched", () => MarkAsync(cards.Where(c => c.FileId is null).ToList(), false, page));
    }

    // A show's card sets or clears the show's own mark and leaves its episodes alone, so only that mark can be taken
    // back from here. A show with every episode watched has nothing to mark.
    private static bool IsWatched(PosterCardViewModel card) =>
        card.State.AllWatched || (card.Kind == TitleKind.Show && card.State.ShowMarkedWatched);

    private static bool CanUnmark(PosterCardViewModel card) =>
        card.Kind == TitleKind.Show ? card.State.ShowMarkedWatched : card.State.AnyWatched;

    private Task MarkAsync(IReadOnlyList<PosterCardViewModel> cards, bool watched, ICardPage page)
    {
        var titles = cards.Where(c => c.FileId is null).Select(c => c.TitleId).Distinct().ToList();
        var files = cards.Where(c => c.FileId is not null).Select(c => c.FileId!.Value).Distinct().ToList();
        return EditProgressAsync("change the watched state", library => library.MarkWatched(titles, files, watched), cards, page);
    }

    private IEnumerable<MenuEntry> ResetEntries(IReadOnlyList<PosterCardViewModel> cards, ICardPage page)
    {
        // A Continue watching card resets its own file, unless it stands for the next episode, which isn't started.
        var started = cards.Where(c => c.Source is ContinueItem { IsNext: false }).ToList();
        if (started.Count > 0)
        {
            var label = cards.Count == 1 && started[0].Kind == TitleKind.Show ? ProgressReset.ResetEpisode : ProgressReset.Reset;
            var files = started.Select(c => c.FileId!.Value).Distinct().ToList();
            yield return new MenuEntry(label, () => EditProgressAsync("reset the progress", library =>
            {
                foreach (var file in files) library.ResetProgress(file);
            }, cards, page));
        }

        // A show's Continue watching card can also take the whole show back, which is the only way off the list for
        // a card that stands for the next episode.
        var shows = cards.Where(c => c.FileId is not null && c.Kind == TitleKind.Show).ToList();
        if (shows.Count > 0) yield return new MenuEntry(ProgressReset.ResetShow, () => ResetTitlesAsync(shows, page));

        var titles = cards.Where(c => c.FileId is null && SavedOf(c) is null && HasProgress(c)).ToList();
        if (titles.Count > 0) yield return new MenuEntry(ProgressReset.Reset, () => ResetTitlesAsync(titles, page));
    }

    private static bool HasProgress(PosterCardViewModel card) => card.State.AnyWatched || card.State.Resumes || card.State.ShowMarkedWatched;

    // A single movie goes back without a question: little is lost. A show or several titles ask first.
    private async Task ResetTitlesAsync(IReadOnlyList<PosterCardViewModel> cards, ICardPage page)
    {
        var titles = cards.DistinctBy(c => c.TitleId).ToList();
        var prompt = titles.Count > 1 ? ProgressReset.Prompt(titles.Count)
            : titles[0].Kind == TitleKind.Show ? ProgressReset.Prompt(Shorten(titles[0].Name))
            : null;
        if (prompt is not null && !await _s.Confirm(prompt)) return;

        var ids = IdsOf(titles);
        await EditProgressAsync("reset the progress", library => library.ResetTitles(ids), cards, page);
    }

    /// <summary>"Add to collection" for library titles and watchlist titles.</summary>
    public IEnumerable<MenuEntry> CollectionEntries(IReadOnlyList<PosterCardViewModel> cards, ICardPage page)
    {
        if (CanCollect && cards.Count > 0) yield return new MenuEntry("Add to collection") { Submenu = () => AddEntries(cards, page) };
    }

    // Every collection, then a new one. A collection that holds all the cards is ticked, and choosing it takes them out.
    private IReadOnlyList<MenuEntry> AddEntries(IReadOnlyList<PosterCardViewModel> cards, ICardPage page)
    {
        var entries = Collections
            .Select(c =>
            {
                var holdsAll = cards.All(c.Holds);
                return new MenuEntry(Shorten(c.Name), () => SetMembershipAsync(c.Id, cards, !holdsAll, page)) { IsChecked = holdsAll };
            })
            .ToList();
        if (entries.Count > 0) entries.Add(MenuEntry.Separator);
        entries.Add(new MenuEntry("New collection", () => NewCollectionAsync(cards, page)));
        return entries;
    }

    /// <summary>
    /// Puts the cards' titles into the collection, or takes them out, lets the page catch up and says what changed, with
    /// an Undo for the titles that moved.
    /// </summary>
    public async Task SetMembershipAsync(int collectionId, IReadOnlyList<PosterCardViewModel> cards, bool member, ICardPage page)
    {
        var collection = Collections.FirstOrDefault(c => c.Id == collectionId);
        var moved = cards.Where(c => collection?.Holds(c) != member).ToList();
        if (!await ChangeMembershipAsync(collectionId, cards, member, page) || collection is null || moved.Count == 0) return;

        var change = member ? "added to" : "removed from";
        Notice.Show($"{Named(moved)} {change} {Shorten(collection.Name)}", () => ChangeMembershipAsync(collectionId, moved, !member, page));
    }

    private Task<bool> ChangeMembershipAsync(int collectionId, IReadOnlyList<PosterCardViewModel> cards, bool member, ICardPage page)
    {
        var revision = RevisionOf(collectionId);
        return EditCollectionAsync(
            member ? "add to the collection" : "remove from the collection",
            library => SetMembership(library, collectionId, cards, member, revision), cards, page);
    }

    /// <summary>The message after a change, with its Undo.</summary>
    public UndoNoticeViewModel Notice => _s.Notice;

    /// <summary>The edit itself: library titles by their id, watchlist titles, which only the owner has, by their TMDB id.</summary>
    private static void SetMembership(
        ICollectionLibrary library, int collectionId, IReadOnlyList<PosterCardViewModel> cards, bool member, int? revision)
    {
        var titles = cards.Where(c => SavedOf(c) is null).Select(c => c.TitleId).Distinct().ToList();
        if (titles.Count > 0)
        {
            if (member) library.AddToCollection(collectionId, titles, revision);
            else library.RemoveFromCollection(collectionId, titles, revision);
        }

        if (library is not IOwnerLibrary owner) return;

        foreach (var saved in cards.Select(SavedOf).OfType<SavedRef>().Distinct())
        {
            if (member) owner.AddSavedToCollection(collectionId, saved.TmdbId, saved.Kind);
            else owner.RemoveSavedFromCollection(collectionId, saved.TmdbId, saved.Kind);
        }
    }

    /// <summary>The watchlist title a card stands for when its files are not in the library. Null for a library title.</summary>
    public static SavedRef? SavedOf(PosterCardViewModel card) =>
        card.Source is WatchlistEntry { LibraryTitleId: null } entry ? new SavedRef(entry.TmdbId, entry.Kind) : null;

    /// <summary>Asks for a name and makes a collection holding the cards' titles. No cards makes an empty one.</summary>
    public async Task NewCollectionAsync(IReadOnlyList<PosterCardViewModel> cards, ICardPage page)
    {
        if (await AskCollectionNameAsync() is not { } name) return;

        var created = 0;
        var made = await EditCollectionAsync("create the collection", library =>
        {
            created = library.CreateCollection(name, []);
            SetMembership(library, created, cards, member: true, revision: 1);
        }, cards, page);
        if (!made || cards.Count == 0) return;

        Notice.Show($"{Named(cards)} added to {Shorten(name)}", () =>
        {
            var revision = RevisionOf(created);
            return EditCollectionAsync("delete the collection", library => library.DeleteCollection(created, revision), cards, page);
        });
    }

    /// <summary>
    /// Asks for a name, filled in from the filter, and makes a collection that holds what matches it, now and later.
    /// </summary>
    /// <param name="matches">How many titles match now.</param>
    public async Task NewAutoCollectionAsync(TitleFilter filter, int matches)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var suggested = string.Join(", ", FilterBarViewModel.Describe(filter with { Kind = null }, quoted: false));
        if (suggested.Length > MaxCollectionName) suggested = suggested[..MaxCollectionName].TrimEnd();
        if (await AskCollectionNameAsync(suggested, "New matches are added automatically.") is not { } name) return;

        var created = 0;
        if (!await TryEditCollectionAsync(
                "create the collection", library => created = library.CreateCollection(name, [], filter), () => Task.CompletedTask)) return;

        await RefreshCollectionsAsync();
        Notice.Show(matches > 0 ? $"{Plural.Of(matches, "title")} added to {Shorten(name)}" : $"{Shorten(name)} created", async () =>
        {
            var revision = RevisionOf(created);
            await TryEditCollectionAsync("delete the collection", library => library.DeleteCollection(created, revision), () => Task.CompletedTask);
            await RefreshCollectionsAsync();
        });
    }

    /// <summary>Sets what the collection adds by itself. When that fails, the page reloads through <paramref name="reload"/>.</summary>
    public async Task SetCollectionFilterAsync(int collectionId, TitleFilter filter, Func<Task> reload)
    {
        if (await TryEditCollectionAsync("change Auto-add", library => library.SetCollectionFilter(collectionId, filter), reload))
            await RefreshCollectionsAsync();
    }

    private async Task<string?> AskCollectionNameAsync(string suggested = "", string? hint = null)
    {
        var name = await Dialogs.AskName(new NamePrompt("New collection", suggested, "Create")
        {
            Hint = hint,
            MaxLength = MaxCollectionName,
            Check = text => IsNameUsed(text, null) ? NameUsed : null,
        });
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    private bool IsNameUsed(string name, int? except) =>
        Collections.Any(c => c.Id != except && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    private IEnumerable<MenuEntry> HideEntries(IReadOnlyList<PosterCardViewModel> cards, ICardPage page)
    {
        // A title out of sight because of its folder alone is neither: hiding it again or showing it changes nothing.
        if (cards.Any(c => !c.IsHidden && !c.State.HiddenByEdit))
            yield return new MenuEntry("Hide", () => HideAsync(cards, page));
        if (cards.Any(CanShow))
            yield return new MenuEntry("Show", () => EditAsync("show", library => library.SetTitlesHidden(IdsOf(cards), false), cards, page));
    }

    // Through the library the page reads, so a viewer's goes to their own list on the server. No screen lists what was
    // taken off, so the notice is the way back.
    private async Task DismissRecentAsync(PosterCardViewModel card, ICardPage page)
    {
        if (!await ListEditAsync("remove it from Recently added", library => library.DismissRecent(card.TitleId), card, page)) return;

        Notice.Show($"{Named([card])} removed from Recently added", () =>
            ListEditAsync("put it back on Recently added", library => library.RestoreRecent(card.TitleId), card, page));
    }

    private async Task DismissContinueAsync(PosterCardViewModel card, ICardPage page)
    {
        if (!await ListEditAsync("remove it from Continue watching", library => library.DismissContinue(card.TitleId), card, page)) return;

        Notice.Show($"{Named([card])} removed from Continue watching", () =>
            ListEditAsync("put it back on Continue watching", library => library.RestoreContinue(card.TitleId), card, page));
    }

    private async Task<bool> ListEditAsync(string what, Action<ILibrary> edit, PosterCardViewModel card, ICardPage page)
    {
        if (!await BackgroundWrite.RunAsync(_s.Hub, what, () => edit(_s.Library))) return false;

        await page.AfterEditAsync([card]);
        return true;
    }

    // The card leaves the page at once, so the notice offers the way back. Undo shows only the titles this hid.
    private async Task HideAsync(IReadOnlyList<PosterCardViewModel> cards, ICardPage page)
    {
        var hidden = IdsOf(cards.Where(c => !c.State.HiddenByEdit).ToList());
        if (!await EditAsync("hide", library => library.SetTitlesHidden(IdsOf(cards), true), cards, page) || hidden.Count == 0) return;

        Notice.Show($"{Named(cards)} hidden", () => EditAsync("show", library => library.SetTitlesHidden(hidden, false), cards, page));
    }

    // Hidden itself, or through files hidden one by one, which showing the title undoes as well.
    private static bool CanShow(PosterCardViewModel card) =>
        card.State.HiddenByEdit || (card.IsHidden && card.State.HiddenFiles);

    // An archived title is not in the library to be removed from it. "Remove from Archive" is what it has.
    private static bool CanRemoveMissing(PosterCardViewModel card) => card.Archive is null && card.State.CanRemoveMissing;

    // What takes titles out of the library, the most careful first.
    private IEnumerable<MenuEntry> DeleteEntries(IReadOnlyList<PosterCardViewModel> cards, ICardPage page)
    {
        foreach (var entry in ArchiveEntries(cards, page)) yield return entry;
        if (cards.Any(c => c.State.OnDisk))
            yield return new MenuEntry("Delete from disk", () => DeleteAsync(cards, page)) { IsDanger = true };
        if (cards.Any(CanRemoveMissing))
            yield return new MenuEntry(MissingFiles.Remove, () => RemoveMissingAsync(cards, page)) { IsDanger = true };
        foreach (var entry in ForgetEntries(cards, page)) yield return entry;
    }

    // The titles whose files are all gone leave the library. Nothing goes without the answer.
    private async Task RemoveMissingAsync(IReadOnlyList<PosterCardViewModel> cards, ICardPage page)
    {
        var gone = cards.Where(CanRemoveMissing).DistinctBy(c => c.TitleId).ToList();
        if (gone.Count == 0) return;

        int removed;
        try
        {
            var ids = IdsOf(gone);
            var after = await Task.Run(() => _s.Edits.AfterRemovingMissing(TargetKind.Title, ids));
            if (!await _s.Confirm(gone.Count == 1 ? MissingFiles.Prompt(gone[0].Name, after) : MissingFiles.Prompt(gone.Count, after))) return;

            removed = await Task.Run(() => gone.Sum(c => _s.Edits.RemoveMissing(TargetKind.Title, c.TitleId)));
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't remove from the library: {e.Message}");
            return;
        }

        await page.AfterEditAsync([.. gone]);
        if (removed == 0) await Dialogs.Message(MissingFiles.NothingRemoved);
    }

    private async Task DeleteAsync(IReadOnlyList<PosterCardViewModel> cards, ICardPage page)
    {
        DeletePreview preview;
        try
        {
            var ids = IdsOf(cards);
            preview = await Task.Run(() => _s.Edits.PreviewDelete(ids));
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't load the files to delete: {e.Message}");
            return;
        }

        if (preview.Files.Count == 0)
        {
            await Dialogs.Message(DiskDelete.NothingToDelete);
            return;
        }

        // Nothing is ever deleted without this answer.
        if (!await _s.ConfirmDelete(preview)) return;

        var (lines, anyKept) = await DiskDelete.RunAsync(_s.Edits, _s.Hub, preview);
        await page.AfterEditAsync([.. cards]);
        if (anyKept) await Dialogs.Message(string.Join(Environment.NewLine, lines));
    }

    /// <summary>Plays or resumes a title, as its menu's Play does: a film's file, or a show's next episode.</summary>
    public Task PlayTitleAsync(int titleId) => PlayAsync(null, titleId);

    private Task PlayAsync(PosterCardViewModel card, string? playerId = null, bool fromStart = false) =>
        PlayAsync(card.FileId, card.TitleId, playerId, fromStart: fromStart);

    /// <param name="playerId">The player for this one start. Null for the chosen one.</param>
    private async Task PlayAsync(int? fileId, int titleId, string? playerId = null, bool chooseTracks = false, bool fromStart = false)
    {
        try
        {
            // Finding the player and the next file can touch a slow drive.
            var (player, file) = await Task.Run(() => (chooseTracks ? null : playerId ?? _s.PlayerName(),
                fileId ?? _s.Library.NextEpisodeFileId(titleId)));
            if (chooseTracks)
            {
                if (file is { } selected) await _s.Launcher.PlayWithTracksAsync(selected);
                else await Dialogs.Message("Nothing to play");
            }
            else if (player is null) _openSettings();
            else if (file is { } id) await _s.Launcher.PlayAsync(id, playerId, fromStart);
            else await Dialogs.Message("Nothing to play");
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't start playback: {e.Message}");
        }
    }

    private async Task RenameAsync(PosterCardViewModel card, ICardPage page)
    {
        var typed = await Dialogs.AskName(new NamePrompt("Rename", card.Name, "Save")
        {
            AllowEmpty = true,
            Hint = "Leave empty for the original name",
        });
        if (typed is null || typed == card.Name) return;

        await EditAsync("rename", library => library.Rename(TargetKind.Title, card.TitleId, typed.Length == 0 ? null : typed), [card], page);
    }

    private async Task ChangePosterAsync(PosterCardViewModel card, ICardPage page)
    {
        if (await _s.ChangePosterAsync(card.TitleId, card.Name)) await page.AfterEditAsync([card]);
    }

    // Every file of the titles, and with a folder chosen whatever else is in it.
    private async Task SetAsideAsync(IReadOnlyList<PosterCardViewModel> cards, ICardPage page)
    {
        IReadOnlyList<int> files = [];
        if (!await BackgroundWrite.RunAsync(_s.Hub, "load the titles' files",
                () => files = [.. cards.Where(HasFile).SelectMany(c => _s.Edits.FileIdsOf(c.TitleId)).Distinct()])) return;

        var outcome = await AsideActions.AskAsync(_s, cards.Count == 1 ? cards[0].Name : Plural.Of(cards.Count, "title"), files);
        if (outcome == AsideOutcome.Failed) await Dialogs.Message(AsideActions.Problem);
        if (outcome == AsideOutcome.Done) await CatchUpAsync(cards, page);
    }

    private async Task FixMatchAsync(PosterCardViewModel card, ICardPage page)
    {
        if (MatchProblems.Of(_s.Hub.Current) is { } unreachable)
        {
            await Dialogs.Message(unreachable);
            return;
        }

        try
        {
            if (await Task.Run(() => _s.Library.Title(card.TitleId)) is not { } title) return;

            // Every file of the title, the versions and missing files its page doesn't list included.
            var files = await Task.Run(() => _s.Edits.FileIdsOf(card.TitleId));
            if (files.Count == 0 || await MatchMover.AskAsync(_s, files, title.Name, title.Kind, title.PickedByHand) is not { } answer) return;

            int moved;
            string? problem;
            if (answer.Pick is { } choice)
            {
                (moved, problem) = await MatchMover.MoveAsync(_s.Edits, _s.Hub, files, choice, showOnly: answer.ShowOnly);
            }
            else
            {
                (var queued, problem) = await MatchMover.ForgetAsync(_s.Edits, _s.Hub, card.TitleId);
                moved = queued.Count;
            }

            if (moved > 0)
            {
                _ = MatchMover.IdentifyRestAsync(_s);
                await page.AfterEditAsync([card]);
            }

            if (problem is not null) await Dialogs.Message(problem);
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't fix the match: {e.Message}");
        }
    }

    // On the thread pool, then the page catches up. A failed edit is logged, the page stays as it is and the answer is false.
    private async Task<bool> EditAsync(string what, Action<IOwnerLibrary> edit, IReadOnlyList<PosterItemViewModel> items, ICardPage page)
    {
        if (!await BackgroundWrite.RunAsync(_s.Hub, what, () => edit(_s.Edits))) return false;

        await CatchUpAsync(items, page);
        return true;
    }

    // Through the library the page reads: a viewer's progress is their own, on the server.
    private async Task<bool> EditProgressAsync(string what, Action<ILibrary> edit, IReadOnlyList<PosterItemViewModel> items, ICardPage page)
    {
        if (!await BackgroundWrite.RunAsync(_s.Hub, what, () => edit(_s.Library))) return false;

        await CatchUpAsync(items, page);
        return true;
    }

    private async Task<bool> EditCollectionAsync(
        string what, Action<ICollectionLibrary> edit, IReadOnlyList<PosterItemViewModel> items, ICardPage page)
    {
        if (!await TryEditCollectionAsync(what, edit, () => page.AfterEditAsync(items))) return false;

        await CatchUpAsync(items, page);
        return true;
    }

    /// <summary>
    /// Runs an edit of a collection on the thread pool. When another device of this account changed or deleted the
    /// collection meanwhile, or the shared library is too old for the edit, nothing is saved: the page loads what is
    /// there now, through <paramref name="reload"/>, and a message says so. The answer is then false, as after any other
    /// failure, which is logged.
    /// </summary>
    private async Task<bool> TryEditCollectionAsync(string what, Action<ICollectionLibrary> edit, Func<Task> reload)
    {
        if (_s.Collections is not { } library) return false;

        string? conflict = null;
        var ran = await BackgroundWrite.RunAsync(_s.Hub, what, () =>
        {
            try
            {
                edit(library);
            }
            catch (Exception e) when (e is CollectionChangedException or NotSupportedException)
            {
                conflict = e.Message;
            }
            catch (ArgumentException)
            {
                conflict = CollectionGone;
            }
        });
        if (conflict is null) return ran;

        await RefreshCollectionsAsync();
        await reload();
        await Dialogs.Message(conflict);
        return false;
    }

    /// <summary>
    /// Puts one title into a collection or takes it out while its page adds titles: the page has ticked the card already
    /// and reloads only when that turns out wrong.
    /// </summary>
    public Task ToggleMembershipAsync(int collectionId, PosterCardViewModel card, bool member, Func<Task> reload)
    {
        var revision = RevisionOf(collectionId);
        return TryEditCollectionAsync(
            "change the collection", library => SetMembership(library, collectionId, [card], member, revision), reload);
    }

    private int? RevisionOf(int collectionId) => Collections.FirstOrDefault(c => c.Id == collectionId)?.Revision;

    private async Task CatchUpAsync(IReadOnlyList<PosterItemViewModel> items, ICardPage page)
    {
        await RefreshCollectionsAsync();
        await page.AfterEditAsync(items);
    }

    private static List<int> IdsOf(IReadOnlyList<PosterCardViewModel> cards) => cards.Select(c => c.TitleId).Distinct().ToList();

    internal static string Named(IReadOnlyList<PosterCardViewModel> cards) => cards.Count == 1 ? Shorten(cards[0].Name) : $"{cards.Count} titles";

    internal static string Shorten(string name) => name.Length <= MaxMenuName ? name : name[..(MaxMenuName - 1)].TrimEnd() + "…";
}
