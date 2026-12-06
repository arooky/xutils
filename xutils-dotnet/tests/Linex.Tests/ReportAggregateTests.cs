using System.Text.Json;
using Linex;

namespace Linex.Tests;

/// <summary>
/// 多文件汇总超过 <see cref="int.MaxValue"/> 时不得回绕。
/// 用合成 <see cref="FileStat"/>，不创建数十亿行文件。
/// </summary>
public class ReportAggregateTests
{
    [Fact]
    public void Aggregate_PastInt32_DoesNotWrap_AndBothTracksPrintFullInteger()
    {
        const long expectedLines = (long)int.MaxValue + 3;
        const long expectedEmpty = (long)int.MaxValue + 1;
        const long expectedNonempty = 2;
        const long expectedBucket0 = (long)int.MaxValue + 1;

        var items = new List<FileStat>
        {
            new(
                "b.txt",
                Lines: 3,
                Empty: 1,
                Nonempty: 2,
                Longest: 121,
                Bucket0To40: 1,
                Bucket41To80: 1,
                Bucket81To120: 0,
                Bucket121Plus: 1),
            new(
                "a.txt",
                Lines: int.MaxValue,
                Empty: int.MaxValue,
                Nonempty: 0,
                Longest: 40,
                Bucket0To40: int.MaxValue),
        };

        LineReport report = CommandRuntime.BuildReport(
            items, [], longerThan: null, hits: null, histogram: true);

        Assert.Equal(2, report.Files);
        Assert.Equal(expectedLines, report.Lines);
        Assert.True(report.Lines > int.MaxValue);
        Assert.Equal(expectedEmpty, report.Empty);
        Assert.Equal(expectedNonempty, report.Nonempty);
        Assert.Equal(report.Lines, report.Empty + report.Nonempty);

        Assert.NotNull(report.Histogram);
        long bucketSum = report.Histogram.Bucket0To40
            + report.Histogram.Bucket41To80
            + report.Histogram.Bucket81To120
            + report.Histogram.Bucket121Plus;
        Assert.Equal(report.Lines, bucketSum);
        Assert.Equal(expectedBucket0, report.Histogram.Bucket0To40);
        Assert.Equal(1L, report.Histogram.Bucket41To80);
        Assert.Equal(0L, report.Histogram.Bucket81To120);
        Assert.Equal(1L, report.Histogram.Bucket121Plus);

        Assert.Equal("a.txt", report.Items[0].Path);
        Assert.Equal(int.MaxValue, report.Items[0].Lines);
        Assert.Equal(3, report.Items[1].Lines);
        Assert.Equal(121, report.Longest);
        Assert.Equal("b.txt", report.LongestPath);

        string human = report.ToHumanBlock(color: false, verbose: false);
        Assert.Contains("files      2\n", human);
        Assert.Contains("lines      2147483650\n", human);
        Assert.Contains("empty      2147483648\n", human);
        Assert.Contains("nonempty   2\n", human);
        Assert.Contains("longest    121\n", human);
        Assert.Contains("longest_in b.txt\n", human);
        Assert.Equal("2147483650 2147483648 2 121", report.ToQuietLine());

        string histogram = report.ToHistogramHuman(color: false);
        Assert.Contains("0-40       2147483648\n", histogram);
        Assert.Contains("41-80      1\n", histogram);
        Assert.Contains("81-120     0\n", histogram);
        Assert.Contains("121+       1\n", histogram);
        Assert.Equal("2147483648 1 0 1", report.ToHistogramQuiet());

        using JsonDocument doc = JsonDocument.Parse(JsonOut.Envelope(report));
        JsonElement root = doc.RootElement;
        Assert.Equal("0.6.1", root.GetProperty("version").GetString());
        Assert.DoesNotContain("bytes", human, StringComparison.Ordinal);
        JsonElement result = root.GetProperty("result");
        Assert.False(result.TryGetProperty("metrics", out _));
        Assert.False(result.GetProperty("items")[0].TryGetProperty("metrics", out _));
        Assert.Equal(JsonValueKind.Number, result.GetProperty("lines").ValueKind);
        Assert.Equal(JsonValueKind.Number, result.GetProperty("empty").ValueKind);
        Assert.Equal(JsonValueKind.Number, result.GetProperty("nonempty").ValueKind);
        Assert.Equal(expectedLines, result.GetProperty("lines").GetInt64());
        Assert.Equal(expectedEmpty, result.GetProperty("empty").GetInt64());
        Assert.Equal(expectedNonempty, result.GetProperty("nonempty").GetInt64());
        Assert.Equal(
            result.GetProperty("lines").GetInt64(),
            result.GetProperty("empty").GetInt64() + result.GetProperty("nonempty").GetInt64());

        JsonElement buckets = result.GetProperty("histogram");
        Assert.Equal(JsonValueKind.Number, buckets.GetProperty("0-40").ValueKind);
        Assert.Equal(expectedBucket0, buckets.GetProperty("0-40").GetInt64());
        Assert.Equal(1L, buckets.GetProperty("41-80").GetInt64());
        Assert.Equal(0L, buckets.GetProperty("81-120").GetInt64());
        Assert.Equal(1L, buckets.GetProperty("121+").GetInt64());
        long jsonBucketSum = buckets.GetProperty("0-40").GetInt64()
            + buckets.GetProperty("41-80").GetInt64()
            + buckets.GetProperty("81-120").GetInt64()
            + buckets.GetProperty("121+").GetInt64();
        Assert.Equal(result.GetProperty("lines").GetInt64(), jsonBucketSum);

        Assert.Equal(2, result.GetProperty("files").GetInt32());
        Assert.Equal(121, result.GetProperty("longest").GetInt32());
        Assert.Equal(int.MaxValue, result.GetProperty("items")[0].GetProperty("lines").GetInt32());
        Assert.Equal(JsonValueKind.Number, result.GetProperty("items")[0].GetProperty("lines").ValueKind);
        Assert.False(result.GetProperty("items")[0].TryGetProperty("0-40", out _));
    }

