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
                    string[] a = trim ? TestLines.TrimEnds(left) : left;
                    string[] b = trim ? TestLines.TrimEnds(right) : right;
                    if (collapse) { a = TestLines.CollapseSpace(a); b = TestLines.CollapseSpace(b); }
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

    [Fact]
    public void SparseGaps_KeepEveryBoundaryInEitherOrientation()
    {
        string[] a = ["L", "a", "b", "L", "L", "c", "L", "d"];
        string[] b = ["A", "X", "b", "X", "C", "d", "Y", "Y", "Z"];
        foreach (var comparison in new[] { StringComparison.Ordinal, StringComparison.OrdinalIgnoreCase })
        {
            AssertLegacy(a, b, comparison);
            AssertLegacy(b, a, comparison);
            AssertLegacy(a, ["b", "a", "c", "d"], comparison);
            AssertLegacy(a, ["a", "a", "d"], comparison);
            AssertLegacy(a, ["L", "d"], comparison);
        }
        foreach (int n in new[] { 63, 64, 65 })
        {
            string[] common = Enumerable.Range(0, n).Select(i => i.ToString()).ToArray();
            AssertLegacy(["left", .. common], [.. common, "right"]);
        }
    }

    [Fact]
    public void SparseAndLocalEdits_ScaleAndKeepExactHunks()
    {
        const int n = 50000;
        string[] a = Enumerable.Range(0, n).Select(i => $"L{i}").ToArray();
        string[] b = Enumerable.Range(0, n).Select(i => $"R{i}").ToArray();
        b[n / 2] = a[n / 2];
        var timer = Stopwatch.StartNew();
        long before = GC.GetAllocatedBytesForCurrentThread();
        LineDiff sparse = LineDiffer.Compare(a, b);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        output.WriteLine($"稀疏共同 50000行/侧，分配={allocated}字节，耗时={timer.ElapsedMilliseconds}ms");
        Assert.Equal(new[] { new DiffHunk(HunkKind.Change, 1, 25000, 1, 25000),
            new DiffHunk(HunkKind.Change, 25002, 24999, 25002, 24999) }, sparse.Hunks);
        Assert.True(allocated < 8 * 1024 * 1024);
        b = a.ToArray();
        b[n / 2] = "局部改动";
        timer.Restart();
        before = GC.GetAllocatedBytesForCurrentThread();
        LineDiff local = LineDiffer.Compare(a, b);
        allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        output.WriteLine($"局部修改 50000行/侧，分配={allocated}字节，耗时={timer.ElapsedMilliseconds}ms");
        Assert.Equal(new DiffHunk(HunkKind.Change, 25001, 1, 25001, 1), Assert.Single(local.Hunks));
    }

    [Fact]
    public void OrderedIndex_AccountsForSlotsAndScratchBeforeAllocating()
    {
        string[] left = Enumerable.Range(0, 100).Select(i => "L" + i).ToArray();
        string[] right = Enumerable.Range(0, 100).Select(i => "R" + i).ToArray();
        const int indexBytes = 201 * sizeof(int) + 16 * 5 * sizeof(int) + 256;
        var exact = LineDiffer.Compare(left, right, workspaceBudget: indexBytes);
        Assert.Equal(new DiffHunk(HunkKind.Change, 1, 100, 1, 100), Assert.Single(exact.Hunks));
        var error = Assert.Throws<DifflineException>(() => LineDiffer.Compare(left, right, workspaceBudget: indexBytes - 1));
        Assert.Equal("resource_limit", error.Code);
        Assert.Contains("2404 bytes", error.Message);
        Assert.Contains($"budget is {indexBytes - 1} bytes", error.Message);
    }

    [Fact]
    public void OrderedMatches_CountLargeResultsBeforeAllocatingAndPreserveEveryGap()
    {
        const int count = 20_000;
        string[] left = Enumerable.Range(0, count).Select(i => "L" + i).ToArray();
        string[] right = left.Select((line, i) => i % 2 == 0 ? "R" + i : line).ToArray();
        // 索引能放下，完整 Myers 首轮不能放下，禁止对这组唯一且按序的公共行给近似结果。
        const int workspace = 200_000;
        const int resultBytes = count / 2 * 512;
        var diff = LineDiffer.Compare(left, right, workspaceBudget: workspace, storage: new ComparisonStorage(resultBytes));
        Assert.Equal(count / 2, diff.Hunks.Length);
        for (int i = 0; i < diff.Hunks.Length; i++)
            Assert.Equal(new DiffHunk(HunkKind.Change, 2 * i + 1, 1, 2 * i + 1, 1), diff.Hunks[i]);
        var error = Assert.Throws<DifflineException>(() => LineDiffer.Compare(left, right,
            workspaceBudget: workspace, storage: new ComparisonStorage(resultBytes - 1)));
        Assert.Equal("resource_limit", error.Code);
        Assert.Contains($"{resultBytes} bytes", error.Message);
        using var signal = new CancellationTokenSource();
        var stop = new CountedRows(right, count + 100, signal);
        Assert.Throws<OperationCanceledException>(() => LineDiffer.Compare(left, stop,
            cancellationToken: signal.Token, workspaceBudget: workspace));
        Assert.InRange(stop.Reads, count + 100, count + 100 + 1024);
    }

    [Fact]
    public void LateDuplicateOrCrossing_DiscardsTentativeOrderedGaps()
    {
        string[] left = Enumerable.Range(0, 180).Select(i => "L" + i).ToArray();
        string[] right = left.Select((line, i) => i % 2 == 0 ? "R" + i : line).ToArray();
        AssertLegacy(left, [.. right, "l177"], StringComparison.OrdinalIgnoreCase);
        AssertLegacy([.. right, "L177"], left);
        (right[173], right[179]) = (right[179], right[173]);
        AssertLegacy(left, right);
        AssertLegacy(right, left);
    }

    [Fact]
    public void ReplayBounds_KeepLegacyHunksForSkewedAndCrossingInputs()
    {
        foreach (int n in new[] { 31, 32, 33, 63, 64, 65, 127, 128, 129, 255, 256, 257 })
        {
            string[] left = Enumerable.Range(0, n).Select(i => "L" + i).ToArray();
            string[] right = Enumerable.Range(0, n).Select(i => "R" + i).ToArray();
            right[1] = left[^2];
            right[^2] = left[1];
            AssertLegacy(left, right);
            AssertLegacy(right, left);
            AssertLegacy(left, [.. left[(n / 2)..], .. left[..(n / 2)]]);
            left[n / 2] = left[0];
            AssertLegacy(left, ["X", "L0"]);
            AssertLegacy(["X", "L0"], left);
            AssertLegacy(left, ["L0", "L0", "L0", "Z"]);
            AssertLegacy(["l0", "Y", "L0"], left, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("重复行")]
    [InlineData("交叉公共行")]
    [InlineData("移动半篇")]
    public void DifficultInputs_PreserveHunksAndBoundReplayWork(string label)
    {
        const int n = 2000;
        string[] left = Enumerable.Range(0, n).Select(i => $"L{i}").ToArray();
        string[] right = Enumerable.Range(0, n).Select(i => $"R{i}").ToArray();
        DiffHunk[] expected;
        switch (label)
        {
            case "重复行":
                left[667] = left[1333] = right[667] = right[1333] = "COMMON";
                right[1000] = left[1000];
                expected = [new(HunkKind.Change, 1, 667, 1, 667),
                            new(HunkKind.Change, 669, 332, 669, 332),
                            new(HunkKind.Change, 1002, 332, 1002, 332),
                            new(HunkKind.Change, 1335, 666, 1335, 666)];
                break;
            case "交叉公共行":
                right[500] = left[1500];
                right[1500] = left[500];
                expected = [new(HunkKind.Change, 1, 1500, 1, 500),
                            new(HunkKind.Change, 1502, 499, 502, 1499)];
                break;
            default:
                right = [.. left[1000..], .. left[..1000]];
                expected = [new(HunkKind.Delete, 1, 1000, 1, 0), new(HunkKind.Add, 2001, 0, 1001, 1000)];
                break;
        }

        var counted = new CountedRows(left);
        var watch = Stopwatch.StartNew();
        long start = GC.GetAllocatedBytesForCurrentThread();
        var result = LineDiffer.Compare(counted, right);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        output.WriteLine($"{label}，每侧{n}行，左行读取{counted.Reads}次，分配{allocated}字节，耗时{watch.ElapsedMilliseconds}毫秒");
        Assert.Equal(expected, result.Hunks);
        // 固定输入检查索引读取次数，避免依赖机器负载。
        Assert.True(counted.Reads < 4L * n * n, $"{label} 左行读取{counted.Reads}次");
        Assert.True(allocated < 8 * 1024 * 1024);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cancellation_DuringReplayStopsWithinOneRound(bool moved)
    {
        const int n = 256;
        string[] left = Enumerable.Range(0, n).Select(i => $"L{i}").ToArray();
        string[] right = moved ? [.. left[128..], .. left[..128]]
                               : Enumerable.Range(0, n).Select(i => $"R{i}").ToArray();
        if (!moved)
        {
            right[64] = left[192];
            right[192] = left[64];
        }

        // 按样本编辑距离计算前向对角线数上限，再为索引与相等扫描留余量。
        // 对这两个固定样本，在确认已进入重放时取消，避免依赖调度计时。
        long trigger = (moved ? n * (n + 1) / 2 : n * n) + 4 * n;
        using var cancel = new CancellationTokenSource();
        var rows = new CountedRows(left, trigger, cancel);
        Assert.Throws<OperationCanceledException>(() => LineDiffer.Compare(rows, right, cancellationToken: cancel.Token));
        Assert.InRange(rows.Reads - trigger, 0, n + 64);
    }

    private sealed class CountedRows(string[] rows, long trigger = long.MaxValue, CancellationTokenSource? cancel = null)
        : IReadOnlyList<string>
    {
        public int Count => rows.Length;
        public long Reads { get; private set; }
        public string this[int index]
        {
            get
            {
                if (++Reads == trigger) cancel?.Cancel();
                return rows[index];
            }
        }
        public IEnumerator<string> GetEnumerator() => ((IEnumerable<string>)rows).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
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
