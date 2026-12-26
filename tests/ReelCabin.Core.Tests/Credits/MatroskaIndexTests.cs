using ReelCabin.Core.Credits;

namespace ReelCabin.Core.Tests.Credits;

public sealed class MatroskaIndexTests
{
    private static readonly VideoIndex Sample = new(
        1300.5,
        [new Keyframe(0, 0), new Keyframe(10.01, 70_000), new Keyframe(12.5, 5_000_000_000)],
        [new SubtitleLine(3, 5.25), new SubtitleLine(1290, 1292)],
        [new ChapterMark(0, "Intro"), new ChapterMark(1240.125, "Кінцеві титри")]);

    [Theory]
    [InlineData(0)]
    [InlineData(200_000)] // more than is read at first, so only the table of contents leads to the index
    public void Read_GivesTheLengthKeyframesLinesAndChapters(int attachment)
    {
        var read = MatroskaIndex.Read(new MemoryStream(MatroskaBytes.Write(Sample, attachment)));

        Assert.NotNull(read);
        Assert.Equal(1300.5, read.DurationS, 3);
        Assert.Equal(Sample.Keyframes, read.Keyframes);
        Assert.Equal(Sample.Lines, read.Lines);
        Assert.Equal(Sample.Chapters, read.Chapters);
    }

    [Fact]
    public void Read_AskingForLittle_NeverReadsTheVideo()
    {
        var file = new CountingStream(MatroskaBytes.Write(Sample, attachment: 4_000_000));

        Assert.NotNull(MatroskaIndex.Read(file));

        Assert.InRange(file.BytesRead, 1, 100_000);
    }

    [Fact]
    public void Read_FileCutShortAnywhere_GivesNothingOrTheWholeIndex_AndNeverThrows()
    {
        var whole = MatroskaBytes.Write(Sample);

        for (var length = 0; length < whole.Length; length += 7) Assert.Null(MatroskaIndex.Read(new MemoryStream(whole[..length])));
    }

    [Fact]
    public void Read_DamagedAnywhere_NeverThrows()
    {
        var random = new Random(7);
        var whole = MatroskaBytes.Write(Sample);
        for (var i = 0; i < 2000; i++)
        {
            var damaged = whole.ToArray();
            for (var n = 0; n < 4; n++) damaged[random.Next(damaged.Length)] = (byte)random.Next(256);

            Assert.Null(Record.Exception(() => MatroskaIndex.Read(new MemoryStream(damaged))));
        }
    }

    [Fact]
    public void Read_AnotherFormat_GivesNothing() => Assert.Null(MatroskaIndex.Read(new MemoryStream("....ftypisom, an MP4 file"u8.ToArray())));

    private sealed class CountingStream(byte[] data) : MemoryStream(data)
    {
        public long BytesRead { get; private set; }

        // Every other way to read a stream derived from MemoryStream ends here.
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }
    }
}
