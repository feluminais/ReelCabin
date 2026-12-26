using System.Diagnostics;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Party;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>A line of the chat: what someone wrote, or an event such as "Anna paused".</summary>
/// <param name="Name">The writer, or null for an event.</param>
/// <param name="Mine">This device wrote it, or did what it says.</param>
/// <param name="ShowsName">The line before it isn't by the same writer, so the name goes above this one.</param>
public sealed record PartyChatLine(long Id, string? Name, string Text, string Time, bool Mine, bool ShowsName)
{
    public bool IsEvent => Name is null;

    /// <summary>The line in one piece, for a screen reader.</summary>
    public string Spoken => Name is null ? Text : $"{Name}: {Text}";
}

/// <summary>
/// The chat of the room this device is in, for the player: the lines, the message box, what is unread, and the bubbles
/// over the picture while the chat is closed. The people and the room's own buttons are <see cref="Room"/>'s. The session
/// raises its changes on background threads. The view model takes them on the UI thread.
/// </summary>
public sealed partial class PartyChatViewModel : ObservableObject, IDisposable
{
    public const int MaxLength = PartyText.LongestMessage;
    public const string TooFastText = "Wait a few seconds, then send again.";
    public const string NotSentText = "The message wasn’t sent. Try again.";
    public const string BadTextText = "This message can’t be sent.";

    private const int MostBubbles = 3;

    // Long enough to notice, and then to read.
    private static readonly TimeSpan BubbleAtLeast = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan BubblePerLetter = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan BubbleAtMost = TimeSpan.FromSeconds(15);

    private readonly PartySession _session;
    private readonly SettingsStore _settings;
    private readonly ActivityHub _hub;
    private readonly TimeProvider _time;
    private readonly ITimer _bubbleTimer;
    private readonly Dictionary<long, long> _bubbleEnds = [];
    private string? _roomId;
    private long _shownId;
    private long _readId;
    private int _applyQueued;
    private bool _disposed;

