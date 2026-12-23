using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>The title page of an archived title, and the ways in and out of the Archive.</summary>
public sealed partial class TitleViewModel
{
    private ArchiveState? _archive;

    /// <summary>"Archived" under the name. A viewer has no Archive, so their page says nothing of it.</summary>
    public bool IsArchived => CanEdit && _archive is not null;

    /// <summary>The library has a file for the title, there or missing. What needs one is offered only then.</summary>
    private bool HasFile => _files.Count > 0;

    public bool ShowPlay => HasFile || !CanEdit;

    /// <summary>Fix match and "Not a movie or show" work on the title's files.</summary>
    public bool CanEditMatch => CanEdit && HasFile;

    public bool CanDelete => CanEdit && HasFile;

    public bool CanMoveToArchive => CanEdit && HasFile && _archive is null;

    public bool CanMoveBack => CanEdit && _archive is { CanReturn: true };

    public bool CanRemoveFromArchive => CanEdit && _archive is { CanReturn: false };

    private void ShowArchive(ArchiveState? archive)
    {
        _archive = archive;
        OnPropertyChanged(nameof(IsArchived));
        OnPropertyChanged(nameof(ShowPlay));
        OnPropertyChanged(nameof(CanEditMatch));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(CanMoveToArchive));
        OnPropertyChanged(nameof(CanMoveBack));
        OnPropertyChanged(nameof(CanRemoveFromArchive));
    }

    // The button that moves it back takes the place of a notice with an Undo.
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task MoveToArchiveAsync() => EditAsync("move to the Archive", () => _s.Edits.MoveToArchive([_titleId]));

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task BackToLibraryAsync() => EditAsync("move back to the library", () => _s.Edits.BackToLibrary([_titleId]));

    /// <summary>Takes the title out of the Archive for good, once the answer is yes.</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task RemoveFromArchiveAsync()
    {
        Notice = null;
        int removed;
        try
        {
            var after = await Task.Run(() => _s.Edits.AfterRemovingFromArchive([_titleId]));
            if (!await _s.Confirm(ArchiveActions.Prompt(Header.Name, after))) return;

            removed = await Task.Run(() => _s.Edits.RemoveFromArchive([_titleId]));
        }
        catch (Exception e)
        {
            _s.Hub.Log(ActivityLevel.Error, $"Couldn't remove from the Archive: {e.Message}");
            return;
        }

        if (removed > 0)
        {
            _nav.Back(); // the title is gone, or only Saved or a collection has it now
            return;
        }

        await RefreshAsync();
        Notice = MissingFiles.NothingRemoved;
    }

    /// <summary>
    /// A page opened by the title's source key (from Saved, a genre's titles or an Activity line) gives way to the page
    /// with the watch history when the title is in the Archive.
    /// </summary>
    private async Task<bool> OpensArchivedAsync()
    {
        if (!IsOnline || _s.Owner is not { } owner) return false;

        int? archived = null;
        await _query.RunAsync(() => owner.ArchivedId(_tmdbId, _onlineKind), id => archived = id);
        if (archived is not { } titleId || _closed) return false;

        _nav.Replace(titleId);
        return true;
    }
}
