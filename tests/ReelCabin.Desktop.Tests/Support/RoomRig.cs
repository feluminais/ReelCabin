using ReelCabin.Core.Party;
using ReelCabin.Desktop.Player;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests.Support;

/// <summary>A <see cref="FilmRig"/> in a Watch together room with Anna, whose server answers whatever the test says.</summary>
internal sealed class RoomRig : IDisposable
{
    public RoomRig(double width = 1200, double height = 760, Func<PlayerParts, PlayerParts>? change = null) =>
        Film = new FilmRig(width, height, parts =>
        {
            World = new PartyWorld(parts.Hub, (FakePlayback)parts.Playback);
            Chat = new PartyChatViewModel(World.Session, World.Bar, parts.Settings, parts.Hub, parts.Time);
            parts = parts with { Party = World.Session, People = World.Bar, Chat = Chat };
            return change?.Invoke(parts) ?? parts;
        });

    public FilmRig Film { get; }

    public PartyWorld World { get; private set; } = null!;

    public PartyChatViewModel Chat { get; private set; } = null!;

    /// <summary>The chat, while it is open.</summary>
    public ChatPane? Pane => Film.View.Side.Child as ChatPane;

    /// <summary>Enters the room with the film on its way. <see cref="FilmRig.LoadAsync"/> opens it.</summary>
    public async Task JoinAsync(PartyState room)
    {
        await Film.StartAsync();
        World.Playback.ControlledPlayer = Film.Player;
        World.Parties.Room = room;
        await World.Parties.WriteAsync("Anna opened the room", from: 5);
        await World.Bar.JoinRoomAsync(room.Id);
        await Ui.WaitUntil(() => Chat.IsAvailable && World.Bar.IsVisible);
    }

    public async Task ChangeAsync(Func<PartyState, PartyState> change)
    {
        // The session has the new state before it says so. This handler is its last, so the window's own have posted theirs.
        long told = -1;
        void OnChanged() => Volatile.Write(ref told, World.Session.State?.Seq ?? -1);
        World.Session.Changed += OnChanged;
        try
        {
            await World.Parties.ChangeAsync(change);
            var seq = World.Parties.Room!.Seq;
            await UntilAsync(() => Volatile.Read(ref told) == seq);
        }
        finally
        {
            World.Session.Changed -= OnChanged;
        }

        Film.Settle();
    }

    /// <summary>A line in the chat, by Anna or about her.</summary>
    public async Task HearAsync(string text, bool isEvent = false)
    {
        await World.Parties.WriteAsync(text, 5, isEvent ? null : "Anna");
        await UntilAsync(() => Chat.Lines is [.., var last] && last.Text == text);
    }

    public Task UntilAsync(Func<bool> met) => Ui.WaitUntil(() =>
    {
        Film.Settle();
        return met();
    });

    public void Dispose()
    {
        Film.Dispose();
        Chat.Dispose();
    }
}
