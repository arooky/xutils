using Timex;

namespace Timex.Tests;

/// <summary>
/// 时长解析测试（纯函数，零 I/O）：合法形态的换算与非法形态的退出码语义。
/// 非法输入一律 invalid_duration / 退出码 3（conventions §2）。
/// </summary>
public class DurationParserTests
{
    // ---- 合法形态：数值 + 单位（ms|s|m），多段相加 ----

    [Theory]
    [InlineData("500ms", 500)]
    [InlineData("1ms", 1)]
    [InlineData("0.0001ms", 0.0001)]
    [InlineData("0.00005ms0.00005ms", 0.0001)]
    [InlineData("5s", 5_000)]
    [InlineData("1.5s", 1_500)]
    [InlineData("0.5s", 500)]
    [InlineData("1m", 60_000)]
    [InlineData("1m30s", 90_000)]
    [InlineData("2m5s500ms", 125_500)]
    [InlineData("1.5m", 90_000)]
    public void Parse_ValidForms_ConvertsToMilliseconds(string input, double expectedMs)
        => Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), DurationParser.Parse(input));

    [Theory]
    [InlineData("  5s  ")]
    [InlineData("\t5s\n")]
    public void Parse_TrimsSurroundingWhitespace(string input)
        => Assert.Equal(TimeSpan.FromSeconds(5), DurationParser.Parse(input));

    // ---- 非法形态：一律 invalid_duration + 退出码 3 ----

    [Theory]
    [InlineData("abc")]        // 无数值段
    [InlineData("5x")]         // 未知单位
    [InlineData("")]           // 空串
    [InlineData("   ")]        // 全空白
    [InlineData("5")]          // 缺单位
    [InlineData("ms")]         // 缺数值
    [InlineData("-1s")]        // 负号不接受（负时长无意义）
    [InlineData("0s")]         // 语法合法但时长为 0，对超时无意义
    [InlineData("0ms")]        // 同上（边界）
    [InlineData("0.00001ms")]  // 正值，换算为 TimeSpan 后不足一刻度
    [InlineData("0")]          // 缺单位且为 0
    [InlineData("1.2.3s")]     // 数值段非法
    [InlineData("1h")]         // 单位超出 ms|s|m
    [InlineData("1m30")]       // 末段缺单位
    public void Parse_InvalidForms_ThrowsInvalidDuration_Exit3(string input)
    {
        TimexException e = Assert.Throws<TimexException>(() => DurationParser.Parse(input));
        Assert.Equal("invalid_duration", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
        Assert.Equal(3, e.ExitCode);
    }

    [Fact]
    public void Parse_InvalidDurationMessage_ListsExpectedForms()
    {
        // 错误消息需给出可照抄的合法形态（conventions §3.2：message 面向人类）
        TimexException e = Assert.Throws<TimexException>(() => DurationParser.Parse("5x"));
        Assert.Contains("invalid duration '5x'", e.Message);
        Assert.Contains("500ms", e.Message);
        Assert.Contains("1m30s", e.Message);
    }

    [Fact]
    public void Parse_SingleSegmentBeyondTimeSpan_ThrowsInvalidDuration()
    {
        // 300 位十进制仍是有限 double，但换算后超出 TimeSpan.FromMilliseconds。
        string input = new string('9', 300) + "s";
        TimexException e = Assert.Throws<TimexException>(() => DurationParser.Parse(input));
        Assert.Equal("invalid_duration", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
        Assert.Equal(3, e.ExitCode);
    }

    [Fact]
    public void Parse_CumulativeOverflow_ThrowsInvalidDuration()
    {
        // 6e11 秒单独落在 TimeSpan 内且大于 0；两段相加超过 MaxValue。
        const string segment = "600000000000s";
        Assert.Equal(TimeSpan.FromSeconds(600_000_000_000d), DurationParser.Parse(segment));

        TimexException e = Assert.Throws<TimexException>(() => DurationParser.Parse(segment + segment));
        Assert.Equal("invalid_duration", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
        Assert.Equal(3, e.ExitCode);
    }
}
