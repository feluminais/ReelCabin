using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.Remote;

public enum RenameOutcome { Synced, Queued, Taken, Invalid }

public sealed record RenameResult(RenameOutcome Outcome, string? Message = null);

/// <summary>The token this run's requests carry, opened on first use.</summary>
/// <param name="stored">The token as <see cref="RemoteSession.Protect"/> left it, or null.</param>
public sealed class DeviceToken(string? stored)
{
    private readonly Lazy<string?> _opened = new(() => RemoteSession.TryUnprotect(stored));
    private volatile bool _forgotten;

    public string? Read() => _forgotten ? null : _opened.Value;

    /// <summary>From here on this run has no session, whether or not the server heard about it.</summary>
    public void Forget() => _forgotten = true;
}

/// <summary>
/// This PC's place on the server: who it's signed in as, offline-queued name changes, and what ends the session. The
/// saved token goes as soon as anything says it's dead, and the server's addresses stay, so the next start lands on
/// Connect with that server filled in. A token that can't be opened here ends the same way, since the server answers it
/// with a sign-out.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "Owned semaphore holds no wait handle unless contended during shutdown.")]
public sealed class ViewerAccount
{
    private static readonly TimeSpan LastSendLimit = TimeSpan.FromSeconds(3);

    private readonly SettingsStore _settings;
    private readonly ApiClient _client;
    private readonly DeviceToken _token;
    private readonly ConnectionMonitor _monitor;
    private readonly IPlaybackService _playback;
    private readonly ProgressOutbox _outbox;
    private readonly AppRestart _restart;
    private readonly TimeProvider _time;
    private readonly RemotePlaybackSource? _playbackSource;
    private readonly Func<string, string>? _outboxPathFor;
    private readonly ActivityHub? _hub;
    private readonly Lock _stateGate = new();
    private readonly SemaphoreSlim _syncGate = new(1, 1);

    private StoredConnection _connection;

    /// <param name="connection">The connection this run started on.</param>
    /// <param name="settings">Where it's saved.</param>
    /// <param name="client">The client it runs through.</param>
    /// <param name="token">The token that client sends.</param>
    /// <param name="monitor">Says when the server has ended it.</param>
    /// <param name="playback">Closes the player before the session goes.</param>
    /// <param name="outbox">Holds the progress that must reach the server first.</param>
    /// <param name="restart">Starts the app over, into the Connect screen.</param>
    /// <param name="time">Times the last send.</param>
    public ViewerAccount(
        StoredConnection connection,
        SettingsStore settings,
        ApiClient client,
        DeviceToken token,
        ConnectionMonitor monitor,
        IPlaybackService playback,
        ProgressOutbox outbox,
        AppRestart restart,
        TimeProvider time,
        RemotePlaybackSource? playbackSource = null,
        Func<string, string>? outboxPathFor = null,
        ActivityHub? hub = null)
    {
        _connection = connection;
        _settings = settings;
        _client = client;
        _token = token;
        _monitor = monitor;
        _playback = playback;
        _outbox = outbox;
        _restart = restart;
        _time = time;
        _playbackSource = playbackSource;
        _outboxPathFor = outboxPathFor;
        _hub = hub;
        monitor.Changed += OnConnectionChanged;
    }

    public event Action? Changed;

    public string ServerName { get { lock (_stateGate) return _connection.Endpoint.ServerName; } }

    public string AccountName { get { lock (_stateGate) return _connection.AccountName; } }

    public string? PendingAccountName { get { lock (_stateGate) return _connection.PendingAccountName; } }

    /// <exception cref="ApiException">The server refused.</exception>
    /// <exception cref="ServerUnreachableException">No answer.</exception>
    /// <exception cref="IdentityChangedException">The server's certificate changed.</exception>
    public Task ChangePasswordAsync(string current, string next, CancellationToken ct) =>
        _client.SendAsync(HttpMethod.Put, "me/password", new ChangePasswordRequest { Current = current, Next = next }, ct);

