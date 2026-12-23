namespace ReelCabin.Core.Remote;

// What the collection routes take. They answer with the collection as it is after the edit (a CollectionView). A field
// is null only in a body that left it out, which is refused. Revision is the one the collection had when the edit was made.

/// <param name="TitleIds">The titles to start with. Null makes an empty collection.</param>
public sealed record CreateCollectionRequest(string? Name, IReadOnlyList<int>? TitleIds = null);

public sealed record RenameCollectionRequest(string? Name, int? Revision);

/// <param name="TitleIds">The titles to add or take out. The server skips any this account can't reach.</param>
public sealed record CollectionTitlesRequest(IReadOnlyList<int>? TitleIds, int? Revision);

/// <param name="Ids">Collection ids, or the title ids of one collection, in their new order. The last order sent stays.</param>
public sealed record CollectionOrderRequest(IReadOnlyList<int>? Ids);

/// <param name="Color">The folder's color, as in <see cref="Library.CollectionLook.Color"/>. Null goes back to the app's. The last one sent stays.</param>
public sealed record CollectionLookRequest(string? Color);
