using ReelCabin.Addons;

namespace ReelCabin.Core.Addons;

/// <summary>
/// A module as the app calls it. A problem the module names and a cancellation pass through. Anything else it throws
/// goes to <paramref name="broke"/>, and the caller hears <see cref="AddonError.Unavailable"/>. After that, and after
/// <see cref="Close"/>, the module is not called again.
/// </summary>
internal abstract class AddonGuard(Action<Exception> broke) : IAddon
{
    private volatile bool _closed;

    protected bool IsClosed => _closed;

    public void Close() => _closed = true;

    public Task StartAsync(IAddonHost host, CancellationToken ct) => throw new NotSupportedException("The manager starts the module itself.");

    public ValueTask DisposeAsync() => throw new NotSupportedException("The manager stops the module itself.");

    protected async Task<T> GuardAsync<T>(Func<Task<T>> call, CancellationToken ct)
    {
        if (_closed) throw new AddonException(AddonError.Unavailable);

        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (Exception e) when (IsUnexpected(e, ct))
        {
            throw Broken(e);
        }
    }

    protected T Guard<T>(Func<T> call)
    {
        if (_closed) throw new AddonException(AddonError.Unavailable);

        try
        {
            return call();
        }
        catch (Exception e) when (IsUnexpected(e, CancellationToken.None))
        {
            throw Broken(e);
        }
    }

    // A module that was closed under a call fails in ways that say nothing about it.
    private bool IsUnexpected(Exception e, CancellationToken ct) =>
        e is not AddonException && !(e is OperationCanceledException && (ct.IsCancellationRequested || _closed));

    private AddonException Broken(Exception e)
    {
        if (!_closed)
        {
            _closed = true;
            broke(e);
        }

        return new AddonException(AddonError.Unavailable, null, e);
    }
}
