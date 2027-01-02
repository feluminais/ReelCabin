using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>The filters as something to keep: made into a collection, shown again and put into words.</summary>
public sealed partial class FilterBarViewModel
{
    /// <summary>
    /// The panel sets what a collection adds by itself: the title is a row in it, in place of the box beside the button,
    /// and counts as a filter.
    /// </summary>
    public bool IsAutoAdd { get; }

    /// <summary>Everything that is asked for, the title and the votes included. "Show hidden" is not part of it.</summary>
    public TitleFilter Full => Current with { Text = string.IsNullOrWhiteSpace(Text) ? null : Text.Trim(), Votes = PickedVotes };

    /// <summary>Makes a collection of what matches. Null where there are no collections to make.</summary>
    public Action? SaveAsCollection { get; init; }

    public bool CanSaveAsCollection => SaveAsCollection is not null;

    /// <summary>A filter is on, or a title is typed.</summary>
    public bool HasFilter => !Full.IsEmpty;

    /// <summary>There is something to keep, and all of it can be: a collection knows nothing of the ratings given on this PC.</summary>
    public bool CanSaveNow => HasFilter && MinimumOfMine is null;

    /// <summary>What to do before the filter can be saved. Null for nothing.</summary>
    public string? SaveProblem => MinimumOfMine is null ? null : "Set My rating to Any first.";

    [RelayCommand]
    private void Save() => SaveAsCollection?.Invoke();

    /// <summary>
    /// Sets the panel to a filter that was kept, or to none, without raising <see cref="Changed"/>. What it asks about is
    /// offered even when no title has it any more.
    /// </summary>
    public void Show(TitleFilter? kept)
    {
        var filter = kept ?? new TitleFilter();
        _quiet = true;
        Text = filter.Text ?? "";
        ActorNames = Keeping(ActorNames, filter.Actor);
        DirectorNames = Keeping(DirectorNames, filter.Director);
        _keptVotes = filter.Votes?.Source;
        PickedVoteSource = _keptVotes is { } source ? (source == RatingSource.Imdb ? 0 : 1) : null;
        MinimumVotesText = filter.Votes?.Min?.ToString(CultureInfo.InvariantCulture);
        MaximumVotesText = filter.Votes?.Max?.ToString(CultureInfo.InvariantCulture);
        Pick(new FilterPicks(
            TypeChoices.FirstOrDefault(c => Equals(c.Value, filter.Kind)),
            filter.Genre is { } genre ? new FilterChoice(genre, genre) : null,
            filter.Actor ?? "",
            filter.Director ?? "",
            filter.Decade is { } decade ? new FilterChoice(DecadeText(decade), decade) : null,
            RatingChoices.FirstOrDefault(c => Equals(c.Value, filter.MinRating)),
            RuntimeChoices.FirstOrDefault(c => Equals(c.Value, filter.Runtime)),
            filter.Language is { } language ? new FilterChoice(TitleFilter.LanguageName(language), language) : null,
            filter.DownloadedOnly,
            filter.Seen) { Tags = filter.Tags });
        OfferVotes();
        _quiet = false;
        RaiseSummary();
    }

    /// <summary>What the filter asks for, a few words each: "Movies", "Comedy", "Unwatched".</summary>
    /// <param name="quoted">The title is in quotes, to tell it from the rest.</param>
    public static IReadOnlyList<string> Describe(TitleFilter filter, bool quoted = true)
    {
        ArgumentNullException.ThrowIfNull(filter);

        string?[] parts =
        [
            filter.Text is { } text ? quoted ? $"\"{text}\"" : text : null,
            Label(TypeChoices, filter.Kind),
            filter.Genre,
            filter.Actor,
            filter.Director,
            filter.Decade is { } decade ? DecadeText(decade) : null,
            filter.MinRating is { } rating ? string.Create(CultureInfo.InvariantCulture, $"★ {rating}+") : null,
            Label(RuntimeChoices, filter.Runtime),
            filter.Language is { } language ? TitleFilter.LanguageName(language) : null,
            filter.DownloadedOnly ? "Downloaded" : null,
            filter.Seen?.ToString(),
            filter.Votes is { } votes ? VotesText(votes) : null,
            .. filter.Tags.Select(tag => tag.Value),
        ];
        return parts.OfType<string>().ToList();
    }

    private static string? Label(FilterChoice[] choices, object? value) =>
        value is null ? null : choices.FirstOrDefault(c => value.Equals(c.Value))?.Label;

    internal static string DecadeText(int decade) => string.Create(CultureInfo.InvariantCulture, $"{decade}s");

    private static string VotesText(VoteRange votes) => (votes.Min, votes.Max) switch
    {
        ({ } min, { } max) => string.Create(CultureInfo.InvariantCulture, $"{min:N0} to {max:N0} votes"),
        (null, { } max) => string.Create(CultureInfo.InvariantCulture, $"Up to {max:N0} votes"),
        ({ } min, null) => string.Create(CultureInfo.InvariantCulture, $"{min:N0}+ votes"),
        _ => "Any votes",
    };

    private static IReadOnlyList<string> Keeping(IReadOnlyList<string> names, string? kept) =>
        kept is null || names.Contains(kept, StringComparer.OrdinalIgnoreCase) ? names : [.. names, kept];
}
