using ReelCabin.Core.Party;

namespace ReelCabin.Core.Tests.Party;

public sealed class PartyTextTests
{
    [Theory]
    [InlineData("Hello", "Hello")]
    [InlineData("  Hello  there ", "Hello there")]
    [InlineData("one\r\n\r\ntwo\tthree", "one two three")]
    [InlineData("line\u2028separator\u2029", "line separator")]
    [InlineData("be\u0007ll\u001b[31m", "bell[31m")]
    [InlineData("Anna\u202e desuap", "Anna desuap")]
    [InlineData("\u2066a\u2069 \u200eb\u200f \u061cc", "a b c")]
    [InlineData("in\u200bvis\ufeffible\u00ad", "invisible")]
    [InlineData("half \ud83d", "half")]
    [InlineData("👩\u200d👧 نمی\u200cخواهم", "👩\u200d👧 نمی\u200cخواهم")]
    [InlineData("שלום Привіт 你好", "שלום Привіт 你好")]
    [InlineData("<b>not bold</b> **either**", "<b>not bold</b> **either**")]
    public void Clean_LeavesPlainText_OnOneLine(string text, string clean) => Assert.Equal(clean, PartyText.Clean(text));

    [Theory]
    [InlineData("")]
    [InlineData(" \n\t")]
    [InlineData("\u202e\u200b")]
    [InlineData("\u200d \u200c")]
    public void Clean_NothingToShow_IsEmpty(string text) => Assert.Equal("", PartyText.Clean(text));

    [Fact]
    public void Room_ShowsNamesInTheSameForm()
    {
        var room = new PartyRoom("r1", new PartyFile(10, 20, "The Film", 6000), new PartySeat(1, 1, "Sam\u202e\n"), 0, 0);
        room.Join(new PartySeat(2, 2, "\u200b"), 0);

        Assert.Equal(["Sam", "Guest"], room.State(1, 0).Members.Select(m => m.Name));
        Assert.Equal(["Sam opened the room", "Guest joined"], room.Messages(0).Select(line => line.Text));
    }
}
