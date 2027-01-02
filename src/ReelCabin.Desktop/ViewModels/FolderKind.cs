using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>An entry of a folder's type list.</summary>
public sealed record FolderKind(FolderContents Contents, string Name)
{
    public static FolderKind Titles { get; } = new(FolderContents.Titles, "Movies and shows");

    public static FolderKind Other { get; } = new(FolderContents.Other, "Other media");

    public static FolderKind Ignored { get; } = new(FolderContents.Ignored, "Ignored");

    public override string ToString() => Name;
}

/// <summary>
/// What is in a folder, as a list to choose from: movies and shows, other media while its addon is on, or nothing the app
/// shows.
/// </summary>
/// <param name="choose">Does what was chosen. The list shows it once the library says so too.</param>
public sealed partial class FolderKindChoice(int folderId, string relPath, Action<FolderKindChoice, FolderContents> choose) : ObservableObject
{
    private FolderKind _shown = FolderKind.Titles;

    public int FolderId => folderId;

    /// <summary>The folder below the library folder. Empty for the library folder itself.</summary>
    public string RelPath => relPath;

    [ObservableProperty]
    public partial IReadOnlyList<FolderKind> Kinds { get; private set; } = [];

    public FolderKind? Kind
    {
        get => _shown;
        set
        {
            if (value is not null && value != _shown) choose(this, value.Contents); // a list reports null while it is rebuilt
        }
    }

    /// <summary>Takes what the library says. Other media reads as ignored without its page.</summary>
    internal void Show(FolderContents contents, bool hasOtherMedia)
    {
        _shown = contents switch
        {
            FolderContents.Titles => FolderKind.Titles,
            FolderContents.Other when hasOtherMedia => FolderKind.Other,
            _ => FolderKind.Ignored,
        };
        // A whole library folder that is to be ignored can be switched off, so it is offered only where it is so already.
        List<FolderKind> kinds = [FolderKind.Titles];
        if (hasOtherMedia) kinds.Add(FolderKind.Other);
        if (relPath.Length > 0 || _shown == FolderKind.Ignored) kinds.Add(FolderKind.Ignored);
        if (!kinds.SequenceEqual(Kinds)) Kinds = kinds;
        OnPropertyChanged(nameof(Kind));
    }

    /// <summary>The list goes back to what the library says, after a choice that failed.</summary>
    internal void Reset() => OnPropertyChanged(nameof(Kind));
}

/// <summary>A folder in a library folder that was marked as something else than movies and shows.</summary>
public sealed class MarkedItem : DiskPlace
{
    internal MarkedItem(MarkedFolder folder, string libraryFolder, FolderKindChoice type)
    {
        Folder = folder;
        Path = System.IO.Path.Combine(libraryFolder, folder.RelPath);
        Name = folder.RelPath;
        Type = type;
    }

    internal MarkedFolder Folder { get; }

    /// <summary>Its path below the library folder.</summary>
    public string Name { get; }

    public string CountText => Plural.Of(Folder.FileCount, "video");

    public FolderKindChoice Type { get; }
}
