using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace Diffline.Tests;

public class ResourceTests(ITestOutputHelper output)
{
    [Fact]
    public void ExhaustiveBinaryRows_PreserveEveryLegacyHunk()
    {
        var rows = new List<string[]>();
        for (int length = 0; length <= 6; length++)
            for (int bits = 0; bits < (1 << length); bits++)
                rows.Add(Enumerable.Range(0, length).Select(i => (bits & (1 << i)) == 0 ? "a" : "b").ToArray());
        foreach (string[] left in rows)
            foreach (string[] right in rows) AssertLegacy(left, right);
        output.WriteLine($"旧算法完整hunk穷举差分：{rows.Count * rows.Count} 对");
    }

    [Fact]
    public void RandomRepeatedRows_PreserveLegacyTieBreakAndCaseRules()
    {
        var random = new Random(20261123);
        string[] alphabet = ["a", "A", "b", "中", "", " "];
        for (int sample = 0; sample < 2000; sample++)
        {
            string[] left = Enumerable.Range(0, random.Next(97)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray();
            string[] right = Enumerable.Range(0, random.Next(97)).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray();
            AssertLegacy(left, right, sample % 2 == 0 ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData(2000, "相同", 0)]
    [InlineData(2000, "少差异", 1)]
    [InlineData(2000, "高差异", 2)]
    [InlineData(8000, "相同", 0)]
    [InlineData(8000, "少差异", 1)]
    [InlineData(4000, "高差异", 2)]
    [InlineData(2000, "少量共同高差异", 3)]
    [InlineData(4000, "少量共同高差异", 3)]
    public void Scale_UsesBoundedWorkspace(int count, string label, int kind)
    {
        string[] left = Enumerable.Range(0, count).Select(i => $"L{i}").ToArray();
        string[] right = left.ToArray();
        if (kind == 1) right[count / 2] = "change";
        if (kind == 2) right = Enumerable.Range(0, count).Select(i => $"R{i}").ToArray();
        if (kind == 3)
        {
            right = Enumerable.Range(0, count).Select(i => $"R{i}").ToArray();
            right[^1] = left[^1];
        }
        long start = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        LineDiff diff = LineDiffer.Compare(left, right);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        output.WriteLine($"{label} {count}行/侧，分配={allocated}字节，耗时={watch.ElapsedMilliseconds}ms");
        Assert.Equal(kind == 0, diff.Identical);
        if (kind != 0) Assert.Equal(1, diff.Changed);
        if (kind == 2) Assert.Equal(count, Assert.Single(diff.Hunks).LeftCount);
        Assert.True(allocated < 8 * 1024 * 1024, $"分配{allocated}字节超过8MiB");
    }

    [Fact]
    public void WorkspaceLimit_IsBasedOnActualDistanceAndHasClearFailure()
    {
        string[] left = Enumerable.Repeat("left", 100).ToArray();
        string[] right = Enumerable.Repeat("right", 100).ToArray();
        // 留一条共同末行，强制验证精确重放预算而非无交集快速路径。
        right[^1] = "left";
        // 同尺寸的相同输入只需初始一幅前沿，不能按最坏编辑距离拒绝。
        Assert.True(LineDiffer.Compare(left, left, workspaceBudget: 3000).Identical);
        DifflineException error = Assert.Throws<DifflineException>(() => LineDiffer.Compare(left, right, workspaceBudget: 3000));
        Assert.Equal("resource_limit", error.Code);
        Assert.Equal(1, error.ExitCode);
        Assert.Contains("budget is 3000 bytes", error.Message);
        Assert.False(LineDiffer.Compare(left, right, workspaceBudget: 20_000).Identical);
        Assert.Throws<DifflineException>(() => LineDiffer.Compare(left, right, workspaceBudget: 1));
        // 100+100行、D=198，需要9幅宽401的int数组和最多200个Op：15236字节。
        Assert.False(LineDiffer.Compare(left, right, workspaceBudget: 15_236).Identical);
        Assert.Throws<DifflineException>(() => LineDiffer.Compare(left, right, workspaceBudget: 15_235));
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<DifflineException>(() => LineDiffer.Compare(left, right, workspaceBudget: 1));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 16_384, "初始预算拒绝前不得分配大工作区");
    }

    [Fact]
    public void PreprocessingCombinations_PreserveLegacyHunksWithBlankRows()
    {
        string[] left = ["  A\t B ", "", " ", "中", "a", "A", "\t"];
        string[] right = ["a b", " ", "", "中", "A", "a", ""];
        foreach (bool trim in new[] { false, true })
            foreach (bool collapse in new[] { false, true })
                foreach (bool ignoreCase in new[] { false, true })
                {
                    string[] a = trim ? LineSplitter.TrimEnds(left) : left;
                    string[] b = trim ? LineSplitter.TrimEnds(right) : right;
                    if (collapse) { a = LineSplitter.CollapseSpace(a); b = LineSplitter.CollapseSpace(b); }
                    AssertLegacy(a, b, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
                }
    }

    [Fact]
    public void Cancellation_StopsHighDifferenceSearchPromptly()
    {
        string[] left = Enumerable.Repeat("left", 20000).ToArray();
        string[] right = Enumerable.Repeat("right", 20000).ToArray();
        right[^1] = "left";
        using var cancellation = new CancellationTokenSource();
        cancellation.CancelAfter(25);
        var watch = Stopwatch.StartNew();
        Assert.Throws<OperationCanceledException>(() => LineDiffer.Compare(left, right, cancellationToken: cancellation.Token));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"取消用了{watch.Elapsed}");
        Assert.Throws<OperationCanceledException>(() => LineDiffer.Compare([], [], cancellationToken: cancellation.Token));
    }

    private static void AssertLegacy(string[] left, string[] right, StringComparison comparison = StringComparison.Ordinal)
    {
        LegacyLineDiff expected = LegacyLineDiffer.Compare(left, right, comparison);
        LineDiff actual = LineDiffer.Compare(left, right, comparison);
        Assert.Equal(expected.Identical, actual.Identical);
        Assert.Equal(expected.Added, actual.Added);
        Assert.Equal(expected.Deleted, actual.Deleted);
        Assert.Equal(expected.Changed, actual.Changed);
        Assert.Equal(expected.FirstLine, actual.FirstLine);
        Assert.Equal(expected.Hunks.Select(h => ((int)h.Kind, h.LeftStart, h.LeftCount, h.RightStart, h.RightCount)),
            actual.Hunks.Select(h => ((int)h.Kind, h.LeftStart, h.LeftCount, h.RightStart, h.RightCount)));
    }
}
