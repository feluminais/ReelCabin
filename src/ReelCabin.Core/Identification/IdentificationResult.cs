using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Identification;

/// <summary>
/// <see cref="Limited"/>: the app's own request limit is used up. The connection is fine, so it is not Offline.
/// <see cref="Failed"/>: the source answered with an error. That can be about this one file, so it is not Offline either.
/// </summary>
public enum IdentificationStatus { Matched, NeedsReview, Offline, NoKey, KeyRejected, Limited, Failed }

/// <summary>What the identifier decided for one file.</summary>
/// <param name="Title">The movie or show. A known show stays attached when its episode needs review.</param>
/// <param name="Episodes">The episodes the file holds, ordered by number. Empty for movies, unmatched files and a show file whose title names no episode TMDB has.</param>
/// <param name="Confidence">1 for an id match, the winning score for a scored match, the best score for a review, 0 otherwise.</param>
/// <param name="Candidates">The top five candidates by score, best first. Empty for a match found by id.</param>
/// <param name="Source">"id_tag" for a name tag or nfo id, "auto" for a scored match or a review, "none" when the provider could not answer.</param>
/// <param name="Problem">Why the provider could not answer, with its service and the time it gave. Null when it answered.</param>
/// <param name="Part">The file is this part of its one episode (see <see cref="EpisodeMatch.Part"/>). Null for a whole file.</param>
public sealed record IdentificationResult(
    IdentificationStatus Status,
    TitleDetails? Title,
    IReadOnlyList<EpisodeDetails> Episodes,
    double Confidence,
    IReadOnlyList<SearchCandidate> Candidates,
    string Source,
    MetadataProblem? Problem = null,
    int? Part = null);
