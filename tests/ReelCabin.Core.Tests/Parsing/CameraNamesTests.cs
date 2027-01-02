using ReelCabin.Core.Parsing;

namespace ReelCabin.Core.Tests.Parsing;

public class CameraNamesTests
{
    [Theory]
    [InlineData("IMG_4021.MOV")]
    [InlineData("IMG_E4021.MOV")]
    [InlineData("IMG_4021 (2).mov")]
    [InlineData("IMG_4021 - Copy.mp4")]
    [InlineData("VID_20210704_123456.mp4")]
    [InlineData("VID_20210704_123456789.mp4")]
    [InlineData("PXL_20210704_123456789.mp4")]
    [InlineData("PXL_20210704_123456789.TS.mp4")]
    [InlineData("PXL_20210704_123456789~2.mp4")]
    [InlineData("VID-20210704-WA0013.mp4")]
    [InlineData("20210704_123456.mp4")]
    [InlineData("20210704_123456(0).mp4")]
    [InlineData("DSC_0542.MOV")]
    [InlineData("MVI_0042.AVI")]
    [InlineData("DSC_0042.MOV")]
    [InlineData("DSCN0042.MP4")]
    [InlineData("DSC00042.MP4")]
    [InlineData("GOPR0042.MP4")]
    [InlineData("GH010042.MP4")]
    [InlineData("GX020042.MP4")]
    [InlineData("DJI_0042.MP4")]
    [InlineData("DJI_20230704123456_0042_D.MP4")]
    [InlineData(@"Phone\2021\IMG_4021.MOV")]
    [InlineData(@"Summer 2019\IMG_4021.MOV")]
    public void AName_OnlyACameraGives_IsOne(string path) => Assert.True(CameraNames.IsMatch(path));

    [Theory]
    [InlineData("IMG.mp4")]
    [InlineData("1917.mp4")]
    [InlineData("2012 (2009).mp4")]
    [InlineData("300.avi")]
    [InlineData("P2.avi")]
    [InlineData("C.R.A.Z.Y.avi")]
    [InlineData("VID.2021.1080p.mp4")]
    [InlineData("DJI.The.Movie.2019.mp4")]
    [InlineData("GOPR0042 Extended Cut.mp4")]
    [InlineData("IMG_4021.Heat.1995.mp4")]
    [InlineData("VID_20211399_123456.mp4")] // no such day
    [InlineData("VID_20210704_993456.mp4")] // no such time
    [InlineData("VID_19210704_123456.mp4")]
    [InlineData("IMG_4021.mkv")] // no camera writes it
    [InlineData("video_2021-07-04_12-34-56.mp4")] // a download from Telegram, which can be a film
    [InlineData("20210704.mp4")]
    [InlineData("20210704_1234_Film4.mp4")] // a recording of television
    [InlineData("20210704_123456_Heat.mp4")]
    [InlineData("VID_20210704_123456_Heat.mp4")]
    [InlineData("DSC_0101.mp4")] // Star Trek: Discovery
    [InlineData("DSC0101.mp4")]
    [InlineData("Screen_Recording_20210704_123456_Netflix.mp4")]
    [InlineData("S01E02.mp4")]
    [InlineData("00042.MTS")] // a camcorder's, and a Blu-ray's too
    [InlineData(@"Inception (2010)\IMG_4021.MOV")]
    [InlineData(@"Inception {tmdb-27205}\IMG_4021.MOV")]
    [InlineData(@"Arcane\Season 1\IMG_4021.MOV")]
    public void AName_ThatCouldBeAnythingElse_IsNone(string path) => Assert.False(CameraNames.IsMatch(path));
}