    /// <summary>
    /// Renames this account. If the server is unreachable, queues <see cref="PendingAccountName"/> on disk so the
    /// next connection syncs it automatically.
    /// </summary>
    public async Task<RenameResult> RenameAsync(string name, CancellationToken ct)
    {
        var trimmed = name.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > AccountStore.MaxNameLength)
            return new RenameResult(RenameOutcome.Invalid, $"Use 1 to {AccountStore.MaxNameLength} characters.");

        await _syncGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string currentName;
            string? pendingBefore;
            lock (_stateGate)
            {
                currentName = _connection.AccountName;
                pendingBefore = _connection.PendingAccountName;
            }

            if (string.Equals(currentName, trimmed, StringComparison.Ordinal))
            {
                if (pendingBefore is not null)
                {
                    SetPendingName(null);
                    Changed?.Invoke();
                }

                return new RenameResult(RenameOutcome.Synced);
            }

            SetPendingName(trimmed);
            Changed?.Invoke();

            try
            {
                var reply = await _client.SendAsync<MeReply>(
                    HttpMethod.Put, "me/name", new RenameAccountRequest { Name = trimmed }, ct).ConfigureAwait(false);
                ApplyConfirmed(reply);
                return new RenameResult(RenameOutcome.Synced);
            }
            catch (ApiException e) when (e.Code == ApiErrorCode.NameTaken)
            {
                SetPendingName(null);
                Changed?.Invoke();
                return new RenameResult(RenameOutcome.Taken, e.Message);
            }
            catch (ApiException e) when (e.Code == ApiErrorCode.BadRequest)
            {
                SetPendingName(null);
                Changed?.Invoke();
                return new RenameResult(RenameOutcome.Invalid, "That name can't be used.");
            }
            catch (ApiException e)
            {
                SetPendingName(null);
                Changed?.Invoke();
                return new RenameResult(RenameOutcome.Invalid, e.Message);
            }
            catch (Exception e) when (e is ServerUnreachableException or IdentityChangedException)
            {
                return new RenameResult(RenameOutcome.Queued);
            }
        }
        finally
        {
            _syncGate.Release();
        }
    }

    /// <summary>Flushes any queued viewer rename first, then pulls current account details from the server.</summary>
    public async Task SyncAsync(CancellationToken ct)
    {
        if (ConnectionMonitor.IsFinal(_monitor.State)) return;

        await _syncGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var pending = PendingAccountName;
            if (pending is not null)
            {
                try
                {
                    var renamed = await _client.SendAsync<MeReply>(
                        HttpMethod.Put, "me/name", new RenameAccountRequest { Name = pending }, ct).ConfigureAwait(false);
                    ApplyConfirmed(renamed);
                    return;
                }
                catch (ApiException e) when (e.Code is ApiErrorCode.NameTaken or ApiErrorCode.BadRequest)
                {
                    SetPendingName(null);
                    Changed?.Invoke();
                    _hub?.Log(ActivityLevel.Warning,
                        $"Couldn't change your name to \"{pending}\": {(e.Code == ApiErrorCode.NameTaken ? "that name is already taken." : "the name isn't valid.")}");
                }
                catch (Exception e) when (e is ServerUnreachableException or IdentityChangedException or ApiException)
                {
                    return;
                }
            }

            try
            {
                var me = await _client.GetAsync<MeReply>("me", ct).ConfigureAwait(false);
                ApplyConfirmed(me);
            }
            catch (Exception e) when (e is ServerUnreachableException or IdentityChangedException or ApiException)
            {
                // The monitor handles connection loss or sign-out.
            }
        }
        finally
        {
            _syncGate.Release();
        }
    }

    /// <summary>
    /// Ends this device's session. Any queued name change and pending position go first, since the token dies with the
    /// sign-out. A server that can't be told keeps its side of the session, which the owner can end.
    /// </summary>
    /// <returns>False when the app couldn't restart. This run then has no session and stops trying the server.</returns>
    public async Task<bool> SignOutAsync(CancellationToken ct)
    {
        var mayHear = !ConnectionMonitor.IsFinal(_monitor.State);
        await CloseThePlayerAsync();
        if (mayHear)
        {
            // Nothing would get through, and the wait is one the viewer sits out.
            if (_monitor.State != ConnectionState.Unreachable)
            {
                if (PendingAccountName is not null) await FlushPendingRenameAsync();
                await SendWhatsWaitingAsync();
            }

            await TellTheServerAsync(ct);
        }

        ForgetToken();
        if (_restart.Run()) return true;

        _monitor.Report(ConnectionEvent.SignedOut);
        return false;
    }

    /// <summary>For a viewer the server has already signed out.</summary>
    /// <returns>False when the app couldn't restart.</returns>
    public bool ReturnToConnect() => _restart.Run();

    private async Task CloseThePlayerAsync()
    {
        using var limit = new CancellationTokenSource(LastSendLimit, _time);
        try
        {
            await _playback.StopAsync(closePlayer: true, limit.Token);
        }
        catch (OperationCanceledException)
        {
            // The exit path closes whatever is left.
        }
    }

    private async Task FlushPendingRenameAsync()
    {
        using var limit = new CancellationTokenSource(LastSendLimit, _time);
        try
        {
            await SyncAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            // Next sign-in won't keep the token anyway. Leaving cleanly is more important.
        }
    }

    private async Task SendWhatsWaitingAsync()
    {
        using var limit = new CancellationTokenSource(LastSendLimit, _time);
        try
        {
            await _outbox.FlushAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            // It stays on disk for the next sign-in as this account.
        }
    }

    private async Task TellTheServerAsync(CancellationToken ct)
    {
        try
        {
            await _client.SendAsync(HttpMethod.Post, "sign-out", null, ct);
        }
        catch (Exception e) when (e is ApiException or ServerUnreachableException or IdentityChangedException)
        {
            Trace.TraceWarning($"Signing out on the server failed: {e.GetType().Name}");
        }
    }

    private void SetPendingName(string? pending)
    {
        TrySaveConnection(saved => saved with { PendingAccountName = pending });
        lock (_stateGate) _connection = _connection with { PendingAccountName = pending };
    }

    private void ApplyConfirmed(MeReply me)
    {
        string? newOutboxPath = null;
        lock (_stateGate)
        {
            var nameChanged = !string.Equals(_connection.AccountName, me.Name, StringComparison.Ordinal);
            var changed = nameChanged || _connection.PendingAccountName is not null;
            _playbackSource?.SetOwnerName(me.OwnerName);
            if (!changed) return;

            if (nameChanged && _outboxPathFor is not null) newOutboxPath = _outboxPathFor(me.Name);
        }

        if (newOutboxPath is not null) _outbox.MoveTo(newOutboxPath);
        TrySaveConnection(saved => saved with { AccountName = me.Name, PendingAccountName = null });
        lock (_stateGate) _connection = _connection with { AccountName = me.Name, PendingAccountName = null };
        Changed?.Invoke();
    }

    private void TrySaveConnection(Func<StoredConnection, StoredConnection> update)
    {
        try
        {
            _settings.Update(s => s.Connection is { } saved ? s with { Connection = update(saved) } : s);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Couldn't save the account name change: {e.GetType().Name}");
        }
    }

    // On whichever thread noticed.
    private void OnConnectionChanged()
    {
        if (_monitor.State == ConnectionState.SignedOut) ForgetToken();
    }

    // A file that won't take this costs one more sign-out at the next start, which comes back here.
    private void ForgetToken()
    {
        _token.Forget();
        TrySaveConnection(saved => saved with { ProtectedToken = null });
    }
}
