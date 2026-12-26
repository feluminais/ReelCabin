using System.Buffers.Binary;
using System.Text;

namespace ReelCabin.Core.Credits;

/// <summary>
/// Reads the index of a Matroska file (MKV, WebM). The file's own table of contents says where the index is, so this
/// takes a handful of small reads whatever the size of the file.
/// </summary>
/// <remarks>The format: https://www.matroska.org/technical/elements.html.</remarks>
public static class MatroskaIndex
{
    // Far above what a long film with many subtitle tracks has. More than this is a broken size.
    private const long MaxElementBytes = 32 * 1024 * 1024;
    private const int HeadBytes = 64 * 1024;

    private const uint Ebml = 0x1A45DFA3;
    private const uint Segment = 0x18538067;
    private const uint SeekHead = 0x114D9B74;
    private const uint Info = 0x1549A966;
    private const uint Tracks = 0x1654AE6B;
    private const uint Chapters = 0x1043A770;
    private const uint Cues = 0x1C53BB6B;
    private const uint Cluster = 0x1F43B675;

    private const int VideoTrack = 1;
    private const int SubtitleTrack = 17;

    /// <returns>Null for a stream that is no Matroska file, or one without a length or an index.</returns>
    public static VideoIndex? Read(Stream file)
    {
        ArgumentNullException.ThrowIfNull(file);
        try
        {
            var head = ReadAt(file, 0, HeadBytes);
            var position = 0;
            if (Next(head, ref position) is not { Id: Ebml } ebml) return null;

            if (ebml.End > head.Length) return null;
            position = (int)ebml.End;
            if (Next(head, ref position) is not { Id: Segment }) return null;

            var segment = position;
            var places = Places(head, segment);
            if (Element(file, segment, places, Info) is not { } info
                || Element(file, segment, places, Tracks) is not { } tracks
                || Element(file, segment, places, Cues) is not { } cues)
            {
                return null;
            }

            var (scale, duration) = ParseInfo(info);
            if (duration is not > 0 || TracksOf(tracks) is not { Video: { } video } known) return null;

            var (keyframes, lines) = ParseCues(cues, scale, video, known.Subtitles);
            return new VideoIndex(duration, keyframes, lines, Element(file, segment, places, Chapters) is { } chapters ? ParseChapters(chapters) : []);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or OverflowException)
        {
            return null; // damaged, or still being downloaded
        }
    }

    // Where each part is, from the segment's start. The parts ahead of the video come from walking them, the rest from
    // the table of contents among them.
    private static Dictionary<uint, long> Places(byte[] head, int segment)
    {
        var places = new Dictionary<uint, long>();
        var position = segment;
        while (true)
        {
            var at = position;
            if (Next(head, ref position) is not { } element || element.Id == Cluster) return places;

            places.TryAdd(element.Id, at - segment);
            if (element.End > head.Length) return places;

            if (element.Id == SeekHead)
            {
                foreach (var seek in Children(head, element).Where(e => e.Id == 0x4DBB))
                {
                    uint? id = null;
                    long? to = null;
                    foreach (var part in Children(head, seek))
                    {
                        if (part.Id == 0x53AB) id = (uint)Number(head, part);
                        else if (part.Id == 0x53AC) to = Number(head, part);
                    }

                    if (id is { } known && to is { } place) places.TryAdd(known, place);
                }
            }

            position = (int)element.End;
        }
    }

    private static byte[]? Element(Stream file, int segment, Dictionary<uint, long> places, uint id)
    {
        if (!places.TryGetValue(id, out var place)) return null;

        var start = checked(segment + place);
        var position = 0;
        if (Next(ReadAt(file, start, 16), ref position) is not { } element || element.Id != id) return null;
        if (element.Length > MaxElementBytes) throw new InvalidDataException();

        var body = ReadAt(file, start + position, (int)element.Length);
        return body.Length == element.Length ? body : throw new EndOfStreamException();
    }

    private static (double Scale, double Duration) ParseInfo(byte[] info)
    {
        long scale = 1_000_000; // nanoseconds for one tick
        double ticks = 0;
        foreach (var part in Children(info))
        {
            if (part.Id == 0x2AD7B1) scale = Number(info, part);
            else if (part.Id == 0x4489)
            {
                var bytes = info.AsSpan(part.Start, part.Size);
                ticks = part.Size switch
                {
                    4 => BinaryPrimitives.ReadSingleBigEndian(bytes),
                    8 => BinaryPrimitives.ReadDoubleBigEndian(bytes),
                    _ => 0,
                };
            }
        }

        return (scale / 1e9, ticks * scale / 1e9);
    }

    private static (long? Video, HashSet<long> Subtitles) TracksOf(byte[] tracks)
    {
        long? video = null;
        var subtitles = new HashSet<long>();
        foreach (var entry in Children(tracks).Where(e => e.Id == 0xAE))
        {
            long number = 0, type = 0;
            foreach (var part in Children(tracks, entry))
            {
                if (part.Id == 0xD7) number = Number(tracks, part);
                else if (part.Id == 0x83) type = Number(tracks, part);
            }

            if (type == VideoTrack) video ??= number;
            else if (type == SubtitleTrack) subtitles.Add(number);
        }

        return (video, subtitles);
    }

