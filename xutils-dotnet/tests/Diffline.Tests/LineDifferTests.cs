using System.Diagnostics;
using Diffline;

namespace Diffline.Tests;

/// <summary>核心纯函数：Myers 摘要、增删改块、首处变更行号（与 I/O 分离）。</summary>
public class LineDifferTests
{
    [Fact]
    public void Identical_IsEmptySummary()
    {
        LineDiff d = LineDiffer.Compare(["a", "b"], ["a", "b"]);
        Assert.True(d.Identical);
        Assert.Equal(0, d.Added);
        Assert.Equal(0, d.Deleted);
        Assert.Equal(0, d.Changed);
        Assert.Null(d.FirstLine);
        Assert.Empty(d.Hunks);
    }

    [Fact]
    public void EmptyBoth_AreIdentical()
    {
        LineDiff d = LineDiffer.Compare([], []);
        Assert.True(d.Identical);
        Assert.Empty(d.Hunks);
    }

    [Fact]
    public void SingleLineReplace_IsOneChange()
    {
        LineDiff d = LineDiffer.Compare(["old"], ["new"]);
        Assert.False(d.Identical);
        Assert.Equal(0, d.Added);
        Assert.Equal(0, d.Deleted);
        Assert.Equal(1, d.Changed);
        Assert.Equal(1, d.FirstLine);
        Assert.Equal(HunkKind.Change, d.Hunks[0].Kind);
        Assert.Equal(1, d.Hunks[0].LeftCount);
        Assert.Equal(1, d.Hunks[0].RightCount);
    }

    [Fact]
    public void InsertAtEnd_IsOneAddHunk()
    {
        LineDiff d = LineDiffer.Compare(["a", "b"], ["a", "b", "c"]);
        Assert.Equal(1, d.Added);
        Assert.Equal(0, d.Deleted);
        Assert.Equal(0, d.Changed);
        Assert.Equal(HunkKind.Add, d.Hunks[0].Kind);
        Assert.Equal(3, d.Hunks[0].LeftStart);
        Assert.Equal(0, d.Hunks[0].LeftCount);
        Assert.Equal(3, d.Hunks[0].RightStart);
        Assert.Equal(1, d.Hunks[0].RightCount);
    }

    [Fact]
    public void InsertAtStart_DoesNotMarkWholeFileChanged()
    {
        LineDiff d = LineDiffer.Compare(["a", "b", "c"], ["x", "a", "b", "c"]);
        Assert.Equal(1, d.Added);
        Assert.Equal(0, d.Deleted);
        Assert.Equal(0, d.Changed);
        Assert.Equal(1, d.FirstLine);
        Assert.Equal(HunkKind.Add, d.Hunks[0].Kind);
        Assert.Equal(0, d.Hunks[0].LeftCount);
        Assert.Equal(1, d.Hunks[0].RightCount);
    }

    [Fact]
    public void DeleteInMiddle_IsOneDeleteHunk()
    {
        LineDiff d = LineDiffer.Compare(["a", "b", "c"], ["a", "c"]);
        Assert.Equal(0, d.Added);
        Assert.Equal(1, d.Deleted);
        Assert.Equal(0, d.Changed);
        Assert.Equal(2, d.FirstLine);
        Assert.Equal(HunkKind.Delete, d.Hunks[0].Kind);
        Assert.Equal(1, d.Hunks[0].LeftCount);
        Assert.Equal(0, d.Hunks[0].RightCount);
    }

    [Fact]
    public void TwoSeparatedChanges_AreTwoHunks()
    {
        LineDiff d = LineDiffer.Compare(["a", "b", "c", "d"], ["a", "x", "c", "y"]);
        Assert.Equal(2, d.Changed);
        Assert.Equal(0, d.Added);
        Assert.Equal(0, d.Deleted);
        Assert.Equal(2, d.FirstLine);
        Assert.Equal(HunkKind.Change, d.Hunks[0].Kind);
        Assert.Equal(HunkKind.Change, d.Hunks[1].Kind);
        Assert.Equal(4, d.Hunks[1].LeftStart);
    }

