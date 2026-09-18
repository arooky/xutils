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

    [Fact]
    public void ZeroTolerance_KeepsStrictOrder()
    {
        DateTime older = new(2026, 9, 17, 5, 0, 0, DateTimeKind.Utc);
        DateTime newer = older.AddMilliseconds(200);
        Assert.Equal(NewerSide.First, NewerCompare.Compare(newer, older, TimeSpan.Zero));
        Assert.Equal(NewerSide.Second, NewerCompare.Compare(older, newer, TimeSpan.Zero));
    }

    [Fact]
    public void WithinTolerance_IsEqual()
    {
        DateTime older = new(2026, 9, 17, 5, 0, 0, DateTimeKind.Utc);
        DateTime newer = older.AddMilliseconds(200);
        TimeSpan tolerance = TimeSpan.FromSeconds(1);
        Assert.Equal(NewerSide.Equal, NewerCompare.Compare(newer, older, tolerance));
        Assert.Equal(NewerSide.Equal, NewerCompare.Compare(older, newer, tolerance));
    }

    [Fact]
    public void ExactlyAtTolerance_IsEqual()
    {
        DateTime older = new(2026, 9, 17, 5, 0, 0, DateTimeKind.Utc);
        DateTime newer = older.AddMilliseconds(500);
        Assert.Equal(NewerSide.Equal, NewerCompare.Compare(newer, older, TimeSpan.FromMilliseconds(500)));
    }

    [Fact]
    public void BeyondTolerance_KeepsWinner()
    {
        DateTime older = new(2026, 9, 17, 5, 0, 0, DateTimeKind.Utc);
        DateTime newer = older.AddSeconds(2);
        TimeSpan tolerance = TimeSpan.FromMilliseconds(500);
        Assert.Equal(NewerSide.First, NewerCompare.Compare(newer, older, tolerance));
        Assert.Equal(NewerSide.Second, NewerCompare.Compare(older, newer, tolerance));
    }
}
