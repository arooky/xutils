using Newerx;

namespace Newerx.Tests;

public class NewerCompareTests
{
    [Fact]
    public void FirstStrictlyLater_IsFirst()
    {
        DateTime older = new(2026, 9, 17, 5, 0, 0, DateTimeKind.Utc);
        DateTime newer = older.AddSeconds(2);
        Assert.Equal(NewerSide.First, NewerCompare.Compare(newer, older));
    }

    [Fact]
    public void FirstStrictlyEarlier_IsSecond()
    {
        DateTime older = new(2026, 9, 17, 5, 0, 0, DateTimeKind.Utc);
        DateTime newer = older.AddSeconds(2);
        Assert.Equal(NewerSide.Second, NewerCompare.Compare(older, newer));
    }

    [Fact]
    public void EqualTicks_IsEqual()
    {
        DateTime t = new(2026, 9, 17, 6, 0, 0, DateTimeKind.Utc);
        Assert.Equal(NewerSide.Equal, NewerCompare.Compare(t, t));
    }
}
