using Runx;

namespace Runx.Tests;

public class DurationParserTests
{
    [Theory]
    [InlineData("500ms", 500)]
    [InlineData("5s", 5000)]
    [InlineData("1.5s", 1500)]
    [InlineData("1m", 60_000)]
    [InlineData("1m30s", 90_000)]
    [InlineData("  2s  ", 2000)]
    public void ParsesKnownForms(string input, double expectedMs)
        => Assert.Equal(expectedMs, DurationParser.Parse(input).TotalMilliseconds);

    [Theory]
    [InlineData("")]
    [InlineData("5")]
    [InlineData("5x")]
    [InlineData("ms")]
    [InlineData("0s")]
    [InlineData("-1s")]
    [InlineData("abc")]
    public void RejectsInvalid(string input)
    {
        RunxException ex = Assert.Throws<RunxException>(() => DurationParser.Parse(input));
        Assert.Equal("invalid_duration", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
    }

    [Fact]
    public void Parse_SingleSegmentBeyondTimeSpan_ThrowsInvalidDuration()
    {
        // 300 位十进制仍是有限 double，但换算后超出 TimeSpan.FromMilliseconds。
        string input = new string('9', 300) + "s";
        RunxException ex = Assert.Throws<RunxException>(() => DurationParser.Parse(input));
        Assert.Equal("invalid_duration", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
        Assert.Equal(3, ex.ExitCode);
    }

    [Fact]
    public void Parse_CumulativeOverflow_ThrowsInvalidDuration()
    {
        // 6e11 秒单独落在 TimeSpan 内且为正时长；两段相加超过 MaxValue。
        const string segment = "600000000000s";
        Assert.Equal(TimeSpan.FromSeconds(600_000_000_000d), DurationParser.Parse(segment));

        RunxException ex = Assert.Throws<RunxException>(() => DurationParser.Parse(segment + segment));
        Assert.Equal("invalid_duration", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
        Assert.Equal(3, ex.ExitCode);
    }
}
