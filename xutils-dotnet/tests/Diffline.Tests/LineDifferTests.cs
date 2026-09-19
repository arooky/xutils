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
}
