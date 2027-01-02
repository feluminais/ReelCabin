using CommunityToolkit.Mvvm.ComponentModel;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>"My rating" in the Filters panel, which pages of the library's and the saved titles offer.</summary>
public sealed partial class FilterBarViewModel
{
    // The value is the lowest rating that passes. 0 stands for no rating at all.
    private static readonly FilterChoice[] MyRatingChoices =
    [
        new("Any", null), new("Rated", 1), new("Not rated", 0),
        new("★ 50+", 50), new("★ 60+", 60), new("★ 70+", 70), new("★ 80+", 80), new("★ 90+", 90),
    ];

    public IReadOnlyList<FilterChoice> MyRatings => MyRatingChoices;

    /// <summary>Titles can be rated on this PC.</summary>
    [ObservableProperty]
    public partial bool ShowMyRating { get; private set; }

    [ObservableProperty]
    public partial FilterChoice? SelectedMyRating { get; set; } = MyRatingChoices[0];

    partial void OnSelectedMyRatingChanged(FilterChoice? value) => Raise();

    private int? MinimumOfMine => ShowMyRating ? SelectedMyRating?.Value as int? : null;

    /// <summary>The row comes and goes with the addon that keeps the ratings. Without it the pick filters nothing.</summary>
    internal void OfferMyRating(bool offer)
    {
        ShowMyRating = offer;
        RaiseSummary();
    }

    internal bool MineMatches(PosterCardViewModel card) =>
        MinimumOfMine is not { } lowest || (lowest == 0 ? card.MyRating is null : card.MyRating >= lowest);
}
