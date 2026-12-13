using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

public sealed partial class FilterBarViewModel
{
    private const int DefaultMinimumVotes = 20;
    private static readonly int[] VoteThresholds = [0, 10, 20, 50, 100, 250, 500, 1000, 2500, 5000, 10000, 50000, 100000];

    private int _voteSourceIndex = 1;
    internal int? PickedVoteSource { get; set; }

    /// <summary>TMDB says how big some of the person's parts are.</summary>
    [ObservableProperty]
    public partial bool ShowPartFilters { get; private set; }

    [ObservableProperty]
    public partial bool ShowVoteFilter { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VoteFilterLabel))]
    public partial bool ShowVoteSourcePicker { get; private set; }

    public IReadOnlyList<string> VoteSourceLabels { get; } = ["IMDb", "TMDB"];

    public int VoteSourceIndex
    {
        get => _voteSourceIndex;
        set
        {
            if (value is < 0 or > 1 || value == _voteSourceIndex) return;

            _voteSourceIndex = value;
            PickedVoteSource = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(VoteFilterLabel));
            Raise();
        }
    }

    internal RatingSource ActiveVoteSource => _voteSourceIndex == 0 ? RatingSource.Imdb : RatingSource.Tmdb;

    public string VoteFilterLabel => ShowVoteSourcePicker ? "Min. votes" : ActiveVoteSource == RatingSource.Imdb ? "Min. IMDb votes" : "Min. TMDB votes";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MinimumVotesText))]
    public partial double VoteThresholdIndex { get; set; } = Array.IndexOf(VoteThresholds, DefaultMinimumVotes);

    public static double LastVoteThresholdIndex => VoteThresholds.Length - 1;

    internal int MinimumVotes => VoteThresholds[Math.Clamp((int)Math.Round(VoteThresholdIndex), 0, VoteThresholds.Length - 1)];

    public string MinimumVotesText => MinimumVotes == 0 ? "Any" : MinimumVotes.ToString("N0", CultureInfo.CurrentCulture);

    partial void OnVoteThresholdIndexChanged(double value) => Raise();

    [ObservableProperty]
    public partial bool MainOnly { get; set; }

    [ObservableProperty]
    public partial bool SecondaryOnly { get; set; }

    partial void OnMainOnlyChanged(bool value) => Raise();

    partial void OnSecondaryOnlyChanged(bool value) => Raise();

    internal void OfferCredits(bool parts, bool hasImdb, bool hasTmdb, RatingSource lead)
    {
        ShowPartFilters = parts;
        ShowVoteFilter = hasImdb || hasTmdb;
        ShowVoteSourcePicker = ShowVoteFilter && hasImdb && hasTmdb;
        var preferred = (hasImdb, hasTmdb) switch
        {
            (true, false) => 0,
            (false, true) => 1,
            (true, true) => PickedVoteSource ?? (lead == RatingSource.Imdb ? 0 : 1),
            _ => _voteSourceIndex,
        };
        if (preferred != _voteSourceIndex)
        {
            _voteSourceIndex = preferred;
            OnPropertyChanged(nameof(VoteSourceIndex));
            OnPropertyChanged(nameof(VoteFilterLabel));
        }
        RaiseSummary();
    }
}