    [Fact]
    public void EmptyVsOneLine_IsOneAdd()
    {
        LineDiff d = LineDiffer.Compare([], ["hello"]);
        Assert.Equal(1, d.Added);
        Assert.Equal(1, d.FirstLine);
        Assert.Equal(0, d.Hunks[0].LeftCount);
        Assert.Equal(1, d.Hunks[0].RightCount);
    }

    [Fact]
    public void OneLineVsEmpty_IsOneDelete()
    {
        LineDiff d = LineDiffer.Compare(["hello"], []);
        Assert.Equal(1, d.Deleted);
        Assert.Equal(1, d.FirstLine);
    }

    [Fact]
    public void AdjacentDeleteAndInsert_IsOneChange()
    {
        LineDiff d = LineDiffer.Compare(["a", "old", "c"], ["a", "new1", "new2", "c"]);
        Assert.Equal(1, d.Changed);
        Assert.Equal(0, d.Added);
        Assert.Equal(0, d.Deleted);
        Assert.Equal(2, d.FirstLine);
        Assert.Equal(1, d.Hunks[0].LeftCount);
        Assert.Equal(2, d.Hunks[0].RightCount);
    }

    [Fact]
    public void ChineseLines_UseOrdinal()
    {
        LineDiff same = LineDiffer.Compare(["你好"], ["你好"]);
        Assert.True(same.Identical);
        LineDiff diff = LineDiffer.Compare(["你好"], ["你好吗"]);
        Assert.False(diff.Identical);
        Assert.Equal(1, diff.Changed);
    }

    [Fact]
    public void CaseSensitive_Ordinal()
    {
        LineDiff d = LineDiffer.Compare(["Hello"], ["hello"]);
        Assert.False(d.Identical);
        Assert.Equal(1, d.Changed);
    }

    [Fact]
    public void IgnoreCase_OrdinalIgnoreCase()
    {
        LineDiff d = LineDiffer.Compare(["Hello"], ["hello"], StringComparison.OrdinalIgnoreCase);
        Assert.True(d.Identical);
        Assert.Empty(d.Hunks);
    }

    [Fact]
    public void TrimEndsThenCompare_IgnoresEndSpaceButNotCase()
    {
        LineDiff same = LineDiffer.Compare(
            LineSplitter.TrimEnds(["  Foo\t"]),
            LineSplitter.TrimEnds(["Foo"]));
        Assert.True(same.Identical);

        LineDiff different = LineDiffer.Compare(
            LineSplitter.TrimEnds([" Foo "]),
            LineSplitter.TrimEnds([" foo "]));
        Assert.False(different.Identical);
    }

    [Fact]
    public void TrimEndsThenIgnoreCase_MakesIdentical()
    {
        LineDiff d = LineDiffer.Compare(
            LineSplitter.TrimEnds([" Foo "]),
            LineSplitter.TrimEnds([" foo "]),
            StringComparison.OrdinalIgnoreCase);
        Assert.True(d.Identical);
    }

    [Fact]
    public void CollapseSpaceThenCompare_FoldsInternalRuns()
    {
        LineDiff d = LineDiffer.Compare(
            LineSplitter.CollapseSpace(["foo  bar"]),
            LineSplitter.CollapseSpace(["foo bar"]));
        Assert.True(d.Identical);
    }

    [Fact]
    public void TrimThenCollapseThenIgnoreCase_MakesIdentical()
    {
        LineDiff d = LineDiffer.Compare(
            LineSplitter.CollapseSpace(LineSplitter.TrimEnds([" Foo  Bar "])),
            LineSplitter.CollapseSpace(LineSplitter.TrimEnds(["foo bar"])),
            StringComparison.OrdinalIgnoreCase);
        Assert.True(d.Identical);
    }

