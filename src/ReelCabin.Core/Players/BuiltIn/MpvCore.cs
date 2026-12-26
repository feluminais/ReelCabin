using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ReelCabin.Core.Players.BuiltIn;

/// <summary>A property the players follow. Its value arrives with each change, so nothing asks for it.</summary>
internal enum MpvProperty
{
    TimePos,
    Duration,
    Pause,
    PausedForCache,
    EofReached,
    TrackList,
    ChapterList,
    CacheSpeed,
    CacheDuration,
    Width,
    Height,
}

/// <summary>What libmpv says. Called on its event thread, one at a time and in order.</summary>
internal interface IMpvListener
{
    void Number(MpvProperty property, double value);

    void Flag(MpvProperty property, bool value);

    void Text(MpvProperty property, string? value);

    void FileLoaded();

    /// <summary>The file is closed or never opened. <paramref name="error"/> is why, or null when that was asked for.</summary>
    void FileEnded(string? error);

    void SeekStarted();

    /// <summary>The first picture after opening or a seek is there.</summary>
    void Restarted();

    void Replied(ulong id, bool ok, string? value);
}

/// <summary>What a player sends to libmpv. Everything returns at once. The answer to an id comes to <see cref="IMpvListener.Replied"/>.</summary>
internal interface IMpv : IDisposable
{
    void Command(ulong id, params string[] args);

    void Set(string property, string value);

    void Get(ulong id, string property);

    /// <summary>
    /// Where the picture is drawn: with Direct3D 11 on <paramref name="device"/>, or in memory when that is 0. Null when it
    /// can't be. Must be there before a file is opened, and gone before the player ends.
    /// </summary>
    MpvPicture? OpenPicture(nint device, Action frameReady);
}

/// <summary>One libmpv player: its handle, and the thread that waits for its events.</summary>
internal sealed unsafe class MpvCore : IMpv
{
    /// <summary>The names and formats, in the order of <see cref="MpvProperty"/>.</summary>
    internal static readonly (string Name, Libmpv.Format Format)[] Observed =
    [
        ("time-pos", Libmpv.Format.Double),
        ("duration", Libmpv.Format.Double),
        ("pause", Libmpv.Format.Flag),
        ("paused-for-cache", Libmpv.Format.Flag),
        ("eof-reached", Libmpv.Format.Flag),
        ("track-list", Libmpv.Format.String),
        ("chapter-list", Libmpv.Format.String),
        ("cache-speed", Libmpv.Format.Int64),
        ("demuxer-cache-duration", Libmpv.Format.Double),
        ("dwidth", Libmpv.Format.Int64),
        ("dheight", Libmpv.Format.Int64),
    ];

    private readonly IMpvListener _listener;
    private readonly Thread _events;

    // Held for the length of one asynchronous call, so the handle can't go away under it.
    private readonly Lock _gate = new();
    private nint _handle;
    private bool _open = true;

    // Touched only by the event thread.
    private readonly HashSet<string> _logged = new(StringComparer.Ordinal);

    /// <summary>Creates and starts a player. Takes a few milliseconds, so not on the UI thread.</summary>
    /// <exception cref="InvalidOperationException">libmpv couldn't start.</exception>
    public MpvCore(IEnumerable<KeyValuePair<string, string>> options, IMpvListener listener, string name)
    {
        _listener = listener;
        _handle = Libmpv.Create();
        if (_handle == 0) throw new InvalidOperationException("libmpv created no player.");

        foreach (var (option, value) in options)
        {
            // An option a newer libmpv dropped must not stop films from playing.
            var set = Libmpv.SetOption(_handle, option, value);
            if (set < 0) Trace.TraceWarning($"libmpv didn't take {option}={value} ({set})");
        }

        // Errors only: warnings name the file, which a log mustn't hold.
        _ = Libmpv.RequestLogMessages(_handle, "error");
        var started = Libmpv.Initialize(_handle);
        if (started < 0)
        {
            Libmpv.TerminateDestroy(_handle);
            throw new InvalidOperationException($"libmpv didn't start ({started}).");
        }

        for (var i = 0; i < Observed.Length; i++)
        {
            _ = Libmpv.ObserveProperty(_handle, (ulong)i, Observed[i].Name, Observed[i].Format);
        }

        _events = new Thread(ReadEvents) { IsBackground = true, Name = name };
        _events.Start();
    }

    public MpvPicture? OpenPicture(nint device, Action frameReady) =>
        device == 0 ? MpvPicture.InMemory(_handle, frameReady) : MpvPicture.OnDirect3D(_handle, device, frameReady);