    private static (IReadOnlyList<Keyframe> Keyframes, IReadOnlyList<SubtitleLine> Lines) ParseCues(
        byte[] cues, double scale, long video, HashSet<long> subtitles)
    {
        var keyframes = new List<Keyframe>();
        var lines = new List<SubtitleLine>();
        foreach (var point in Children(cues).Where(e => e.Id == 0xBB))
        {
            double at = 0;
            foreach (var part in Children(cues, point))
            {
                if (part.Id == 0xB3) at = Number(cues, part) * scale;
                if (part.Id != 0xB7) continue;

                long track = 0, cluster = 0, inside = 0, length = 0;
                foreach (var field in Children(cues, part))
                {
                    switch (field.Id)
                    {
                        case 0xF7: track = Number(cues, field); break;
                        case 0xF1: cluster = Number(cues, field); break;
                        case 0xF0: inside = Number(cues, field); break;
                        case 0xB2: length = Number(cues, field); break;
                    }
                }

                if (track == video) keyframes.Add(new Keyframe(at, checked(cluster + inside)));
                else if (length > 0 && subtitles.Contains(track)) lines.Add(new SubtitleLine(at, at + (length * scale)));
            }
        }

        return (keyframes.OrderBy(k => k.AtS).DistinctBy(k => k.AtS).ToList(), lines.OrderBy(l => l.StartS).ToList());
    }

    private static List<ChapterMark> ParseChapters(byte[] chapters)
    {
        // A file can hold several lists of chapters. Players show the first one.
        var marks = new List<ChapterMark>();
        foreach (var atom in Children(chapters).Where(e => e.Id == 0x45B9).Take(1).SelectMany(edition => Children(chapters, edition)).Where(e => e.Id == 0xB6))
        {
            double start = 0;
            string? name = null;
            var hidden = false;
            foreach (var part in Children(chapters, atom))
            {
                if (part.Id == 0x91) start = Number(chapters, part) / 1e9;
                else if (part.Id == 0x98) hidden = Number(chapters, part) != 0;
                else if (part.Id == 0x80 && name is null)
                {
                    name = Children(chapters, part).Where(e => e.Id == 0x85)
                        .Select(e => Encoding.UTF8.GetString(chapters, e.Start, e.Size).TrimEnd('\0').Trim()).FirstOrDefault();
                }
            }

            if (!hidden) marks.Add(new ChapterMark(start, name ?? ""));
        }

        return marks.OrderBy(m => m.StartS).ToList();
    }

    // One element: its id, and where its content starts and how long it is. The content may go on past the data read.
    private readonly record struct Part(uint Id, int Start, long Length)
    {
        public int Size => (int)Length;

        public long End => Start + Length;
    }

    private static IEnumerable<Part> Children(byte[] data) => Children(data, new Part(0, 0, data.Length));

    private static IEnumerable<Part> Children(byte[] data, Part parent)
    {
        var position = parent.Start;
        while (position < parent.End)
        {
            if (Next(data, ref position) is not { } child || child.End > parent.End) throw new InvalidDataException();
            yield return child;
            position = (int)child.End;
        }
    }

    // Reads the id and length at the position and moves it to the content. Null at the end of the data.
    private static Part? Next(byte[] data, ref int position)
    {
        var at = position;
        if (Variable(data, ref at, keepMarker: true) is not { } id || Variable(data, ref at, keepMarker: false) is not { } length) return null;
        if (id > uint.MaxValue) throw new InvalidDataException();

        position = at;
        return new Part((uint)id, at, length);
    }

    // A number whose first byte says how many bytes it takes. A length with every bit set is unknown (a live recording),
    // and reads as far too long.
    private static long? Variable(byte[] data, ref int position, bool keepMarker)
    {
        if (position >= data.Length) return null;

        var first = data[position];
        if (first == 0) throw new InvalidDataException();
        var bytes = System.Numerics.BitOperations.LeadingZeroCount((uint)first) - 24 + 1;
        if (position + bytes > data.Length) return null;

        long value = keepMarker ? first : first & ((1 << (8 - bytes)) - 1);
        for (var i = 1; i < bytes; i++) value = (value << 8) | data[position + i];
        position += bytes;
        return value;
    }

    private static long Number(byte[] data, Part part)
    {
        if (part.Length > 8) throw new InvalidDataException();

        ulong value = 0;
        for (var i = 0; i < part.Size; i++) value = (value << 8) | data[part.Start + i];
        return value <= long.MaxValue ? (long)value : throw new InvalidDataException();
    }

    // Fewer bytes than asked for only at the end of the file.
    private static byte[] ReadAt(Stream file, long position, int count)
    {
        if (position < 0 || position > file.Length) throw new InvalidDataException();

        file.Position = position;
        var data = new byte[(int)Math.Min(count, file.Length - position)];
        file.ReadExactly(data);
        return data;
    }
}
