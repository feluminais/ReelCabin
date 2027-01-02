using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Addons;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// The rating someone gives a title or an episode, as it is set: on the title's page, and in the popup that "Rate" opens.
/// </summary>
public sealed partial class MyRatingViewModel : ObservableObject
{
    private readonly PersonalRatings _ratings;
    private readonly UndoNoticeViewModel _notice;

    public MyRatingViewModel(PersonalRatings ratings, RatingTarget target, UndoNoticeViewModel notice)
    {
        _ratings = ratings;
        _notice = notice;
        Target = target;
        Value = ratings.Of(target.Key);
    }

    /// <summary>"★ 87", as it stands on a poster and beside an episode.</summary>
    public static string Format(int rating) => string.Create(CultureInfo.InvariantCulture, $"★ {rating}");

    /// <summary>"S01E04".</summary>
    public static string CodeOf(int season, int episode) => string.Create(CultureInfo.InvariantCulture, $"S{season:00}E{episode:00}");

    public RatingTarget Target { get; }

    /// <summary>What is rated: the title, or "S01E04 · Gray Matter" for an episode.</summary>
    public string Name => Target.Key is not { Season: { } season, Episode: { } episode } ? Target.Name
        : string.IsNullOrEmpty(Target.EpisodeName) ? CodeOf(season, episode)
        : $"{CodeOf(season, episode)} · {Target.EpisodeName}";

    /// <summary>Out of 100. Null without a rating.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRated), nameof(Text))]
    public partial int? Value { get; private set; }

    public bool IsRated => Value is not null;

    /// <summary>The number field. It takes 1 to 100, or nothing to take the rating back. Anything else puts the rating back in it.</summary>
    public string Text
    {
        get => Value?.ToString(CultureInfo.InvariantCulture) ?? "";
        set
        {
            var typed = value?.Trim() ?? "";
            if (typed.Length == 0 && IsRated) ClearCommand.Execute(null);
            else if (int.TryParse(typed, NumberStyles.None, CultureInfo.InvariantCulture, out var rating) && rating is >= 1 and <= PersonalRatings.Most)
                _ = RateAsync(rating);
            else OnPropertyChanged();
        }
    }

    /// <summary>A rating was given or taken back, so the popup can close.</summary>
    public event Action? Done;

    /// <summary>Takes a rating given elsewhere.</summary>
    internal void Sync() => Value = _ratings.Of(Target.Key);

    /// <summary>Shows the rating at once. It goes back when it could not be kept.</summary>
    public async Task RateAsync(int rating)
    {
        await SetAsync(rating);
        Done?.Invoke();
    }

    [RelayCommand]
    private async Task ClearAsync()
    {
        if (Value is not { } old) return;

        if (await SetAsync(null)) _notice.Show($"Rating of {Name} removed", () => SetAsync(old));
        Done?.Invoke();
    }

    private async Task<bool> SetAsync(int? rating)
    {
        Value = rating;
        var kept = await _ratings.SetAsync(Target, rating);
        Sync();
        return kept;
    }
}