    public void Command(ulong id, params string[] args)
    {
        var pointers = stackalloc byte*[args.Length + 1];
        try
        {
            for (var i = 0; i < args.Length; i++) pointers[i] = (byte*)Marshal.StringToCoTaskMemUTF8(args[i]);
            pointers[args.Length] = null;
            lock (_gate)
            {
                if (_open) _ = Libmpv.CommandAsync(_handle, id, pointers);
            }
        }
        finally
        {
            for (var i = 0; i < args.Length; i++) Marshal.FreeCoTaskMem((nint)pointers[i]);
        }
    }

    public void Set(string property, string value)
    {
        var text = (byte*)Marshal.StringToCoTaskMemUTF8(value);
        try
        {
            lock (_gate)
            {
                if (_open) _ = Libmpv.SetPropertyAsync(_handle, 0, property, Libmpv.Format.String, &text);
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem((nint)text);
        }
    }

    public void Get(ulong id, string property)
    {
        lock (_gate)
        {
            if (_open) _ = Libmpv.GetPropertyAsync(_handle, id, property, Libmpv.Format.String);
        }
    }

    /// <summary>
    /// Closes the file and ends the player. Waits for libmpv's threads, so not on the UI thread, and not on the event
    /// thread, which it waits for first.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (!_open) return;
            _open = false;
        }

        Libmpv.Wakeup(_handle);
        _events.Join();
        Libmpv.TerminateDestroy(_handle);
        _handle = 0;
    }

    private void ReadEvents()
    {
        while (true)
        {
            var e = Libmpv.WaitEvent(_handle, -1);
            lock (_gate)
            {
                if (!_open) return;
            }

            if (e->Id == Libmpv.EventId.Shutdown) return;
            try
            {
                Deliver(e);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceError($"The built-in player's handler failed on {e->Id}: {ex}");
            }
        }
    }

    private void Deliver(Libmpv.Event* e)
    {
        switch (e->Id)
        {
            case Libmpv.EventId.PropertyChange:
                Changed((MpvProperty)e->ReplyId, (Libmpv.EventProperty*)e->Data);
                break;
            case Libmpv.EventId.FileLoaded:
                _listener.FileLoaded();
                break;
            case Libmpv.EventId.EndFile:
                var end = (Libmpv.EventEndFile*)e->Data;
                _listener.FileEnded(end->Reason is Libmpv.EndReason.Stop or Libmpv.EndReason.Quit or Libmpv.EndReason.Redirect
                    ? null
                    : $"{end->Reason} {end->Error}");
                break;
            case Libmpv.EventId.Seek:
                _listener.SeekStarted();
                break;
            case Libmpv.EventId.PlaybackRestart:
                _listener.Restarted();
                break;
            case Libmpv.EventId.CommandReply or Libmpv.EventId.SetPropertyReply when e->ReplyId != 0:
                _listener.Replied(e->ReplyId, e->Error >= 0, null);
                break;
            case Libmpv.EventId.GetPropertyReply:
                var property = (Libmpv.EventProperty*)e->Data;
                var text = e->Error >= 0 && property->Format == Libmpv.Format.String ? Libmpv.Text(*(byte**)property->Data) : null;
                _listener.Replied(e->ReplyId, e->Error >= 0, text);
                break;
            case Libmpv.EventId.LogMessage:
                Log((Libmpv.EventLogMessage*)e->Data);
                break;
        }
    }

    // Runs for every frame of the film (time-pos), so numbers and flags allocate nothing.
    private void Changed(MpvProperty property, Libmpv.EventProperty* e)
    {
        switch (e->Format)
        {
            case Libmpv.Format.Double:
                _listener.Number(property, *(double*)e->Data);
                break;
            case Libmpv.Format.Int64:
                _listener.Number(property, *(long*)e->Data);
                break;
            case Libmpv.Format.Flag:
                _listener.Flag(property, *(int*)e->Data != 0);
                break;
            case Libmpv.Format.String:
                _listener.Text(property, Libmpv.Text(*(byte**)e->Data));
                break;
        }
    }

    // Only the part of the player that failed: the text can hold a file's path or its address on this PC. Once for each part,
    // because a damaged file fails with every frame.
    private void Log(Libmpv.EventLogMessage* e)
    {
        if (Libmpv.Text(e->Prefix) is { } part && _logged.Add(part)) Trace.TraceWarning($"libmpv: {Libmpv.Text(e->Level)} from {part}");
    }
}
