using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Library;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>The part of the Filters panel under "More filters": a filter for every tag some of the listed titles have.</summary>
public sealed partial class FilterBarViewModel
{
    private IReadOnlyList<TagFilter>? _tags; // made on first use: picks set by the constructor already read them

    private IReadOnlyList<TagFilter> AllTags => _tags ??= TitleTags.Fields.Select(tag => new TagFilter(tag, Raise)).ToList();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMore))]
    public partial IReadOnlyList<TagFilter> MoreFilters { get; private set; } = [];

    /// <summary>There is something under "More filters".</summary>
    public bool HasMore => MoreFilters.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MoreText))]
    public partial bool ShowsMore { get; private set; }

    public string MoreText => ShowsMore ? "Fewer filters" : "More filters";

    [RelayCommand]
    private void ToggleMore() => ShowsMore = !ShowsMore;

    private IReadOnlyList<TitleTag> PickedTags =>
        AllTags.Where(tag => tag.Picked is not null).Select(tag => new TitleTag(tag.Field, tag.Picked!)).ToList() is { Count: > 0 } picked ? picked : [];

    private void PickTags(IReadOnlyList<TitleTag> picks)
    {
        foreach (var tag in AllTags) tag.Picked = picks.FirstOrDefault(p => p.Field == tag.Field)?.Value;
        if (picks.Count > 0) ShowsMore = true; // a filter that is on is not kept out of sight
        ShowOffered();
    }

    private void OfferTags(IReadOnlyList<TagOptions> options)
    {
        foreach (var tag in AllTags) tag.Offer(options.FirstOrDefault(o => o.Field == tag.Field));
        ShowOffered();
    }

    private void ShowOffered()
    {
        var offered = AllTags.Where(tag => tag.IsOffered).ToList();
        if (!MoreFilters.SequenceEqual(offered)) MoreFilters = offered;
    }
}
