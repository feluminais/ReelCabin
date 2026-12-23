using ReelCabin.Core.Activity;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// What a metadata client tells the activity log about its service. Each condition (limit reached, unreachable,
/// answering with errors, key rejected) is one keyed entry: a request that meets it again puts the latest text in its
/// place, and the entry leaves when a request shows the condition is over.
/// </summary>
internal sealed class ServiceLog(ActivityHub hub, ApiService service, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly string _name = ProblemText.Name(service);
    private readonly string _prefix = ApiBudget.Name(service);

    /// <summary>
    /// The allowance is used up. Only a request the person asked for is reported: background work that waits for the
    /// allowance says so itself, with what it is waiting to do.
    /// </summary>
    public void Limited(DateTimeOffset? retryAt)
    {
        if (ApiBudget.IsBackground) return;

        var problem = new MetadataProblem(UnavailableReason.RateLimited, service, retryAt);
        hub.Log(ActivityLevel.Warning, ProblemText.Title(problem) + ".", ProblemText.Advice(problem, _time), Key("limit"));
    }

    /// <summary>A request the person asked for fitted the allowance.</summary>
    public void Allowed()
    {
        if (!ApiBudget.IsBackground) hub.Resolve(Key("limit"));
    }

    public void Unreachable(Exception e)
    {
        var (message, advice) = e is TaskCanceledException
            ? ($"{_name} timed out.", "Check your connection and try again.")
            : ($"Can't reach {_name}.", "Check your connection.");
        hub.Log(ActivityLevel.Warning, message, advice, Key("unreachable"));
    }

    /// <summary>The service sent an answer, whatever it says.</summary>
    public void Reached() => hub.Resolve(Key("unreachable"));

    /// <summary>The service answered with an error or something unreadable.</summary>
    public void Failed(string message) => hub.Log(ActivityLevel.Warning, message, key: Key("error"));

    public void KeyRejected(string? advice = null) =>
        hub.Log(ActivityLevel.Error, $"{_name} rejected the API key.", advice ?? "Check it in Settings.", Key("key"));

    /// <summary>The service answered the request.</summary>
    public void Answered()
    {
        hub.Resolve(Key("error"));
        hub.Resolve(Key("key"));
    }

    private string Key(string condition) => $"{_prefix}:{condition}";
}
