using System.Text.Json;
using Xunit.Abstractions;

namespace Diffline.Tests;

public sealed class OutputBufferTests(ITestOutputHelper log)
{
    [Fact]
    public void ManyHunks_StageUtf8OnceAndKeepEveryPosition()
    {
        var report = ManyChanges();
        using var output = new StringWriter();
        JsonOut.WriteEnvelope(output, report, default);
        using var json = JsonDocument.Parse(output.ToString());
        var root = json.RootElement;
        Assert.Equal("different", root.GetProperty("error").GetProperty("code").GetString());
        var result = root.GetProperty("result");
        Assert.Equal(report.Left, result.GetProperty("left").GetString());
        Assert.Equal(report.Right, result.GetProperty("right").GetString());
        var hunks = result.GetProperty("hunks");
        Assert.Equal(report.Hunks.Length, hunks.GetArrayLength());
        int index = 0;
        foreach (var hunk in hunks.EnumerateArray())
        {
            Assert.Equal("change", hunk.GetProperty("kind").GetString());
            Assert.Equal(++index * 2, hunk.GetProperty("left_start").GetInt32());
            Assert.Equal(index * 2, hunk.GetProperty("right_start").GetInt32());
            Assert.Equal(1, hunk.GetProperty("left_count").GetInt32());
            Assert.Equal(1, hunk.GetProperty("right_count").GetInt32());
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        JsonOut.WriteEnvelope(TextWriter.Null, report, default);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        int chars = output.GetStringBuilder().Length;
        log.WriteLine($"JSON {chars} 个代码单元，预热后暂存并写至空设备共分配 {allocated} 字节。");
        Assert.True(allocated < 2L * chars, $"分配了 {allocated} 字节，超过整份 UTF-16 副本");
    }

    [Fact]
    public void Cancellation_BeforeWritingEmitsNothingAndAfterWritingKeepsOneWholeObject()
    {
        var report = ManyChanges();
        using var signal = new CancellationTokenSource();
        using var output = new CancelOnWrite(signal);
        JsonOut.WriteEnvelope(output, report, signal.Token);
        Assert.True(signal.IsCancellationRequested);
        using var json = JsonDocument.Parse(output.ToString());
        Assert.Equal(report.Hunks.Length, json.RootElement.GetProperty("result").GetProperty("hunks").GetArrayLength());
        using var empty = new StringWriter();
        Assert.Throws<OperationCanceledException>(() => JsonOut.WriteEnvelope(empty, report, signal.Token));
        Assert.Empty(empty.ToString());
        Assert.Throws<OperationCanceledException>(() => report.ToHumanBlock(false, true, signal.Token));
    }

    private static DiffReport ManyChanges()
    {
        var hunks = Enumerable.Range(1, 16_384).Select(i => new DiffHunk(HunkKind.Change, i * 2, 1, i * 2, 1)).ToArray();
        return new DiffReport(new string('中', 4093) + "😀.txt", "新\n文本.txt", false, 0, 0, hunks.Length, 2, hunks);
    }

    private sealed class CancelOnWrite(CancellationTokenSource signal) : StringWriter
    {
        public override void Write(ReadOnlySpan<char> buffer)
        {
            signal.Cancel();
            base.Write(buffer);
        }
    }
}
