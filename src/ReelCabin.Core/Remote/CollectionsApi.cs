using System.Text.Json.Serialization;
using ReelCabin.Core.Library;

namespace ReelCabin.Core.Remote;

// What the collection routes take. They answer with the collection as it is after the edit (a CollectionView). A field
// is null only in a body that left it out, which is refused. Revision is the one the collection had when the edit was made.

/// <param name="TitleIds">The titles to start with. Null makes an empty collection.</param>
/// <param name="Filter">As in <see cref="CollectionFilterRequest"/>. A server from before filters leaves it out of its answer.</param>
public sealed record CreateCollectionRequest(
    string? Name, IReadOnlyList<int>? TitleIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TitleFilter? Filter = null);

/// <param name="Filter">What matches it is in the collection too. Null turns that off. The last one sent stays.</param>
public sealed record CollectionFilterRequest(TitleFilter? Filter);

public sealed record RenameCollectionRequest(string? Name, int? Revision);

/// <param name="TitleIds">The titles to add or take out. The server skips any this account can't reach.</param>
public sealed record CollectionTitlesRequest(IReadOnlyList<int>? TitleIds, int? Revision);

/// <param name="Ids">Collection ids, or the title ids of one collection, in their new order. The last order sent stays.</param>
public sealed record CollectionOrderRequest(IReadOnlyList<int>? Ids);

/// <param name="Color">The folder's color, as in <see cref="CollectionLook.Color"/>. Null goes back to the app's. The last one sent stays.</param>
public sealed record CollectionLookRequest(string? Color);