    [Fact]
    public void Aggregate_ZeroLongest_SelectsFirstOrdinalPath_AndEmptyInputStaysNull()
    {
        var items = new List<FileStat>
        {
            new("b.txt", Lines: 1, Empty: 1, Nonempty: 0, Longest: 0),
            new("a.txt", Lines: 0, Empty: 0, Nonempty: 0, Longest: 0),
        };
        LineReport report = CommandRuntime.BuildReport(items, [], null, null, histogram: false);
        Assert.Equal("a.txt", report.LongestPath);
        Assert.Contains("longest_in a.txt\n", report.ToHumanBlock(color: false, verbose: false));
        using JsonDocument json = JsonDocument.Parse(JsonOut.Envelope(report));
        Assert.Equal("a.txt", json.RootElement.GetProperty("result").GetProperty("longest_path").GetString());
        LineReport empty = CommandRuntime.BuildReport([], [], null, null, histogram: false);
        Assert.Null(empty.LongestPath);
        Assert.DoesNotContain("longest_in", empty.ToHumanBlock(color: false, verbose: false));
    }

    [Fact]
    public void Aggregate_TextMetrics_Int64Boundary_DoesNotWrap()
    {
        var exact = new List<FileStat>
        {
            Stat("a.txt", new TextMetrics(long.MaxValue - 5, 10, 20)),
            Stat("b.txt", new TextMetrics(5, long.MaxValue - 10, long.MaxValue - 20)),
        };
        LineReport report = CommandRuntime.BuildReport(
            exact, [], longerThan: null, hits: null, histogram: false, textMetrics: true);
        Assert.Equal(long.MaxValue, report.Metrics!.Bytes);
        Assert.Equal(long.MaxValue, report.Metrics.Scalars);
        Assert.Equal(long.MaxValue, report.Metrics.Words);
        Assert.Equal(2, report.Files);
        Assert.Equal(0, report.Lines);
        Assert.Contains("bytes      9223372036854775807\n", report.ToHumanBlock(color: false, verbose: false));
        Assert.Equal("0 0 0 0 9223372036854775807 9223372036854775807 9223372036854775807", report.ToQuietLine());

        using JsonDocument doc = JsonDocument.Parse(JsonOut.Envelope(report));
        JsonElement metrics = doc.RootElement.GetProperty("result").GetProperty("metrics");
        Assert.Equal(long.MaxValue, metrics.GetProperty("bytes").GetInt64());
        Assert.Equal(long.MaxValue, metrics.GetProperty("scalars").GetInt64());
        Assert.Equal(long.MaxValue, metrics.GetProperty("words").GetInt64());

        AssertOverflow(new TextMetrics(long.MaxValue, 0, 0), new TextMetrics(1, 0, 0));
        AssertOverflow(new TextMetrics(0, long.MaxValue, 0), new TextMetrics(0, 1, 0));
        AssertOverflow(new TextMetrics(0, 0, long.MaxValue), new TextMetrics(0, 0, 1));
    }

    private static FileStat Stat(string path, TextMetrics metrics)
        => new(path, Lines: 0, Empty: 0, Nonempty: 0, Longest: 0, Metrics: metrics);

    private static void AssertOverflow(TextMetrics left, TextMetrics right)
    {
        var items = new List<FileStat> { Stat("a.txt", left), Stat("b.txt", right) };
        LinexException ex = Assert.Throws<LinexException>(() =>
            CommandRuntime.BuildReport(items, [], longerThan: null, hits: null, histogram: false, textMetrics: true));
        Assert.Equal("metrics_overflow", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
    }
}
