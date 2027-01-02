using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Addons;

namespace ReelCabin.Desktop.ViewModels;

public sealed partial class EpisodeItem
{
    /// <summary>What a rating of the row is a rating of. Null for a file, and while episodes can't be rated.</summary>
    internal RatingTarget? Rated { get; private set; }

    public bool CanRate => Rated is not null;

    /// <summary>The rating given on this PC, out of 100. Null without one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRated), nameof(RateName))]
    public partial int? MyRating { get; private set; }

    public bool IsRated => MyRating is not null;

    /// <summary>What a screen reader says for the star.</summary>
    public string RateName => MyRating is { } rating ? $"My rating: {rating} of {PersonalRatings.Most}" : "Rate";

    internal void ShowMyRating(RatingTarget? target, PersonalRatings? ratings)
    {
        Rated = target;
        MyRating = target is null ? null : ratings?.Of(target.Key);
        OnPropertyChanged(nameof(CanRate));
        OnPropertyChanged(nameof(HasMenu));
    }

    public IReadOnlyList<MenuEntry> RateMenu() => _page.RateMenu(this);

    [RelayCommand]
    private Task RateAsync() => RateMenu().FirstOrDefault()?.Run?.Invoke() ?? Task.CompletedTask;
}
