using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ReelCabin.Core.Players.BuiltIn;

/// <summary>A small picture from the film: rows of 32-bit pixels, blue first and the fourth byte unused, with no gap between rows.</summary>
public sealed record PreviewPicture(int Width, int Height, byte[] Pixels);

/// <summary>
/// Pictures for a seek bar, from any place in a film on this PC. A second libmpv reads the file with the processor alone, one
/// full picture at a time on a low-priority thread, so the film playing beside it isn't disturbed.
/// </summary>
/// <remarks>
/// Pictures are kept for one place in every <see cref="Step"/>. Only the newest request counts: a pointer moving along the bar
/// asks for places faster than they can be drawn. The second libmpv starts with the first request and is closed again after
/// <see cref="IdleTime"/> without one. The pictures stay.
/// </remarks>
public sealed class PreviewFrames : IAsyncDisposable
{
    /// <summary>Pixels across, enough for the preview at 150% scaling.</summary>
    public const int PictureWidth = 320;

    private const int Kept = 200;
    private const int BytesPerPixel = 4;

    public static readonly TimeSpan Step = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan IdleTime = TimeSpan.FromSeconds(30);

    // A damaged place in a file, or a drive that sleeps.
    private static readonly TimeSpan DrawTimeout = TimeSpan.FromSeconds(10);

    private readonly string _file;
    private readonly Func<IReadOnlyDictionary<string, string>, IMpvListener, IMpv> _connect;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Lock _gate = new();

    // Guarded by _gate.
    private readonly Dictionary<int, LinkedListNode<(int Cell, PreviewPicture Picture)>> _pictures = [];
    private readonly LinkedList<(int Cell, PreviewPicture Picture)> _byUse = new();
    private readonly Dictionary<int, long> _failedAt = [];
    private int? _wanted;
    private Task? _drawing;
    private bool _disposed;

    internal PreviewFrames(string file, Func<IReadOnlyDictionary<string, string>, IMpvListener, IMpv> connect)
    {
        _file = file;
        _connect = connect;
    }

