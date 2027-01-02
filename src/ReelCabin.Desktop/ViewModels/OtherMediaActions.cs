using System.Globalization;
using ReelCabin.Addons;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Addons;
using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>What the menus and the selection bar of the Other media page offer, and what each entry does.</summary>
internal sealed class OtherMediaActions(
    TitleServices services, OtherMediaService media, OtherMediaViewModel page, Func<IReadOnlyList<PlayerChoice>> players, Action openSettings)
{
    public const string AddToGroup = "Add to group";
    public const string RemoveFromGroup = "Remove from group";
    public const string MoveBack = "Move to Movies and shows";

    private const int MaxName = 120;
    private const int OfferedFrames = 6;

    private CardDialogs Dialogs => services.Dialogs;

    public IReadOnlyList<MenuEntry> ForVideo(VideoTileViewModel tile)
    {
        IReadOnlyList<VideoTileViewModel> tiles = [tile];
        var header = tile.Resumes ? "Resume" : "Play";
        List<MenuEntry> play =
        [
            new(header, () => PlayAsync(tile.FileId)) { Split = PlayerChoice.Menu(players(), header + " in", player => PlayAsync(tile.FileId, player)).FirstOrDefault() },
        ];
        if (tile.Resumes) play.Add(new("Play from start", () => PlayAsync(tile.FileId, fromStart: true)));

        return MenuEntry.Grouped(
            play,
            MarkEntries(tiles),
            GroupEntries(tiles),
            [new("Rename", () => RenameAsync(tile)), new("Change picture", () => ChangePictureAsync(tile))],
            [
                new("Media info", () => services.ShowMediaInfoAsync(0, tile.Name, tile.FileId)),
                new(TitleServices.RevealEntry, () => services.RevealAsync(_ => [tile.FileId])),
            ],
            [new(MoveBack, () => MoveBackAsync(tiles)), new("Delete from disk", () => DeleteAsync(tile)) { IsDanger = true }]);
    }

    public IReadOnlyList<MenuEntry> ForSelection(IReadOnlyList<VideoTileViewModel> tiles) => MenuEntry.Grouped(
        MarkEntries(tiles), GroupEntries(tiles), [new MenuEntry(MoveBack, () => MoveBackAsync(tiles))]);

    /// <param name="isOpen">The menu of the group's own page.</param>
    public IReadOnlyList<MenuEntry> ForGroup(VideoGroup group, bool isOpen)
    {
        var videos = page.VideosOf(group.Id);
        List<MenuEntry> open = isOpen ? [] :
        [
            new("Open", () =>
            {
                page.OpenGroup(group.Id);
                return Task.CompletedTask;
            }),
        ];
        List<MenuEntry> leave = videos.Count == 0 ? [] : [new(MoveBack, () => MoveBackAsync([.. videos.Select(v => v.File.FileId)], TileOf(group)))];
        return MenuEntry.Grouped(
            open,
            [new("Rename", () => RenameGroupAsync(group)), new("Change picture", () => ChangeGroupPictureAsync(group, videos))],
            [.. leave, new("Delete group", () => DeleteGroupAsync(group)) { IsDanger = true }]);
    }

    private IReadOnlyList<PosterItemViewModel> TileOf(VideoGroup group) => [.. page.Groups.Where(g => g.Key == GroupTileViewModel.KeyOf(group.Id))];

    // ---- Playing ----

    public async Task PlayAsync(int fileId, string? playerId = null, bool fromStart = false)
    {
        try
        {
            if ((playerId ?? await Task.Run(services.PlayerName)) is null) openSettings();
            else await services.Launcher.PlayAsync(fileId, playerId, fromStart);
        }
        catch (Exception e)
        {
            services.Hub.Log(ActivityLevel.Error, $"Couldn't start playback: {e.Message}");
        }
    }

    private IEnumerable<MenuEntry> MarkEntries(IReadOnlyList<VideoTileViewModel> tiles)
    {
        if (tiles.Any(t => !t.IsWatched)) yield return new MenuEntry("Mark watched", () => MarkAsync(tiles, true));
        if (tiles.Any(t => t.IsWatched || t.Resumes)) yield return new MenuEntry("Mark unwatched", () => MarkAsync(tiles, false));
    }

    private async Task MarkAsync(IReadOnlyList<VideoTileViewModel> tiles, bool watched)
    {
        if (await BackgroundWrite.RunAsync(services.Hub, "save the watched state", () => services.Edits.SetOthersWatched(IdsOf(tiles), watched)))
            await page.AfterEditAsync(tiles);
    }

    // ---- Groups ----

    private IEnumerable<MenuEntry> GroupEntries(IReadOnlyList<VideoTileViewModel> tiles)
    {
        yield return new MenuEntry(AddToGroup) { Submenu = () => GroupChoices(tiles) };
        if (tiles.Any(t => t.Video.GroupId is not null)) yield return new MenuEntry(RemoveFromGroup, () => MoveAsync(tiles, null));
    }

    private List<MenuEntry> GroupChoices(IReadOnlyList<VideoTileViewModel> tiles)
    {
        List<MenuEntry> entries = [new("New group", () => NewGroupAsync(tiles))];
        if (page.Shelf.Groups.Count > 0) entries.Add(MenuEntry.Separator);
        entries.AddRange(page.Shelf.Groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).Select(g =>
        {
            var holdsAll = tiles.All(t => t.Video.GroupId == g.Id);
            return new MenuEntry(CardMenu.Shorten(g.Name), () => MoveAsync(tiles, holdsAll ? null : g)) { IsChecked = holdsAll };
        }));
        return entries;
    }

    /// <summary>Asks for a name and makes a group with these videos in it, which may be none.</summary>
    public async Task NewGroupAsync(IReadOnlyList<VideoTileViewModel> tiles)
    {
        var name = await Dialogs.AskName(new NamePrompt("New group", "", "Create") { MaxLength = MaxName, Check = text => Used(text, null) });
        if (string.IsNullOrWhiteSpace(name)) return;

        var back = WhereTheyAre(tiles);
        if (await media.AddGroupAsync(name, IdsOf(tiles)) is not { } made) return;

        await page.AfterEditAsync(tiles);
        if (tiles.Count > 0)
        {
            services.Notice.Show($"{Named(tiles)} added to {CardMenu.Shorten(name)}", async () =>
            {
                await PutBackAsync(back);
                await media.RemoveGroupAsync(made);
                await page.AfterEditAsync([]);
            });
        }
    }

    private async Task MoveAsync(IReadOnlyList<VideoTileViewModel> tiles, VideoGroup? group)
    {
        var moved = tiles.Where(t => t.Video.GroupId != group?.Id).ToList();
        var back = WhereTheyAre(moved);
        if (moved.Count == 0 || !await media.MoveAsync(IdsOf(moved), group?.Id)) return;

        await page.AfterEditAsync(tiles);
        services.Notice.Show(
            group is null ? $"{Named(moved)} removed from the group" : $"{Named(moved)} added to {CardMenu.Shorten(group.Name)}",
            async () =>
            {
                await PutBackAsync(back);
                await page.AfterEditAsync([]);
            });
    }

    private static List<(int? GroupId, int[] FileIds)> WhereTheyAre(IReadOnlyList<VideoTileViewModel> tiles) =>
        [.. tiles.GroupBy(t => t.Video.GroupId).Select(g => (g.Key, g.Select(t => t.FileId).ToArray()))];

    private async Task PutBackAsync(List<(int? GroupId, int[] FileIds)> places)
    {
        foreach (var (group, files) in places) await media.MoveAsync(files, group);
    }

    private async Task RenameGroupAsync(VideoGroup group)
    {
        var name = await Dialogs.AskName(new NamePrompt("Rename group", group.Name, "Save") { MaxLength = MaxName, Check = text => Used(text, group.Id) });
        if (string.IsNullOrWhiteSpace(name) || name == group.Name) return;

        if (await media.RenameGroupAsync(group.Id, name)) await page.AfterEditAsync(TileOf(group));
    }

    private string? Used(string name, int? except) =>
        page.Shelf.Groups.Any(g => g.Id != except && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)) ? "Name already used" : null;

    private async Task DeleteGroupAsync(VideoGroup group)
    {
        if (!await Dialogs.Confirm($"Delete group \"{group.Name}\"? Videos stay in Other media.", "Delete")) return;

        var tile = TileOf(group);
        if (await media.RemoveGroupAsync(group.Id)) await page.AfterEditAsync(tile);
    }

    // ---- Names and pictures ----

    private async Task RenameAsync(VideoTileViewModel tile)
    {
        var fileName = Path.GetFileNameWithoutExtension(tile.Video.File.Path);
        var name = await Dialogs.AskName(new NamePrompt("Rename video", tile.Name, "Save")
        {
            MaxLength = MaxName,
            Placeholder = fileName,
            AllowEmpty = true,
            Hint = "The file on disk keeps its name.",
        });
        if (name is null || name == tile.Name) return;

        if (await media.RenameAsync(tile.FileId, name.Length == 0 || name == fileName ? null : name)) await page.AfterEditAsync([tile]);
    }

    private Task ChangePictureAsync(VideoTileViewModel tile) => PickPictureAsync(
        tile.Name, tile.Video.Picture is not null, picture => media.SetPictureAsync(tile.FileId, picture), [tile], "From the video",
        async (found, ct) =>
        {
            if (services.TakeFrameAt is not { } take) return;

            var path = tile.Video.File.Path;
            if ((tile.LengthS ?? await services.ReadLength(path, ct)) is not { } length) return;

            for (var i = 0; i < OfferedFrames; i++)
            {
                var seconds = Math.Round(length * (i + 0.5) / OfferedFrames, 1);
                if (await take(path, seconds, length, ct) is not { } frame) continue;

                var picture = new VideoPicture(PictureKind.Frame, seconds.ToString(CultureInfo.InvariantCulture));
                found(new FoundPicture(frame, () => media.SetPictureAsync(tile.FileId, picture)));
            }
        });

    private Task ChangeGroupPictureAsync(VideoGroup group, IReadOnlyList<ShelvedVideo> videos) => PickPictureAsync(
        group.Name, group.Picture is not null, picture => media.SetGroupPictureAsync(group.Id, picture), TileOf(group), "From its videos",
        async (found, ct) =>
        {
            if (services.TakeFrame is not { } take) return;

            foreach (var video in videos.Take(OfferedFrames))
            {
                if (await take(video.File.Path, ct) is not { } frame) continue;

                found(new FoundPicture(frame, () => media.SetGroupPictureAsync(group.Id, new VideoPicture(PictureKind.Photo, frame))));
            }
        });

    private async Task PickPictureAsync(
        string name, bool hasOwn, Func<VideoPicture?, Task<bool>> save, IReadOnlyList<PosterItemViewModel> tiles, string foundTitle,
        Func<Action<FoundPicture>, CancellationToken, Task> find)
    {
        var changed = false;
        await Dialogs.ChooseDrawing(new DrawingPickerViewModel(name, wide: true, drawing => Save(new VideoPicture(PictureKind.Drawing, drawing.Key)))
        {
            Title = "Change picture",
            FoundTitle = foundTitle,
            FindPictures = (OfferedFrames, (found, ct) => find(picture => found(picture with { Take = () => Noted(picture.Take()) }), ct)),
            PickPhoto = async () => await Dialogs.PickPicture() is { } path ? await Save(new VideoPicture(PictureKind.Photo, path)) : null,
            UseDefault = hasOwn ? () => Save(null) : null,
        });
        if (changed) await page.AfterEditAsync(tiles);

        Task<bool> Save(VideoPicture? picture) => Noted(save(picture));

        async Task<bool> Noted(Task<bool> saving) => changed = await saving;
    }

    // ---- Leaving the page ----

    private Task MoveBackAsync(IReadOnlyList<VideoTileViewModel> tiles) => MoveBackAsync(IdsOf(tiles), tiles);

    private async Task MoveBackAsync(int[] fileIds, IReadOnlyList<PosterItemViewModel> tiles)
    {
        try
        {
            await AsideActions.AddBackAsync(services, fileIds);
        }
        catch (Exception e)
        {
            services.Hub.Log(ActivityLevel.Error, $"Couldn't move the videos: {e.Message}");
            return;
        }

        await page.AfterEditAsync(tiles);
    }

    private async Task DeleteAsync(VideoTileViewModel tile)
    {
        DeletePreview preview;
        try
        {
            preview = await Task.Run(() => services.Edits.PreviewDeleteFiles([tile.FileId], tile.Name));
        }
        catch (Exception e)
        {
            services.Hub.Log(ActivityLevel.Error, $"Couldn't load the files to delete: {e.Message}");
            return;
        }

        if (preview.Files.Count == 0)
        {
            await Dialogs.Message(DiskDelete.NothingToDelete);
            return;
        }

        // Nothing is ever deleted without this answer.
        if (!await services.ConfirmDelete(preview)) return;

        var (lines, anyKept) = await DiskDelete.RunAsync(services.Edits, services.Hub, preview);
        await page.AfterEditAsync([tile]);
        if (anyKept) await Dialogs.Message(string.Join(Environment.NewLine, lines));
    }

    private static int[] IdsOf(IReadOnlyList<VideoTileViewModel> tiles) => [.. tiles.Select(t => t.FileId)];

    private static string Named(IReadOnlyList<VideoTileViewModel> tiles) =>
        tiles.Count == 1 ? CardMenu.Shorten(tiles[0].Name) : Plural.Of(tiles.Count, "video");
}
