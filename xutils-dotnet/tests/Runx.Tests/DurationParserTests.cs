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
}