    [Fact]
    public void DuplicateLines_AreDeleteThenAdd_NotOneChange()
    {
        LineDiff d = LineDiffer.Compare(["a", "a", "b"], ["a", "b", "b"]);
        Assert.False(d.Identical);
        Assert.Equal(1, d.Added);
        Assert.Equal(1, d.Deleted);
        Assert.Equal(0, d.Changed);
        Assert.Equal(2, d.FirstLine);
        Assert.Equal(2, d.Hunks.Length);
        AssertHunk(d.Hunks[0], HunkKind.Delete, 2, 1, 2, 0);
        AssertHunk(d.Hunks[1], HunkKind.Add, 4, 0, 3, 1);
    }

    [Fact]
    public void RepeatedEqualLines_StayIdentical()
    {
        LineDiff d = LineDiffer.Compare(["a", "a"], ["a", "a"]);
        Assert.True(d.Identical);
        Assert.Null(d.FirstLine);
        Assert.Empty(d.Hunks);
    }

    [Fact]
    public void HeadInsertAndTailDelete_AreTwoBlocks()
    {
        LineDiff d = LineDiffer.Compare(["a", "b", "c"], ["Z", "a", "b"]);
        Assert.Equal(1, d.Added);
        Assert.Equal(1, d.Deleted);
        Assert.Equal(0, d.Changed);
        Assert.Equal(1, d.FirstLine);
        Assert.Equal(2, d.Hunks.Length);
        AssertHunk(d.Hunks[0], HunkKind.Add, 1, 0, 1, 1);
        AssertHunk(d.Hunks[1], HunkKind.Delete, 3, 1, 4, 0);
    }

    [Fact]
    public void ConsecutiveReplacement_IsOneChangeBlock()
    {
        LineDiff d = LineDiffer.Compare(["a", "b", "c", "d"], ["a", "X", "Y", "d"]);
        Assert.Equal(0, d.Added);
        Assert.Equal(0, d.Deleted);
        Assert.Equal(1, d.Changed);
        Assert.Equal(2, d.FirstLine);
        Assert.Single(d.Hunks);
        AssertHunk(d.Hunks[0], HunkKind.Change, 2, 2, 2, 2);
    }

    [Fact]
    public void OneSidedEmpty_IsSingleBlock_NotPerLine()
    {
        LineDiff added = LineDiffer.Compare([], ["a", "b", "c"]);
        Assert.Equal(1, added.Added);
        Assert.Equal(0, added.Deleted);
        Assert.Equal(0, added.Changed);
        Assert.Equal(1, added.FirstLine);
        AssertHunk(added.Hunks[0], HunkKind.Add, 1, 0, 1, 3);

        LineDiff deleted = LineDiffer.Compare(["a", "b"], []);
        Assert.Equal(0, deleted.Added);
        Assert.Equal(1, deleted.Deleted);
        Assert.Equal(0, deleted.Changed);
        Assert.Equal(1, deleted.FirstLine);
        AssertHunk(deleted.Hunks[0], HunkKind.Delete, 1, 2, 1, 0);
    }

    [Fact]
    public void NoCommonLines_IsOneChange_NotLineCount()
    {
        LineDiff d = LineDiffer.Compare(["a", "b", "c"], ["x", "y"]);
        Assert.Equal(0, d.Added);
        Assert.Equal(0, d.Deleted);
        Assert.Equal(1, d.Changed);
        Assert.Equal(1, d.FirstLine);
        AssertHunk(d.Hunks[0], HunkKind.Change, 1, 3, 1, 2);
    }

