using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;

namespace ReelCabin.Core.Tests.Players.BuiltIn;

/// <summary>An <see cref="IMpv"/> that writes down what it is told. A test plays libmpv through <see cref="Listener"/>.</summary>
internal sealed class FakeMpv : IMpv
{
    private readonly Lock _gate = new();
    private readonly List<string> _sent = [];
    private readonly Dictionary<string, ulong> _ids = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, string> Options { get; private set; } = new Dictionary<string, string>();

    public IMpvListener Listener { get; private set; } = null!;

    public bool Disposed { get; private set; }

    /// <summary>What <c>track-list</c> answers.</summary>
    public string TrackList { get; set; } = "[]";

    /// <summary>When set, a subtitle file is still on its way: adding one gets no answer.</summary>
    public bool HoldsSubtitles { get; set; }

    /// <summary>Commands as their words and properties as name=value, in the order they came.</summary>
    public List<string> Sent
    {
        get { lock (_gate) return [.. _sent]; }
    }

    public IMpv Connect(IReadOnlyDictionary<string, string> options, IMpvListener listener)
    {
        Options = options;
        Listener = listener;
        return this;
    }

    public void Command(ulong id, params string[] args)
    {
        lock (_gate)
        {
            _sent.Add(string.Join(' ', args));
            _ids[args[0]] = id;
        }

        // A seek is answered by the test, which plays the steps after it too.
        if (id != 0 && args[0] != "seek" && !(HoldsSubtitles && args[0] == "sub-add")) Listener.Replied(id, ok: true, null);
    }

    public void Set(string property, string value)
    {
        lock (_gate) _sent.Add($"{property}={value}");
    }

    /// <summary>What it says when it is asked for a property. Nothing for the others.</summary>
    public Dictionary<string, string?> Answers { get; } = [];

    public void Get(ulong id, string property) =>
        Listener.Replied(id, ok: true, property == "track-list" ? TrackList : Answers.GetValueOrDefault(property));

    public MpvPicture? OpenPicture(nint device, Action frameReady) => null;

    public void Dispose() => Disposed = true;

    public void Clear()
    {
        lock (_gate) _sent.Clear();
    }

    /// <summary>The file opens, <paramref name="durationS"/> long.</summary>
    public void Load(double durationS = 6000)
    {
        Listener.Number(MpvProperty.Duration, durationS);
        Listener.FileLoaded();
        Listener.Restarted();
    }

    /// <summary>libmpv does the last seek and shows <paramref name="landedS"/>.</summary>
    public void FinishSeek(double landedS)
    {
        ulong id;
        lock (_gate) id = _ids["seek"];
        Listener.Replied(id, ok: true, null);
        Listener.SeekStarted();
        Listener.Restarted();
        Listener.Number(MpvProperty.TimePos, landedS);
    }
}
