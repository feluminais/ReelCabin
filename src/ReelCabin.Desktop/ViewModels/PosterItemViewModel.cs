using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// What a poster tile in a grid, list or row shows: a title card or a collection. Its pictures are looked for only
/// while a view shows it (<see cref="RequestPoster"/>, <see cref="CancelPoster"/>).
/// </summary>
public abstract partial class PosterItemViewModel : ObservableObject
{
    protected PosterItemViewModel(object source, string key, string name)
    {
        Source = source;
        Key = key;
        Name = name;
    }

    /// <summary>The record this shows. Two refreshes that read equal records can keep the same item.</summary>
    public object Source { get; }

    /// <summary>Identifies the item across refreshes.</summary>
    public string Key { get; }

    public string Name { get; }

    /// <summary>Drawn faded.</summary>
    public virtual bool IsDimmed => false;

    /// <summary>Being dragged: a picture of the card follows the pointer and its place stays empty.</summary>
    [ObservableProperty]
    public partial bool IsCarried { get; set; }

    /// <summary>A poster lookup is queued or running.</summary>
    public abstract bool IsLookingForPoster { get; }

    /// <summary>
    /// Starts finding what isn't found, being found, or missing for good. Call when the item is shown. Safe to call
    /// again: a poster that got no answer (offline) is tried again the next time the item is shown.
    /// </summary>
    public abstract void RequestPoster();

    /// <summary>The item went away (scrolled off, or the page closed): stop looking.</summary>
    public abstract void CancelPoster();

    /// <summary>Builds the right-click menu, set by the page that shows the item. Null offers what the item has of its own.</summary>
    internal Func<IReadOnlyList<MenuEntry>>? Menu { get; set; }

    /// <summary>What the right-click menu offers now. Nothing opens no menu.</summary>
    public virtual IReadOnlyList<MenuEntry> MenuEntries() => Menu?.Invoke() ?? [];

    /// <summary>Clicking the poster.</summary>
    [RelayCommand]
    private void Open() => OnOpen();

    protected abstract void OnOpen();
}