    /// <summary>
    /// 2048 行单侧为空。修复前 Myers 为每一轮复制整幅 V，分配约数十 MB。
    /// 期望只覆盖这一上限，不把更大输入说成已经解决。
    /// </summary>
    [Fact]
    public void OneSidedEmpty_BoundedFixture_StaysWithinAllocationBudget()
    {
        const int lines = 2048;
        var filled = new string[lines];
        Array.Fill(filled, "a");

        (LineDiff added, long addedBytes, long addedMs) = Measure(() => LineDiffer.Compare([], filled));
        Assert.Equal(1, added.Added);
        Assert.Equal(0, added.Deleted);
        Assert.Equal(0, added.Changed);
        Assert.Equal(1, added.FirstLine);
        AssertHunk(added.Hunks[0], HunkKind.Add, 1, 0, 1, lines);
        Assert.True(addedBytes < 2_000_000, $"单侧空增块分配了 {addedBytes} 字节");
        Assert.True(addedMs < 1_000, $"单侧空增块用了 {addedMs} ms");

        (LineDiff deleted, long deletedBytes, long deletedMs) = Measure(() => LineDiffer.Compare(filled, []));
        Assert.Equal(1, deleted.Deleted);
        Assert.Equal(0, deleted.Added);
        Assert.Equal(0, deleted.Changed);
        AssertHunk(deleted.Hunks[0], HunkKind.Delete, 1, lines, 1, 0);
        Assert.True(deletedBytes < 2_000_000, $"单侧空删块分配了 {deletedBytes} 字节");
        Assert.True(deletedMs < 1_000, $"单侧空删块用了 {deletedMs} ms");
    }

    /// <summary>
    /// 两侧各 120 行且没有公共行：仍走 Myers。夹具只锁这一规模的时间和分配。
    /// 编辑距离接近 n+m 时整幅 V 快照仍是平方内存，本测试不把更大输入标成已解决。
    /// </summary>
    [Fact]
    public void LongDisjointDiff_BoundedFixture_StaysWithinBudget()
    {
        const int lines = 120;
        var left = new string[lines];
        var right = new string[lines];
        for (int i = 0; i < lines; i++)
        {
            left[i] = "L" + i.ToString();
            right[i] = "R" + i.ToString();
        }

        (LineDiff diff, long bytes, long ms) = Measure(() => LineDiffer.Compare(left, right));
        Assert.Equal(0, diff.Added);
        Assert.Equal(0, diff.Deleted);
        Assert.Equal(1, diff.Changed);
        Assert.Equal(1, diff.FirstLine);
        AssertHunk(diff.Hunks[0], HunkKind.Change, 1, lines, 1, lines);
        Assert.True(bytes < 16_000_000, $"无公共行差异分配了 {bytes} 字节");
        Assert.True(ms < 1_500, $"无公共行差异用了 {ms} ms");
    }

    [Fact]
    public void LongIdentical_DoesNotPayQuadraticTrace()
    {
        const int lines = 2048;
        var rows = new string[lines];
        Array.Fill(rows, "same");
        (LineDiff diff, long bytes, long ms) = Measure(() => LineDiffer.Compare(rows, rows));
        Assert.True(diff.Identical);
        Assert.Null(diff.FirstLine);
        Assert.Empty(diff.Hunks);
        Assert.True(bytes < 2_000_000, $"相同长文件分配了 {bytes} 字节");
        Assert.True(ms < 1_000, $"相同长文件用了 {ms} ms");
    }

    private static void AssertHunk(
        DiffHunk hunk, HunkKind kind, int leftStart, int leftCount, int rightStart, int rightCount)
    {
        Assert.Equal(kind, hunk.Kind);
        Assert.Equal(leftStart, hunk.LeftStart);
        Assert.Equal(leftCount, hunk.LeftCount);
        Assert.Equal(rightStart, hunk.RightStart);
        Assert.Equal(rightCount, hunk.RightCount);
    }

    private static (LineDiff Diff, long Bytes, long Milliseconds) Measure(Func<LineDiff> compare)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        LineDiff diff = compare();
        watch.Stop();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        return (diff, bytes, watch.ElapsedMilliseconds);
    }
}
