using Newerx;

namespace Newerx.Tests;

/// <summary>
/// 时长解析测试（纯函数，零 I/O）：合法形态的换算与非法形态的退出码语义。
/// 非法输入一律 invalid_duration / 退出码 3（conventions §2）。
/// 与 timex 差别：0s / 0ms 合法（容差 0 = 精确比较）。
/// </summary>
public class DurationParserTests
{
    [Theory]
    [InlineData("500ms", 500)]
    [InlineData("1ms", 1)]
    [InlineData("5s", 5_000)]
    [InlineData("1s", 1_000)]
    [InlineData("1.5s", 1_500)]
    [InlineData("0.5s", 500)]
    [InlineData("1m", 60_000)]
    [InlineData("1m30s", 90_000)]
    [InlineData("2m5s500ms", 125_500)]
    [InlineData("1.5m", 90_000)]
    [InlineData("0s", 0)]
    [InlineData("0ms", 0)]
    public void Parse_ValidForms_ConvertsToMilliseconds(string input, double expectedMs)
        => Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), DurationParser.Parse(input));

    [Theory]
    [InlineData("  5s  ")]
    [InlineData("\t5s\n")]
    public void Parse_TrimsSurroundingWhitespace(string input)
        => Assert.Equal(TimeSpan.FromSeconds(5), DurationParser.Parse(input));

    [Theory]
    [InlineData("abc")]
    [InlineData("5x")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("5")]
    [InlineData("ms")]
    [InlineData("-1s")]
    [InlineData("0")]
    [InlineData("1.2.3s")]
    [InlineData("1h")]
    [InlineData("1m30")]
    public void Parse_InvalidForms_ThrowsInvalidDuration_Exit3(string input)
    {
        NewerxException e = Assert.Throws<NewerxException>(() => DurationParser.Parse(input));
        Assert.Equal("invalid_duration", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
        Assert.Equal(3, e.ExitCode);
    }

    [Fact]
    public void Parse_InvalidDurationMessage_ListsExpectedForms()
    {
        NewerxException e = Assert.Throws<NewerxException>(() => DurationParser.Parse("5x"));
        Assert.Contains("invalid duration '5x'", e.Message);
        Assert.Contains("500ms", e.Message);
        Assert.Contains("1m30s", e.Message);
    }

    [Fact]
    public void Parse_SingleSegmentBeyondTimeSpan_ThrowsInvalidDuration()
    {
        // 300 位十进制仍是有限 double，但换算后超出 TimeSpan.FromMilliseconds。
        string input = new string('9', 300) + "s";
        NewerxException e = Assert.Throws<NewerxException>(() => DurationParser.Parse(input));
        Assert.Equal("invalid_duration", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
        Assert.Equal(3, e.ExitCode);
    }

    [Fact]
    public void Parse_CumulativeOverflow_ThrowsInvalidDuration()
    {
        // 6e11 秒单独落在 TimeSpan 内；两段相加超过 MaxValue。
        const string segment = "600000000000s";
        Assert.Equal(TimeSpan.FromSeconds(600_000_000_000d), DurationParser.Parse(segment));

        NewerxException e = Assert.Throws<NewerxException>(() => DurationParser.Parse(segment + segment));
        Assert.Equal("invalid_duration", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
        Assert.Equal(3, e.ExitCode);
    }
}
