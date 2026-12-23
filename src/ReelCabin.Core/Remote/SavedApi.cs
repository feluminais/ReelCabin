namespace ReelCabin.Core.Remote;

/// <summary>
/// What taking a title off Saved answers with, and what saving it takes to undo that. A new save leaves both out.
/// </summary>
/// <param name="Added">When the title was saved. Null saves it as of now.</param>
/// <param name="Collections">The places it had in this account's collections, which it left with the list.</param>
public sealed record SavedPlaces(DateTime? Added = null, IReadOnlyList<CollectionPlace>? Collections = null);

public sealed record CollectionPlace(int CollectionId, int Position);
