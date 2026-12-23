using System.Globalization;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>Cards of archived titles.</summary>
public sealed partial class PosterCardViewModel
{
    /// <summary>Set for a title that is archived.</summary>
    public ArchiveState? Archive => (Source as TitleCard)?.Archive;

    /// <summary>The line under the name says how much of a show was watched, so the number of its episodes is not added.</summary>
    private bool SaysProgress { get; init; }

    /// <summary>A card of the Archive page. The line under the name says what was watched, and whether files are still there.</summary>
    public static PosterCardViewModel For(ArchivedTitle title, PosterLoader loader, Action<PosterCardViewModel> open) =>
        new(title.Card, $"t{title.Card.TitleId}", title.Card.TitleId, null, title.Card.Name, ArchiveLine(title), null,
            title.Card.PosterPath, 0, title.Card.Hidden, loader, open)
        {
            Kind = title.Card.Kind,
            IsHidden = title.Card.Hidden,
            Ratings = RatingsOf(title.Card),
            State = StateOf(title.Card),
            SaysProgress = true,
        };

    private static string ArchiveLine(ArchivedTitle title)
    {
        var watched = title.Card.Watched ? "Watched"
            : title is { Card.Kind: TitleKind.Show, WatchedEpisodes: > 0, AiredEpisodes: > 0 }
                ? string.Create(CultureInfo.InvariantCulture, $"{title.WatchedEpisodes} of {title.AiredEpisodes}")
            : "Not watched";
        return title.Card.State is { OnDisk: true } ? watched + " · On disk" : watched;
    }
}