    public PartyChatViewModel(PartySession session, PartyBarViewModel room, SettingsStore settings, ActivityHub hub, TimeProvider time)
    {
        _session = session;
        _settings = settings;
        _hub = hub;
        _time = time;
        _bubbleTimer = time.CreateTimer(_ => Dispatcher.UIThread.Post(EndBubbles), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        Room = room;
        ShowBubbles = settings.Load().ChatBubbles;
        settings.Changed += OnSettingsChanged;
        session.Chat.Changed += OnChatChanged;
        OnChatChanged();
    }

    /// <summary>The people with their state, who controls playback, and the room's buttons.</summary>
    public PartyBarViewModel Room { get; }

    /// <summary>This device is in a room that has a chat. A server from before the chat has none.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial bool IsAvailable { get; private set; }

    /// <summary>The newest message of someone else since this device joined, for a screen reader. What people do isn't one.</summary>
    [ObservableProperty]
    public partial PartyChatLine? Heard { get; private set; }

    /// <summary>Oldest first.</summary>
    public BulkObservableCollection<PartyChatLine> Lines { get; } = [];

    /// <summary>The chat is in view, so what arrives is read. The view sets it.</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    /// <summary>What others wrote since the chat was last open. What was there on joining, and events, don't count.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread), nameof(Label))]
    public partial int Unread { get; private set; }

    public bool HasUnread => Unread > 0;

    /// <summary>What the chat's button is called: "Chat", or "Chat, 3 unread".</summary>
    public string Label => HasUnread ? string.Create(CultureInfo.InvariantCulture, $"Chat, {Unread} unread") : "Chat";

    /// <summary>The newest lines of others, over the picture for a few seconds each. Empty while the chat is open.</summary>
    public BulkObservableCollection<PartyChatLine> Bubbles { get; } = [];

    /// <summary>Whether lines appear over the picture. Kept in the settings.</summary>
    [ObservableProperty]
    public partial bool ShowBubbles { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial string Draft { get; set; } = "";

    /// <summary>Why the last message wasn't sent, until the draft changes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string? Problem { get; private set; }

    public bool HasProblem => Problem is not null;

    private bool CanSend => IsAvailable && !string.IsNullOrWhiteSpace(Draft);

    /// <summary>Sends the draft and empties the box. A message that isn't sent comes back, before what was typed since.</summary>
    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync()
    {
        var room = _roomId;
        var text = Draft;
        Draft = "";
        var outcome = SayOutcome.Unreachable;
        try
        {
            outcome = await Task.Run(() => _session.SayAsync(text, CancellationToken.None));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"A chat message failed: {e.GetType().Name}");
        }

        // With the room gone there is nowhere to send it again.
        if (outcome is SayOutcome.Said or SayOutcome.NotSeated || room != _roomId) return;

        Draft = Draft.Length == 0 ? text : $"{text} {Draft}";
        Problem = outcome switch
        {
            SayOutcome.TooFast => TooFastText,
            SayOutcome.BadText => BadTextText,
            _ => NotSentText,
        };
    }

    [RelayCommand]
    private async Task ToggleBubblesAsync()
    {
        var show = !ShowBubbles;
        ShowBubbles = show;
        try
        {
            await Task.Run(() => _settings.Update(s => s with { ChatBubbles = show }));
        }
        catch (Exception e) when (e is SettingsUnreadableException or IOException or UnauthorizedAccessException)
        {
            _hub.Log(ActivityLevel.Error, $"Couldn't save settings: {e.Message}", "Make sure you can write to the ReelCabin data folder.");
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _settings.Changed -= OnSettingsChanged;
        _session.Chat.Changed -= OnChatChanged;
        _bubbleTimer.Dispose();
    }

    partial void OnDraftChanged(string value) => Problem = null;

    partial void OnShowBubblesChanged(bool value)
    {
        if (!value) ClearBubbles();
    }

    partial void OnIsOpenChanged(bool value)
    {
        if (!value) return;

        ClearBubbles();
        CountUnread();
    }

    // On the thread that saved the settings.
    private void OnSettingsChanged(AppSettings saved) => Dispatcher.UIThread.Post(() =>
    {
        if (!_disposed) ShowBubbles = saved.ChatBubbles;
    });

    // On a request or network thread: one apply is posted however many changes come before it runs.
    private void OnChatChanged()
    {
        if (Interlocked.Exchange(ref _applyQueued, 1) == 1) return;

        Dispatcher.UIThread.Post(() =>
        {
            Volatile.Write(ref _applyQueued, 0);
            if (!_disposed) Apply(_session.Chat.State);
        });
    }

    private void Apply(PartyChatState? chat)
    {
        if (chat?.RoomId != _roomId)
        {
            _roomId = chat?.RoomId;
            _shownId = _readId = 0;
            Draft = "";
            Problem = null;
            ClearBubbles();
        }

        IsAvailable = chat is not null;
        if (chat is null)
        {
            Lines.ReplaceAll([]);
            Heard = null;
            CountUnread();
            return;
        }

        CollectionUpdate.Apply(Lines, LinesOf(chat.Messages));

        _readId = Math.Max(_readId, chat.HistoryEnd);
        foreach (var gone in Bubbles.Where(bubble => !Lines.Contains(bubble)).ToList()) RemoveBubble(gone);
        if (!IsOpen && ShowBubbles)
        {
            var from = Math.Max(_shownId, chat.HistoryEnd);
            foreach (var line in Lines.Where(line => line.Id > from && !line.Mine).TakeLast(MostBubbles).ToList()) AddBubble(line);
            AwaitNextEnd();
        }

        if (Lines.LastOrDefault(line => line.Id > Math.Max(_shownId, chat.HistoryEnd) && line is { Mine: false, IsEvent: false }) is { } news) Heard = news;
        if (Lines.Count > 0) _shownId = Lines[^1].Id;
        CountUnread();
    }

    // A line that is as it was stays the same object, so its row stays too.
    private List<PartyChatLine> LinesOf(IReadOnlyList<PartyMessage> messages)
    {
        var known = Lines.ToDictionary(line => line.Id);
        var you = _session.State?.You;
        var lines = new List<PartyChatLine>(messages.Count);
        PartyMessage? before = null;
        foreach (var message in messages)
        {
            var time = DateTimeOffset.FromUnixTimeMilliseconds(message.AtMs).ToLocalTime().ToString("t", CultureInfo.CurrentCulture);
            var line = new PartyChatLine(message.Id, message.Name, message.Text, time, Mine: message.From == you,
                ShowsName: message.Name is not null && (before?.Name is null || before.From != message.From));
            lines.Add(known.TryGetValue(line.Id, out var old) && old == line ? old : line);
            before = message;
        }

        return lines;
    }

    private void CountUnread()
    {
        if (IsOpen && Lines.Count > 0) _readId = Math.Max(_readId, Lines[^1].Id);
        Unread = Lines.Count(line => line.Id > _readId && !line.IsEvent && !line.Mine);
    }

    private void AddBubble(PartyChatLine line)
    {
        if (Bubbles.Count == MostBubbles) RemoveBubble(Bubbles[0]);
        Bubbles.Add(line);
        var shownFor = BubbleAtLeast + BubblePerLetter * line.Text.Length;
        _bubbleEnds[line.Id] = _time.GetTimestamp() + Ticks(shownFor < BubbleAtMost ? shownFor : BubbleAtMost);
    }

    private void RemoveBubble(PartyChatLine line)
    {
        Bubbles.Remove(line);
        _bubbleEnds.Remove(line.Id);
    }

    private void ClearBubbles()
    {
        if (Bubbles.Count == 0) return;

        Bubbles.ReplaceAll([]);
        _bubbleEnds.Clear();
        AwaitNextEnd();
    }

    private void EndBubbles()
    {
        if (_disposed) return;

        var now = _time.GetTimestamp();
        foreach (var line in Bubbles.Where(line => _bubbleEnds[line.Id] <= now).ToList()) RemoveBubble(line);
        AwaitNextEnd();
    }

    // The timer runs only while there is a bubble to take away.
    private void AwaitNextEnd()
    {
        if (_bubbleEnds.Count == 0)
        {
            _bubbleTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }

        var left = _time.GetElapsedTime(_time.GetTimestamp(), _bubbleEnds.Values.Min());
        _bubbleTimer.Change(left > TimeSpan.Zero ? left : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    private long Ticks(TimeSpan span) => (long)(span.TotalSeconds * _time.TimestampFrequency);
}
