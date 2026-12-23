using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>Moving titles into and out of the Archive.</summary>
public sealed partial class CardMenu
{
    private static bool HasFile(PosterCardViewModel card) => card.Source is not TitleCard { NoFile: true };

    private static bool CanArchive(PosterCardViewModel card) => card.Archive is null && HasFile(card);

    // In the selection bar too, where each entry acts on the cards it applies to.
    private IEnumerable<MenuEntry> ArchiveEntries(IReadOnlyList<PosterCardViewModel> cards, ICardPage page)
    {
        if (cards.Any(CanArchive)) yield return new MenuEntry(ArchiveActions.Move, () => MoveToArchiveAsync(cards, page));
        if (cards.Any(c => c.Archive is { CanReturn: true }))
            yield return new MenuEntry(ArchiveActions.Return, () => BackToLibraryAsync(cards, page));
    }

    private IEnumerable<MenuEntry> ForgetEntries(IReadOnlyList<PosterCardViewModel> cards, ICardPage page)
    {
        if (cards.Any(c => c.Archive is { CanReturn: false }))
            yield return new MenuEntry(ArchiveActions.Remove, () => RemoveFromArchiveAsync(cards, page)) { IsDanger = true };
    }

    // The card leaves the page at once, so the notice offers the way back, as it does after Hide.
    private async Task MoveToArchiveAsync(IReadOnlyList<PosterCardViewModel> cards, ICardPage page)
    {
        var moving = cards.Where(CanArchive).DistinctBy(c => c.TitleId).ToList();
        var ids = IdsOf(moving);
        if (!await EditAsync("move to the Archive", library => library.MoveToArchive(ids), cards, page)) return;

        Notice.Show($"{Named(moving)} moved to the Archive", () =>
            EditAsync("move back to the library", library => library.BackToLibrary(ids), cards, page));
    }

    private async Task BackToLibraryAsync(IReadOnlyList<PosterCardViewModel> cards, ICardPage page)
    {
        var moving = cards.Where(c => c.Archive is { CanReturn: true }).ToList();
        var ids = IdsOf(moving);
        if (!await EditAsync("move back to the library", library => library.BackToLibrary(ids), cards, page)) return;

        Notice.Show($"{Named(moving)} moved to the library", () =>
            EditAsync("move to the Archive", library => library.MoveToArchive(ids), cards, page));
    }

    // The titles go for good. Nothing goes without the answer.
    private async Task RemoveFromArchiveAsync(IReadOnlyList<PosterCardViewModel> cards, ICardPage page)
    {
        var leaving = cards.Where(c => c.Archive is { CanReturn: false }).DistinctBy(c => c.TitleId).ToList();
        var ids = IdsOf(leaving);
        int removed;
        try
        {
            var after = await Task.Run(() => _s.Edits.AfterRemovingFromArchive(ids));
            if (!await _s.Confirm(leaving.Count == 1
                    ? ArchiveActions.Prompt(Shorten(leaving[0].Name), after)
                    : ArchiveActions.Prompt(leaving.Count, after))) return;

            removed = await Task.Run(() => _s.Edits.RemoveFromArchive(ids));
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't remove from the Archive: {e.Message}");
            return;
        }

        await CatchUpAsync([.. leaving], page);
        if (removed == 0) await Dialogs.Message(MissingFiles.NothingRemoved);
    }
}
