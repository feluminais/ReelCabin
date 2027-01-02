using ReelCabin.Core.Library;

namespace ReelCabin.Core.Tests.Library;

public class AirDayTests
{
    // 2 January 2027 is a Saturday.
    [Theory]
    [InlineData(0, "Today")]
    [InlineData(1, "Tomorrow")]
    [InlineData(2, "Monday")]
    [InlineData(6, "Friday")]
    [InlineData(7, "9 Jan 2027")]
    [InlineData(14, "16 Jan 2027")]
    public void ADay_IsNamedByHowSoonItIs(int ahead, string expected)
    {
        var today = new DateOnly(2027, 1, 2);

        Assert.Equal(expected, AirDay.Text(today.AddDays(ahead), today));
    }
}
