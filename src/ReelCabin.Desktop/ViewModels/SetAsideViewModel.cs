using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

/// <param name="Folder">The whole folder. Null for only the videos asked about.</param>
/// <param name="Other">They go to the Other media page. Otherwise they are ignored.</param>
public sealed record SetAsideAnswer(FolderAround? Folder, bool Other);

/// <summary>
/// "Not a movie or show": which videos, the ones asked about or a whole folder they are in, and where they go. A folder
/// says how many videos it has and names the matched titles that would leave the library with it.
/// </summary>
public sealed partial class SetAsideViewModel : ObservableObject
{
    private const int NamedTitles = 3;

    /// <param name="name">The video, or what the videos are ("Dark", "12 videos").</param>
    /// <param name="count">How many videos that is.</param>
    /// <param name="folders">The folders that hold them all, the nearest first.</param>
    /// <param name="hasOtherMedia">There is an Other media page to put them on.</param>
    /// <param name="wholeFolder">A folder was asked about. It is chosen, unless matched titles would leave the library with it.</param>
    public SetAsideViewModel(string name, int count, IReadOnlyList<FolderAround> folders, bool hasOtherMedia, bool wholeFolder = false)
    {
        Name = name;
        HasOtherMedia = hasOtherMedia;
        ToOther = hasOtherMedia;
        // A folder with nothing else in it is the same choice twice.
        var wider = wholeFolder ? folders : folders.Where(f => f.FileCount > count);
        Choices = [new AsideChoice(this, name, count, null), .. wider.Select(f => new AsideChoice(this, FolderItem.NameOf(f.Path), f.FileCount, f))];
        Chosen = wholeFolder && Choices.Count > 1 && Choices[1].Folder!.Titles.Count == 0 ? Choices[1] : Choices[0];
        Chosen.IsChosen = true;
    }

    public string Name { get; }

    public string Title => Choices[0].Count == 1 ? "Not a movie or show" : "Not movies or shows";

    public IReadOnlyList<AsideChoice> Choices { get; }

    /// <summary>There is more than the videos themselves to choose.</summary>
    public bool HasChoices => Choices.Count > 1;

    public AsideChoice Chosen { get; private set; }

    public bool HasOtherMedia { get; }

    /// <summary>They go to the Other media page.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToIgnored), nameof(GoText))]
    public partial bool ToOther { get; set; }

    public bool ToIgnored
    {
        get => !ToOther;
        set => ToOther = !value;
    }

    /// <summary>What a person with their own videos needs to know first. A mark on a folder is also for the videos that come later.</summary>
    public string Note => Chosen.Folder is null ? "Files stay on disk." : "Files stay on disk. Videos added to this folder later are included.";

    /// <summary>"Heat, Alien and 3 more leave the library." Null when no matched title does.</summary>
    public string? Leaving
    {
        get
        {
            if (Chosen.Folder?.Titles is not { Count: > 0 } titles) return null;

            var more = titles.Count - NamedTitles;
            var named = string.Join(", ", titles.Take(NamedTitles));
            return more > 0 ? $"{named} and {more} more leave the library."
                : titles.Count == 1 ? $"{named} leaves the library."
                : $"{string.Join(", ", titles.SkipLast(1))} and {titles[^1]} leave the library.";
        }
    }

    public string GoText => $"{(ToOther ? "Move" : "Ignore")} {Plural.Of(Chosen.Count, "video")}";

    public SetAsideAnswer Answer() => new(Chosen.Folder, ToOther);

    internal void Choose(AsideChoice choice)
    {
        if (ReferenceEquals(Chosen, choice)) return;

        var before = Chosen;
        Chosen = choice;
        before.IsChosen = false;
        foreach (var name in (string[])[nameof(Chosen), nameof(Note), nameof(Leaving), nameof(GoText)]) OnPropertyChanged(name);
    }
}

/// <summary>A line of the dialog: the videos themselves, or a folder.</summary>
public sealed partial class AsideChoice(SetAsideViewModel dialog, string name, int count, FolderAround? folder) : ObservableObject
{
    public string Name => name;

    public int Count => count;

    /// <summary>Empty when the name says it already.</summary>
    public string CountText => Plural.Of(count, "video") is var text && text != name ? text : "";

    public FolderAround? Folder => folder;

    public bool IsFolder => folder is not null;

    /// <summary>The folder's whole path, which its name alone may not tell.</summary>
    public string? Path => folder?.Path;

    [ObservableProperty]
    public partial bool IsChosen { get; set; }

    partial void OnIsChosenChanged(bool value)
    {
        if (value) dialog.Choose(this);
    }
}
