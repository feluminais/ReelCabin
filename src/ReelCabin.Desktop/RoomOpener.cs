using System.Diagnostics;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop;

/// <summary>
/// Opens the room window when this device enters a room. The built-in player shows the people and the chat itself, and the window
/// would stand over the film, so there it opens only when it is asked for.
/// </summary>
/// <param name="room">The room this device is in.</param>
/// <param name="playsHere">Whether films open in the built-in player. Called on the thread pool.</param>
/// <param name="open">Shows the window without taking the focus.</param>
internal sealed class RoomOpener(PartyBarViewModel room, Func<bool> playsHere, Action open)
{
    public void Listen() => room.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName == nameof(PartyBarViewModel.RoomId) && room.RoomId is { } id) _ = OpenAsync(id);
    };

    private async Task OpenAsync(string id)
    {
        var here = false;
        try
        {
            here = await Task.Run(playsHere);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The player of the room isn't known: {e.GetType().Name}: {e.Message}");
        }

        if (!here && room.RoomId == id) open();
    }
}
