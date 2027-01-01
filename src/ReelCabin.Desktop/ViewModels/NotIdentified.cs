using ReelCabin.Core.Metadata;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>The label of a title that has no match yet, on its card and its page.</summary>
internal static class NotIdentified
{
    /// <param name="waiting">What identification waits for. Null while a run is going, nothing is known, or the title was left without a match.</param>
    public static string Label(MetadataProblem? waiting) => waiting?.Reason switch
    {
        UnavailableReason.RateLimited => "Not identified (request limit)",
        UnavailableReason.NoKey => "Not identified (no key)",
        UnavailableReason.KeyRejected => "Not identified (key rejected)",
        UnavailableReason.ServerError => "Not identified (no answer)",
        UnavailableReason.Refused => "Not identified (request refused)",
        UnavailableReason.Offline => "Not identified (offline)",
        _ => "Not identified",
    };
}
