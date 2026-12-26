using System.Buffers.Binary;
using System.Text;
using ReelCabin.Core.Credits;

namespace ReelCabin.Core.Tests.Credits;

/// <summary>Writes just enough of a Matroska file for its index to be read, laid out as mkvmerge does: the index is last.</summary>
internal static class MatroskaBytes
{
    private const int Video = 1;
    private const int Audio = 2;
    private const int Subtitle = 3;

    /// <param name="index">What the file is to say about itself.</param>
    /// <param name="attachment">Bytes of a part that sits before the video, as fonts do.</param>
    public static byte[] Write(VideoIndex index, int attachment = 0)
    {
        var info = Part(0x1549A966, Part(0x2AD7B1, Number(1_000_000)), Part(0x4489, Double(index.DurationS * 1000)));
        var tracks = Part(0x1654AE6B, Track(Audio, 2), Track(Video, 1), Track(Subtitle, 17));
        var chapters = Part(0x1043A770, Part(0x45B9, index.Chapters.Select(c => Part(0xB6,
            Part(0x91, Number((long)(c.StartS * 1e9))),
            Part(0x80, Part(0x85, Encoding.UTF8.GetBytes(c.Name))))).ToArray()));
        var video = Part(0x1F43B675, new byte[5000]);
        var fonts = Part(0x1941A469, new byte[attachment]);
        var cues = Part(0x1C53BB6B,
            index.Keyframes.Select(k => Cue(k.AtS, Video, Part(0xF1, Number(k.Position))))
                .Concat(index.Lines.Select(l => Cue(l.StartS, Subtitle, Part(0xF1, Number(1)), Part(0xB2, Number(Ticks(l.EndS - l.StartS))))))
                .ToArray());

        // The table of contents holds positions that depend on its own length, so every number in it takes 8 bytes.
        byte[] Contents(long at)
        {
            var (first, all) = (at, new List<byte[]>());
            foreach (var (id, part) in new (uint, byte[])[] { (0x1549A966, info), (0x1654AE6B, tracks), (0x1043A770, chapters), (0x1941A469, fonts), (0x1F43B675, video), (0x1C53BB6B, cues) })
            {
                if (id is 0x1549A966 or 0x1C53BB6B or 0x1654AE6B or 0x1043A770)
                    all.Add(Part(0x4DBB, Part(0x53AB, Id(id)), Part(0x53AC, Fixed(first))));
                first += part.Length;
            }

            return Part(0x114D9B74, all.ToArray());
        }

        var contents = Contents(Contents(0).Length);
        return Join(
            Part(0x1A45DFA3, Part(0x4282, Encoding.ASCII.GetBytes("matroska"))),
            Part(0x18538067, contents, info, tracks, chapters, fonts, video, cues));
    }

    private static byte[] Track(int number, int type) => Part(0xAE, Part(0xD7, Number(number)), Part(0x83, Number(type)));

    private static byte[] Cue(double atS, int track, params byte[][] fields) =>
        Part(0xBB, Part(0xB3, Number(Ticks(atS))), Part(0xB7, [Part(0xF7, Number(track)), .. fields]));

    private static long Ticks(double seconds) => (long)Math.Round(seconds * 1000);

    private static byte[] Part(uint id, params byte[][] content)
    {
        var body = Join(content);
        var length = Fixed(body.Length);
        length[0] = 1; // an 8-byte length
        return Join(Id(id), length, body);
    }

    private static byte[] Id(uint id) => Fixed(id).SkipWhile(b => b == 0).ToArray();

    private static byte[] Number(long value) => Fixed(value).SkipWhile(b => b == 0).DefaultIfEmpty().ToArray();

    private static byte[] Fixed(long value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Double(double value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
}