    /// <summary>How long a place that couldn't be drawn is left alone. A drive can be slow for a moment, a damaged file stays damaged.</summary>
    internal TimeSpan AsksAgainAfter { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>A picture asked for is there: ask <see cref="At"/> again. Raised on a background thread.</summary>
    public event Action? Ready;

    /// <summary>
    /// The picture nearest to a place, or null when it isn't drawn yet. It is then drawn next, and <see cref="Ready"/> says when.
    /// </summary>
    public PreviewPicture? At(TimeSpan place)
    {
        var cell = (int)Math.Clamp(Math.Round(place / Step), 0, int.MaxValue / Step.TotalSeconds);
        lock (_gate)
        {
            if (_pictures.TryGetValue(cell, out var found))
            {
                _wanted = null;
                _byUse.Remove(found);
                _byUse.AddFirst(found);
                return found.Value.Picture;
            }

            if (_disposed || (_failedAt.TryGetValue(cell, out var failed) && Stopwatch.GetElapsedTime(failed) < AsksAgainAfter)) return null;
            _wanted = cell;
            _drawing ??= Task.Factory.StartNew(Draw, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        _wake.Set();
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        Task? drawing;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _wanted = null;
            drawing = _drawing;
        }

        _wake.Set();
        if (drawing is not null) await drawing.ConfigureAwait(false);
        _wake.Dispose();
    }

    private void Draw()
    {
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        Session? session = null;
        try
        {
            while (true)
            {
                int? wanted;
                lock (_gate)
                {
                    if (_disposed) return;
                    (wanted, _wanted) = (_wanted, null);
                }

                if (wanted is not { } cell)
                {
                    if (_wake.WaitOne(IdleTime)) continue;
                    session?.Dispose();
                    session = null;
                    lock (_gate)
                    {
                        if (_wanted is not null) continue;
                        _drawing = null;
                        return;
                    }
                }

                session ??= new Session(_file, _connect, _wake);
                var picture = session.Draw(cell * Step.TotalSeconds, DrawTimeout, () =>
                {
                    lock (_gate) return _disposed;
                });
                Keep(cell, picture);
                if (picture is not null)
                {
                    Ready?.Invoke();
                }
                else if (session.IsBroken)
                {
                    session.Dispose();
                    session = null;
                }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Previews are an extra. Without them the seek bar shows the time alone.
            Trace.TraceWarning($"No seek bar pictures: {e.GetType().Name}: {e.Message}");
            lock (_gate) _disposed = true;
        }
        finally
        {
            session?.Dispose();
        }
    }

    private void Keep(int cell, PreviewPicture? picture)
    {
        lock (_gate)
        {
            if (picture is null)
            {
                _failedAt[cell] = Stopwatch.GetTimestamp();
                return;
            }

            _failedAt.Remove(cell);
            _pictures[cell] = _byUse.AddFirst((cell, picture));
            if (_byUse.Count <= Kept) return;
            _pictures.Remove(_byUse.Last!.Value.Cell);
            _byUse.RemoveLast();
        }
    }

    /// <summary>The second libmpv, for as long as pictures are asked for. Used by the drawing thread alone.</summary>
    private sealed class Session : IMpvListener, IDisposable
    {
        private const ulong SeekId = 1;

        private readonly AutoResetEvent _wake;
        private readonly IMpv _mpv;
        private readonly MpvPicture? _picture;

        // Written by libmpv's event thread, read by the drawing thread after a wake.
        private volatile bool _loaded;
        private volatile bool _failed;
        private volatile bool _there;
        private volatile int _width;
        private volatile int _height;

        public Session(string file, Func<IReadOnlyDictionary<string, string>, IMpvListener, IMpv> connect, AutoResetEvent wake)
        {
            _wake = wake;
            _mpv = connect(MpvOptions.ForPreviews(), this);
            _picture = _mpv.OpenPicture(0, () => _wake.Set());
            if (_picture is null)
            {
                _mpv.Dispose();
                throw new InvalidOperationException("libmpv can't draw in memory.");
            }

            _mpv.Command(0, MpvOptions.Open(file, 0));
        }

        /// <summary>It gives no more pictures. Another one may.</summary>
        public bool IsBroken => _failed;

        public PreviewPicture? Draw(double seconds, TimeSpan timeout, Func<bool> cancelled)
        {
            var waited = Stopwatch.StartNew();
            if (!WaitFor(() => _loaded && _there && _width > 0 && _height > 0)) return null;

            _there = false;
            _mpv.Command(SeekId, "seek", MpvOptions.Seconds(seconds), "absolute+keyframes");
            if (!WaitFor(() => _there)) return null;

            var height = Math.Max(1, (int)Math.Round((double)PictureWidth * _height / _width));
            var stride = PictureWidth * BytesPerPixel;
            var pixels = GC.AllocateUninitializedArray<byte>(stride * height);
            var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
            try
            {
                _picture!.Update();
                return _picture.RenderTo(pinned.AddrOfPinnedObject(), PictureWidth, height, stride, onTime: false)
                    ? new PreviewPicture(PictureWidth, height, pixels)
                    : null;
            }
            finally
            {
                pinned.Free();
            }

            // libmpv's threads wake this one for every event and frame. Its frame signal has to be answered, or it draws no more.
            bool WaitFor(Func<bool> condition)
            {
                while (!condition())
                {
                    if (_failed || cancelled() || waited.Elapsed > timeout) return false;
                    _wake.WaitOne(TimeSpan.FromMilliseconds(100));
                    _picture!.Update();
                }

                return true;
            }
        }

        public void Dispose()
        {
            _picture?.Dispose();
            _mpv.Dispose();
        }

        public void Number(MpvProperty property, double value)
        {
            if (property == MpvProperty.Width) _width = (int)value;
            else if (property == MpvProperty.Height) _height = (int)value;
            else return;
            _wake.Set();
        }

        public void Flag(MpvProperty property, bool value)
        {
        }

        public void Text(MpvProperty property, string? value)
        {
        }

        public void FileLoaded() => _loaded = true;

        public void FileEnded(string? error)
        {
            _failed = true;
            _wake.Set();
        }

        public void SeekStarted()
        {
        }

        public void Restarted()
        {
            _there = true;
            _wake.Set();
        }

        public void Replied(ulong id, bool ok, string? value)
        {
            if (id != SeekId || ok) return;
            _failed = true;
            _wake.Set();
        }
    }
}
