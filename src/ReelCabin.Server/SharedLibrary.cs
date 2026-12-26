using ReelCabin.Addons;
using ReelCabin.Core.Credits;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Probing;
using ReelCabin.Core.Storage;

namespace ReelCabin.Server;

/// <summary>What the library endpoints read from.</summary>
/// <param name="Owner">The owner's library. Each request goes through <see cref="LocalLibrary.ForViewer"/>.</param>
/// <param name="SearchFor">
/// A search service for this viewer. It must be built on the viewer's own library and take the same viewer, or a
/// search shows titles the viewer can't reach. The search index and season cache live in the service, so keep it
/// between requests.
/// </param>
/// <param name="SavedFor">This viewer's own watchlist, on the viewer's own library.</param>
/// <param name="Prefetch">Fetches images ahead while the server listens, or null to fetch them only as viewers ask.</param>
/// <param name="Probe">Reads what is in a video file. Null answers no Media info.</param>
/// <param name="Credits">Where the credits of each file start. Null answers that for none.</param>
/// <param name="Quality">The module that plays files at a lower quality, asked for per request: it can be turned off at any time.</param>
public sealed record SharedLibrary(
    LocalLibrary Owner, ViewerAccess Access, FileStore Files, ProgressStore Progress, Func<Viewer, ISearchService> SearchFor, ImageCache Images,
    Func<Viewer, Watchlist> SavedFor, ImagePrefetch? Prefetch = null, IMediaInfoProbe? Probe = null,
    CreditsStore? Credits = null, Func<IQualityAddon?>? Quality = null);
