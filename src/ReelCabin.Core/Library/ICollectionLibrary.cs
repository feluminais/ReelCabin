namespace ReelCabin.Core.Library;

/// <summary>
/// A library that takes edits of the viewer's own collections: this PC's, or a shared one, where each account has its
/// own. Every edit can name the <see cref="CollectionView.Revision"/> it was made on. It is then refused with
/// <see cref="Storage.CollectionChangedException"/> when it no longer fits what another device of the account did since,
/// by the rule of <see cref="Storage.CollectionStore"/>. A shared library takes no edit without one.
/// <para>An edit of a collection that is gone, or is another account's, throws <see cref="ArgumentException"/>.</para>
/// </summary>
public interface ICollectionLibrary : ILibrary
{
    /// <summary>Makes a collection holding these titles. None makes an empty one. Returns its id.</summary>
    /// <param name="filter">As <see cref="SetCollectionFilter"/> sets it.</param>
    /// <exception cref="NotSupportedException">The shared library is from before filters. Nothing was made.</exception>
    int CreateCollection(string name, IReadOnlyCollection<int> titleIds, TitleFilter? filter = null);

    /// <summary>
    /// Sets the filter whose matches are in the collection, now and as the library changes, next to the titles added by
    /// hand. A match that is taken out stays out. Null turns it off. The last filter set stays.
    /// </summary>
    /// <exception cref="NotSupportedException">The shared library is from before filters.</exception>
    void SetCollectionFilter(int collectionId, TitleFilter? filter);

    void RenameCollection(int collectionId, string name, int? revision = null);

    /// <summary>Removes the collection. Its titles stay in the library and no file is touched.</summary>
    void DeleteCollection(int collectionId, int? revision = null);

    /// <summary>Adds the titles to the collection. They stay in the other collections they are in.</summary>
    void AddToCollection(int collectionId, IReadOnlyCollection<int> titleIds, int? revision = null);

    /// <summary>Takes the titles out of the collection. The collection stays, even when empty.</summary>
    void RemoveFromCollection(int collectionId, IReadOnlyCollection<int> titleIds, int? revision = null);

    /// <summary>Puts the collections in this order.</summary>
    void ReorderCollections(IReadOnlyList<int> collectionIds);

    /// <summary>Puts the collection's library titles in this order.</summary>
    void ReorderCollection(int collectionId, IReadOnlyList<int> titleIds);
}
