using System.Globalization;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Remote;

namespace ReelCabin.Desktop.Remote;

/// <summary>
/// Goes on with a film in the built-in player after the server was out of reach: the film plays what it has read ahead, and is
/// opened again where it is once the server answers. Any other player can't be told to do that, and is closed.
/// </summary>
/// <remarks>Keep in step with PlayerViewModel.kt, which does the same on the phone.</remarks>
/// <param name="players">Knows the film playing.</param>
/// <param name="api">The server.</param>
/// <param name="time">Times the tries.</param>
public sealed class StreamReconnect(BuiltInPlayers players, ApiClient api, TimeProvider time)
{
    // How often the server is asked while it is out of reach.
    private const int Tries = 10;
    private static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(2);

    // Losses in a row before it gives up. A film that played on for a while after one starts the count again.
    private const int MostLosses = 3;
    private static readonly TimeSpan PlayedOn = TimeSpan.FromSeconds(10);

    private readonly Lock _gate = new();
    private BuiltInPlayer? _player;
    private bool _waiting;
    private int _losses;
    private TimeSpan _lostAt;

    /// <summary>
    /// Takes care of a stream that broke because the server is out of reach. Returns at once: the player stops believing its stream
    /// before that, or it takes the break for the end of the film.
    /// </summary>
    /// <param name="fileId">The film's file.</param>
    /// <param name="url">The film's own URL, whichever quality of it plays.</param>
    /// <param name="giveUp">Called later, with why, when the film can't go on.</param>
    /// <returns>False when the film isn't in the built-in player, or was lost too often. The caller then ends it.</returns>
    public bool TryTake(int fileId, string url, Action<ApiErrorCode> giveUp)
    {
        if (players.Current is not { } player || player.Film != url) return false;

        lock (_gate)
        {
            if (_player != player) (_player, _waiting, _losses) = (player, false, 0);

            // One loss fails every request the player had open.
            if (_waiting) return true;
            if (player.Position - _lostAt >= PlayedOn) _losses = 0;
            if (_losses >= MostLosses) return false;
            _losses++;
            _lostAt = player.Position;
            _waiting = true;
        }

        player.LoseStream();
        _ = Task.Run(() => ReopenAsync(player, fileId, giveUp));
        return true;
    }

    private async Task ReopenAsync(BuiltInPlayer player, int fileId, Action<ApiErrorCode> giveUp)
    {
        for (var asked = 1; players.Current == player; asked++)
        {
            ApiErrorCode problem;
            try
            {
                var file = await api.GetAsync<FileReply>(string.Create(CultureInfo.InvariantCulture, $"files/{fileId}"), CancellationToken.None);
                if (!file.Missing)
                {
                    // First: the stream may break again as soon as it is opened.
                    lock (_gate)
                    {
                        if (_player == player) _waiting = false;
                    }

                    player.Reopen();
                    return;
                }

                problem = ApiErrorCode.FileMissing;
            }
            catch (ServerUnreachableException) when (asked < Tries)
            {
                await Task.Delay(RetryEvery, time);
                continue;
            }
            catch (Exception e) when (e is ServerUnreachableException or IdentityChangedException)
            {
                problem = ApiErrorCode.Unreachable;
            }
            catch (ApiException e)
            {
                problem = e.Code == ApiErrorCode.NotFound ? ApiErrorCode.FileMissing : e.Code;
            }

            giveUp(problem);
            return;
        }
    }
}
