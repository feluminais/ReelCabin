using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using ReelCabin.Core.Library;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

public sealed partial class FilterBarViewModel
{
    private int _voteSourceIndex = 1;
    private (bool HasImdb, bool HasTmdb, RatingSource Lead) _votesOffered;
    private RatingSource? _keptVotes; // what a kept filter asks about is offered whatever the titles have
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

    public string VoteFilterLabel => ShowVoteSourcePicker ? "Votes" : ActiveVoteSource == RatingSource.Imdb ? "IMDb votes" : "TMDB votes";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VoteError))]
    public partial string? MinimumVotesText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VoteError))]
    public partial string? MaximumVotesText { get; set; }

    partial void OnMinimumVotesTextChanged(string? value) => Raise();

    partial void OnMaximumVotesTextChanged(string? value) => Raise();

    private static int Bound(string? text, int empty) => string.IsNullOrWhiteSpace(text) ? empty
        : int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : -1;

    internal int MinimumVotes => Bound(MinimumVotesText, 0);
    internal int MaximumVotes => Bound(MaximumVotesText, int.MaxValue);
    internal bool HasVoteRange => ShowVoteFilter && (MinimumVotes != 0 || !string.IsNullOrWhiteSpace(MaximumVotesText));

    public string? VoteError => MinimumVotes < 0 || MaximumVotes < 0 ? "Enter a whole vote count."
        : MinimumVotes > MaximumVotes ? "The minimum exceeds the maximum." : null;

    private VoteRange? PickedVotes => !HasVoteRange || VoteError is not null ? null
        : new VoteRange(MinimumVotes > 0 ? MinimumVotes : null, MaximumVotes < int.MaxValue ? MaximumVotes : null, ActiveVoteSource);

    /// <summary>A title's vote count lies in the range (see <see cref="VoteRange.Holds"/>), or no range is set.</summary>
    internal bool VotesMatch(int imdbVotes, int tmdbVotes) => PickedVotes?.Holds(imdbVotes, tmdbVotes) ?? true;

    [ObservableProperty]
    public partial bool MainOnly { get; set; }

    [ObservableProperty]
    public partial bool SecondaryOnly { get; set; }

    partial void OnMainOnlyChanged(bool value) => Raise();

    partial void OnSecondaryOnlyChanged(bool value) => Raise();

    internal void OfferCredits(bool parts, bool hasImdb, bool hasTmdb, RatingSource lead)
    {
        ShowPartFilters = parts;
        _votesOffered = (hasImdb, hasTmdb, lead);
        OfferVotes();
        RaiseSummary();
    }

    private void OfferVotes()
    {
        var (hasImdb, hasTmdb, lead) = _votesOffered;
        hasImdb |= _keptVotes == RatingSource.Imdb;
        hasTmdb |= _keptVotes == RatingSource.Tmdb;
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
    }
}
