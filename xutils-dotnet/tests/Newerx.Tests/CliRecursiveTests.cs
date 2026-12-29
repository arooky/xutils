using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
using Newerx;

namespace Newerx.Tests;

/// <summary>
/// --recursive 命令级测试。文件系统时间与链接、权限都是 I/O，只用自建临时目录。
/// </summary>
public partial class CliTests
{
    private const int DeepTreeLevels = 200;

    [Fact]
    public void Recursive_DiscardedFullPathsCanBeCollectedBeforeScanEnds()
    {
        using var tmp = new TempDir();
        DateTime old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 32; i++)
            SetUtc(tmp.Write($"文件-{i}.txt"), old);
        SetUtc(tmp.Root, old.AddDays(1));

        // 名称列表仍在当前栈帧中，但根更新，扫描无需保留首项的完整路径。
        lock (TreeMtime.ScanGate)
        {
            int count = 0;
            WeakReference<string>? first = null;
            TreeMtime.BeforeReadEntry = path =>
            {
                if (++count == 1) first = new(path);
                if (count != 32) return;
                GC.Collect();
                Assert.False(first!.TryGetTarget(out _));
            };
            try
            {
                Assert.Equal(tmp.Root, TreeMtime.ReadEffective(tmp.Root).EvidencePath);
                Assert.Equal(32, count);
            }
            finally { TreeMtime.BeforeReadEntry = null; }
        }
    }

    [Fact]
    public void Recursive_OlderParentStillScanned_ToleranceOnlyAppliesBetweenTrees()
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, "左 侧");
        string right = Directory.CreateDirectory(Path.Combine(tmp.Root, "右侧")).FullName;
        string winner = tmp.Write("左 侧/子/证据😀");
        string earlier = tmp.Write("左 侧/A");
        DateTime time = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(winner, time.AddSeconds(4));
        SetUtc(earlier, time.AddSeconds(2));
        SetUtc(Path.GetDirectoryName(winner)!, time.AddDays(-1));
        SetUtc(left, time);
        SetUtc(right, time.AddSeconds(2));

        DateTime latest = File.GetLastWriteTimeUtc(winner);
        DateTime other = Directory.GetLastWriteTimeUtc(right);
        Assert.Equal(TimeSpan.FromSeconds(2), latest - other);
        foreach (bool reverse in new[] { false, true })
        {
            foreach (int ms in new[] { 1999, 2000, 2001 })
            {
                CliResult r = Run("--json", "--recursive", "--tolerance", $"{ms}ms",
                    reverse ? right : left, reverse ? left : right);
                Assert.Equal(ms < 2000 && !reverse ? ExitCodes.Ok : ExitCodes.ResultNo, r.Exit);
                Assert.Empty(r.StdErr);
                JsonElement result = Envelope(r.StdOut).GetProperty("result");
                Assert.Equal(ms >= 2000 ? "equal" : reverse ? "second" : "first", result.GetProperty("newer").GetString());
                Assert.Equal(reverse ? right : winner, result.GetProperty("first_evidence_path").GetString());
                Assert.Equal(reverse ? winner : right, result.GetProperty("second_evidence_path").GetString());
                Assert.Equal(reverse ? other : latest, result.GetProperty("first_mtime").GetDateTime());
                Assert.Equal(reverse ? latest : other, result.GetProperty("second_mtime").GetDateTime());
            }
        }
    }

    [Fact]
    public void Example_RecursiveSrcVsDocs_EmitsEvidence()
    {
        using var tmp = new TempDir();
        tmp.Write("samples/fixtures/tree/src/main.cpp", "int main() { return 0; }\n");
        tmp.Write("samples/fixtures/tree/docs/README.md", "# 文档根（夹具占位）\n");
        string left = Path.Combine("samples", "fixtures", "tree", "src").Replace('\\', '/');
        string right = Path.Combine("samples", "fixtures", "tree", "docs").Replace('\\', '/');

        CliResult human = RunInCwd(tmp.Root, "--no-color", "--recursive", left, right);
        Assert.True(human.Exit is ExitCodes.Ok or ExitCodes.ResultNo);
        Assert.Matches(@"newer\s+(first|second|equal)", human.StdOut);
        Assert.Contains("first_evidence_path", human.StdOut);
        Assert.Contains("second_evidence_path", human.StdOut);

        CliResult json = RunInCwd(tmp.Root, "--json", "--recursive", left, right);
        Assert.Equal(human.Exit, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal("0.5.6", Envelope(json.StdOut).GetProperty("version").GetString());
        string? firstEvidence = result.GetProperty("first_evidence_path").GetString();
        string? secondEvidence = result.GetProperty("second_evidence_path").GetString();
        Assert.True(Path.IsPathRooted(firstEvidence));
        Assert.True(Path.IsPathRooted(secondEvidence));
        Assert.Equal(Path.GetFullPath(firstEvidence!), firstEvidence);
        Assert.Equal(Path.GetFullPath(secondEvidence!), secondEvidence);
    }

    [Fact]
    public void Recursive_DeepFile_BeatsDirectoryNode_AndShapesOutput()
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, "left");
        string right = Path.Combine(tmp.Root, "right");
        string leaf = WriteDeepLeaf(left);
        Directory.CreateDirectory(right);
        DateTime old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime mid = old.AddSeconds(2);
        DateTime newest = old.AddSeconds(30);
        SetUtc(leaf, newest);
        SetAncestors(Path.GetDirectoryName(leaf)!, left, old);
        SetUtc(right, mid);

        CliResult node = Run("--json", left, right);
        Assert.Equal(ExitCodes.ResultNo, node.Exit);
        JsonElement nodeEnv = Envelope(node.StdOut);
        Assert.Equal("second", nodeEnv.GetProperty("result").GetProperty("newer").GetString());
        Assert.False(nodeEnv.GetProperty("result").TryGetProperty("first_evidence_path", out _));

        string leafFull = Path.GetFullPath(leaf);
        string rightFull = Path.GetFullPath(right);
        string leafMtime = NewerReport.FormatMtime(File.GetLastWriteTimeUtc(leaf));
        long leafTicks = File.GetLastWriteTimeUtc(leaf).Ticks;

        CliResult json = Run("--json", "--recursive", left, right);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.Equal("0.5.6", env.GetProperty("version").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        JsonElement result = env.GetProperty("result");
        Assert.Equal("first", result.GetProperty("newer").GetString());
        Assert.Equal(leafMtime, result.GetProperty("first_mtime").GetString());
        Assert.Equal(leafFull, result.GetProperty("first_evidence_path").GetString());
        Assert.Equal(rightFull, result.GetProperty("second_evidence_path").GetString());

        CliResult human = Run("--no-color", "--recursive", left, right);
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Contains("first_evidence_path", human.StdOut);
        Assert.Contains(leafFull, human.StdOut);
        Assert.Contains(rightFull, human.StdOut);
        Assert.Matches(@"newer\s+first", human.StdOut);

        CliResult quiet = Run("-q", "--recursive", left, right);
        Assert.Equal("first\n", quiet.StdOut);

        CliResult verbose = Run("-v", "--no-color", "--recursive", left, right);
        Assert.Contains("first_ticks", verbose.StdOut);
        Assert.Contains(leafTicks.ToString(), verbose.StdOut);
        Assert.Contains(leafFull, verbose.StdOut);
    }

    [Fact]
    public void Recursive_SecondDeepFile_Exit1()
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, "left");
        string right = Path.Combine(tmp.Root, "right");
        Directory.CreateDirectory(left);
        string leaf = WriteDeepLeaf(right);
        DateTime old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(leaf, old.AddSeconds(30));
        SetAncestors(Path.GetDirectoryName(leaf)!, right, old);
        SetUtc(left, old);
        CliResult r = Run("--json", "--recursive", left, right);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("not_newer", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("second", env.GetProperty("result").GetProperty("newer").GetString());
        Assert.Equal(Path.GetFullPath(leaf), env.GetProperty("result").GetProperty("second_evidence_path").GetString());
    }

    [Fact]
    public void Recursive_EqualEffectiveMtime_Exit1()
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, "left");
        string right = Path.Combine(tmp.Root, "right");
        string leftLeaf = WriteDeepLeaf(left);
        string rightLeaf = WriteDeepLeaf(right);
        DateTime stamp = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(leftLeaf, stamp);
        SetUtc(rightLeaf, stamp);
        SetAncestors(Path.GetDirectoryName(leftLeaf)!, left, stamp.AddSeconds(-30));
        SetAncestors(Path.GetDirectoryName(rightLeaf)!, right, stamp.AddSeconds(-30));
        CliResult r = Run("--json", "--recursive", left, right);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("equal", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("equal", env.GetProperty("result").GetProperty("newer").GetString());
    }

    [Fact]
    public void Recursive_RootNewest_EvidenceIsRoot()
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, "left");
        string right = Path.Combine(tmp.Root, "right");
        string leaf = WriteDeepLeaf(left);
        Directory.CreateDirectory(right);
        DateTime old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(leaf, old);
        SetAncestors(Path.GetDirectoryName(leaf)!, left, old.AddSeconds(30));
        SetUtc(right, old);
        CliResult r = Run("--json", "--recursive", left, right);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(Path.GetFullPath(left), Envelope(r.StdOut).GetProperty("result").GetProperty("first_evidence_path").GetString());
        Assert.Equal(NewerReport.FormatMtime(Directory.GetLastWriteTimeUtc(left)), Envelope(r.StdOut).GetProperty("result").GetProperty("first_mtime").GetString());
    }

    [Fact]
    public void Recursive_EmptyDirectory_EvidenceIsRoot()
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, "empty-a");
        string right = Path.Combine(tmp.Root, "empty-b");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        DateTime stamp = new(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(left, stamp);
        SetUtc(right, stamp);
        CliResult r = Run("--json", "--recursive", left, right);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal("equal", result.GetProperty("newer").GetString());
        Assert.Equal(Path.GetFullPath(left), result.GetProperty("first_evidence_path").GetString());
        Assert.Equal(Path.GetFullPath(right), result.GetProperty("second_evidence_path").GetString());
        Assert.Equal(NewerReport.FormatMtime(Directory.GetLastWriteTimeUtc(left)), result.GetProperty("first_mtime").GetString());
    }

    [Fact]
    public void Recursive_EmptyBeatsNonEmpty_WhenRootIsNewer()
    {
        using var tmp = new TempDir();
        string empty = Path.Combine(tmp.Root, "empty");
        string full = Path.Combine(tmp.Root, "full");
        Directory.CreateDirectory(empty);
        string file = Path.Combine(full, "a.txt");
        Directory.CreateDirectory(full);
        File.WriteAllText(file, "x");
        DateTime old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(file, old);
        SetUtc(full, old);
        SetUtc(empty, old.AddSeconds(10));
        CliResult r = Run("--json", "--recursive", empty, full);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(Path.GetFullPath(empty), Envelope(r.StdOut).GetProperty("result").GetProperty("first_evidence_path").GetString());
    }

    [Fact]
    public void Recursive_NonEmptyBeatsEmpty_WhenFileIsNewer()
    {
        using var tmp = new TempDir();
        string empty = Path.Combine(tmp.Root, "empty");
        string full = Path.Combine(tmp.Root, "full");
        Directory.CreateDirectory(empty);
        string file = Path.Combine(full, "a.txt");
        Directory.CreateDirectory(full);
        File.WriteAllText(file, "x");
        DateTime old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(empty, old);
        SetUtc(full, old);
        SetUtc(file, old.AddSeconds(10));
        CliResult r = Run("--json", "--recursive", empty, full);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal("second", result.GetProperty("newer").GetString());
        Assert.Equal(Path.GetFullPath(file), result.GetProperty("second_evidence_path").GetString());
    }

    [Fact]
    public void Recursive_ToleranceInside_Equal_Outside_FirstAndSecond()
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, "left");
        string right = Path.Combine(tmp.Root, "right");
        string leftFile = Path.Combine(left, "a.txt");
        string rightFile = Path.Combine(right, "b.txt");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        File.WriteAllText(leftFile, "a");
        File.WriteAllText(rightFile, "b");
        DateTime old = new(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime stamp = old.AddSeconds(30);
        // 根参与有效 mtime。左侧根与右侧文件相差 200ms，两侧有效值落入 1s；缺省只比根，左侧根更新。
        SetUtc(left, stamp);
        SetUtc(right, old);
        SetUtc(leftFile, old);
        SetUtc(rightFile, stamp.AddMilliseconds(200));

        CliResult inside = Run("--json", "--recursive", "--tolerance", "1s", left, right);
        Assert.Equal(ExitCodes.ResultNo, inside.Exit);
        Assert.Equal("equal", Envelope(inside.StdOut).GetProperty("result").GetProperty("newer").GetString());

        CliResult nodes = Run("--json", left, right);
        Assert.Equal("first", Envelope(nodes.StdOut).GetProperty("result").GetProperty("newer").GetString());

        SetUtc(left, old);
        SetUtc(right, old);
        SetUtc(leftFile, old.AddSeconds(2));
        SetUtc(rightFile, old);
        CliResult first = Run("--json", "--recursive", "--tolerance", "1s", left, right);
        Assert.Equal(ExitCodes.Ok, first.Exit);
        Assert.Equal("first", Envelope(first.StdOut).GetProperty("result").GetProperty("newer").GetString());

        SetUtc(leftFile, old);
        SetUtc(rightFile, old.AddSeconds(2));
        CliResult second = Run("--json", "--recursive", "--tolerance", "1s", left, right);
        Assert.Equal(ExitCodes.ResultNo, second.Exit);
        Assert.Equal("second", Envelope(second.StdOut).GetProperty("result").GetProperty("newer").GetString());
    }

    [Fact]
    public void Recursive_Tie_RootPreferred()
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, "left");
        string right = Path.Combine(tmp.Root, "right");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        string file = Path.Combine(left, "a.txt");
        File.WriteAllText(file, "a");
        DateTime stamp = new(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(file, stamp);
        SetUtc(left, stamp);
        SetUtc(right, stamp.AddSeconds(-10));
        CliResult r = Run("--json", "--recursive", left, right);
        Assert.Equal(Path.GetFullPath(left), Envelope(r.StdOut).GetProperty("result").GetProperty("first_evidence_path").GetString());
    }

    [Fact]
    public void Recursive_Tie_OrdinalBeatsCreationAndEnumerationOrder()
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, "left");
        string right = Path.Combine(tmp.Root, "right");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        string createdFirst = Path.Combine(left, "z");
        string createdSecond = Path.Combine(left, "m");
        string createdThird = Path.Combine(left, "a");
        string createdFourth = Path.Combine(left, "B");
        File.WriteAllText(createdFirst, "z");
        File.WriteAllText(createdSecond, "m");
        File.WriteAllText(createdThird, "a");
        File.WriteAllText(createdFourth, "B");
        DateTime stamp = new(2026, 7, 2, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(createdFirst, stamp);
        SetUtc(createdSecond, stamp);
        SetUtc(createdThird, stamp);
        SetUtc(createdFourth, stamp);
        SetUtc(left, stamp.AddSeconds(-10));
        SetUtc(right, stamp.AddSeconds(-10));

        string[] enumerated = Directory.EnumerateFileSystemEntries(left).Select(Path.GetFileName).ToArray()!;
        CliResult r = Run("--json", "--recursive", left, right);
        string? evidence = Envelope(r.StdOut).GetProperty("result").GetProperty("first_evidence_path").GetString();
        Assert.Equal(Path.GetFullPath(createdFourth), evidence);
        Assert.NotEqual("z", Path.GetFileName(evidence));
        if (!string.Equals(enumerated[0], "B", StringComparison.Ordinal))
        {
            Assert.NotEqual(Path.GetFullPath(Path.Combine(left, enumerated[0]!)), evidence);
        }
    }

    [Fact]
    public void Recursive_Tie_NormalizesSeparatorBeforeOrdinal()
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, "left");
        string right = Path.Combine(tmp.Root, "right");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        string fileA0 = Path.Combine(left, "a0");
        string nested = Path.Combine(left, "a");
        Directory.CreateDirectory(nested);
        string fileSlash = Path.Combine(nested, "b");
        File.WriteAllText(fileA0, "a0");
        File.WriteAllText(fileSlash, "b");
        DateTime stamp = new(2026, 7, 3, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(fileA0, stamp);
        SetUtc(fileSlash, stamp);
        SetUtc(nested, stamp.AddSeconds(-10));
        SetUtc(left, stamp.AddSeconds(-10));
        SetUtc(right, stamp.AddSeconds(-10));
        CliResult r = Run("--json", "--recursive", left, right);
        Assert.Equal(Path.GetFullPath(fileSlash), Envelope(r.StdOut).GetProperty("result").GetProperty("first_evidence_path").GetString());
    }

    [Theory]
    [InlineData("file", "file")]
    [InlineData("file", "dir")]
    [InlineData("dir", "file")]
    public void Recursive_NotTwoDirectories_InvalidPath(string leftKind, string rightKind)
    {
        using var tmp = new TempDir();
        string left = CreateNode(tmp.Root, "left", leftKind);
        string right = CreateNode(tmp.Root, "right", rightKind);
        CliResult r = Run("--json", "--recursive", left, right);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("invalid_path", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("--recursive需要两个目录", env.GetProperty("error").GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        string offending = leftKind == "file" ? left : right;
        Assert.Contains(offending, env.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public void Recursive_WindowsSeparators_EvidenceStaysFullPath()
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, "left");
        string right = Path.Combine(tmp.Root, "right");
        string leaf = WriteDeepLeaf(left);
        Directory.CreateDirectory(right);
        DateTime old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(leaf, old.AddSeconds(30));
        SetAncestors(Path.GetDirectoryName(leaf)!, left, old);
        SetUtc(right, old);
        string leftArg = left.Replace('\\', '/');
        string rightArg = right;
        CliResult r = Run("--json", "--recursive", leftArg, rightArg);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(Path.GetFullPath(leaf), Envelope(r.StdOut).GetProperty("result").GetProperty("first_evidence_path").GetString());
        Assert.Equal(Path.GetFullPath(right), Envelope(r.StdOut).GetProperty("result").GetProperty("second_evidence_path").GetString());
    }

    [Fact]
    public void Recursive_HiddenFileParticipates()
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, "left");
        string right = Path.Combine(tmp.Root, "right");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        string hidden = Path.Combine(left, "secret.txt");
        File.WriteAllText(hidden, "s");
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);
        DateTime old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(hidden, old.AddSeconds(10));
        SetUtc(left, old);
        SetUtc(right, old);
        CliResult r = Run("--json", "--recursive", left, right);
        Assert.Equal(Path.GetFullPath(hidden), Envelope(r.StdOut).GetProperty("result").GetProperty("first_evidence_path").GetString());
    }

    [RequiresCapability("symlink")]
    public void Recursive_NestedSymlink_NotFollowed()
    {
        AssertLinkTargetIgnored(DirLinkKind.Symlink);
    }

    [RequiresCapability("junction")]
    public void Recursive_NestedJunction_NotFollowed()
    {
        AssertLinkTargetIgnored(DirLinkKind.Junction);
    }

    [RequiresCapability("symlink")]
    public void Recursive_SymlinkToAncestor_DoesNotLoop()
    {
        AssertAncestorLinkFinishes(DirLinkKind.Symlink);
    }

    [RequiresCapability("junction")]
    public void Recursive_JunctionToAncestor_DoesNotLoop()
    {
        AssertAncestorLinkFinishes(DirLinkKind.Junction);
    }

    [RequiresCapability("symlink")]
    public void Recursive_SymlinkRoot_NotAFile()
    {
        AssertLinkRootRejected(DirLinkKind.Symlink);
    }

    [RequiresCapability("junction")]
    public void Recursive_JunctionRoot_NotAFile()
    {
        AssertLinkRootRejected(DirLinkKind.Junction);
    }

    [RequiresCapability("deny-list")]
    public void Recursive_UnreadableChild_PermissionDenied_NoWinner()
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, "left");
        string right = Path.Combine(tmp.Root, "right");
        string blocked = Path.Combine(left, "secret");
        Directory.CreateDirectory(blocked);
        Directory.CreateDirectory(right);
        File.WriteAllText(Path.Combine(blocked, "x.txt"), "x");
        File.WriteAllText(Path.Combine(right, "newer.txt"), "n");
        if (!TryDenyList(blocked, out string reason))
        {
            Assert.Fail("能力在发现期可用，执行时失败：" + reason);
        }

        try
        {
            CliResult r = Run("--json", "--recursive", left, right);
            Assert.Equal(ExitCodes.PermissionDenied, r.Exit);
            JsonElement env = Envelope(r.StdOut);
            Assert.Equal("permission_denied", env.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        }
        finally
        {
            TryAllowList(blocked);
        }
    }

    [Fact]
    public void Recursive_EntryDisappears_NotFound_NoWinner()
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, "left");
        string right = Path.Combine(tmp.Root, "right");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        string keep = Path.Combine(left, "keep.txt");
        string gone = Path.Combine(left, "gone.txt");
        File.WriteAllText(keep, "k");
        File.WriteAllText(gone, "g");
        DateTime old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(keep, old);
        SetUtc(gone, old.AddSeconds(30));
        SetUtc(left, old);
        SetUtc(right, old);
        string goneFull = Path.GetFullPath(gone);

        lock (TreeMtime.ScanGate)
        {
            TreeMtime.BeforeReadEntry = path =>
            {
                if (string.Equals(Path.GetFullPath(path), goneFull, StringComparison.Ordinal))
                {
                    File.Delete(path);
                }
            };
            try
            {
                CliResult r = Run("--json", "--recursive", left, right);
                Assert.Equal(ExitCodes.NotFound, r.Exit);
                JsonElement env = Envelope(r.StdOut);
                Assert.Equal("not_found", env.GetProperty("error").GetProperty("code").GetString());
                Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
                Assert.DoesNotContain("\"newer\"", r.StdOut);
            }
            finally
            {
                TreeMtime.BeforeReadEntry = null;
            }
        }
    }

    [Fact]
    public void Recursive_DirectoryDisappears_NotFound_NoWinner()
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, "left");
        string right = Path.Combine(tmp.Root, "right");
        string sub = Path.Combine(left, "sub");
        Directory.CreateDirectory(sub);
        Directory.CreateDirectory(right);
        File.WriteAllText(Path.Combine(sub, "x.txt"), "x");
        string subFull = Path.GetFullPath(sub);

        lock (TreeMtime.ScanGate)
        {
            TreeMtime.BeforeEnumerate = dir =>
            {
                if (string.Equals(Path.GetFullPath(dir), subFull, StringComparison.Ordinal))
                {
                    Directory.Delete(sub, recursive: true);
                }
            };
            try
            {
                CliResult r = Run("--json", "--recursive", left, right);
                Assert.Equal(ExitCodes.NotFound, r.Exit);
                Assert.Equal(JsonValueKind.Null, Envelope(r.StdOut).GetProperty("result").ValueKind);
            }
            finally
            {
                TreeMtime.BeforeEnumerate = null;
            }
        }
    }

    [RequiresCapability("content-block")]
    public void Recursive_SpecialFile_DoesNotOpenContent()
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, "left");
        string right = Path.Combine(tmp.Root, "right");
        Directory.CreateDirectory(left);
        Directory.CreateDirectory(right);
        string older = Path.Combine(left, "older.txt");
        File.WriteAllText(older, "old");
        string special = Path.Combine(left, "special");
        if (!TryCreateContentBlocked(special, out string reason))
        {
            Assert.Fail("能力在发现期可用，执行时失败：" + reason);
        }

        try
        {
            DateTime old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            SetUtc(older, old);
            SetUtc(left, old);
            SetUtc(right, old);
            SetUtc(special, old.AddSeconds(30));
            CliResult r = Run("--json", "--recursive", left, right);
            Assert.Equal(ExitCodes.Ok, r.Exit);
            Assert.Equal(Path.GetFullPath(special), Envelope(r.StdOut).GetProperty("result").GetProperty("first_evidence_path").GetString());
        }
        finally
        {
            TryRestoreContent(special);
        }
    }

    private static string WriteDeepLeaf(string root)
    {
        string cursor = root;
        Directory.CreateDirectory(cursor);
        for (int i = 0; i < DeepTreeLevels; i++)
        {
            cursor = Path.Combine(cursor, "d");
            Directory.CreateDirectory(cursor);
        }

        string leaf = Path.Combine(cursor, "leaf.txt");
        File.WriteAllText(leaf, "leaf");
        return leaf;
    }

    /// <summary>从 <paramref name="startInclusive"/> 沿父目录向上设置 mtime，停在 <paramref name="root"/>。不用递归枚举。</summary>
    private static void SetAncestors(string startInclusive, string root, DateTime utc)
    {
        string rootFull = Path.GetFullPath(root);
        string? dir = startInclusive;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        while (!string.IsNullOrEmpty(dir))
        {
            SetUtc(dir, utc);
            if (string.Equals(Path.GetFullPath(dir), rootFull, comparison))
            {
                break;
            }

            dir = Path.GetDirectoryName(dir);
        }
    }

    private static string CreateNode(string root, string name, string kind)
    {
        string path = Path.Combine(root, name);
        if (kind == "dir")
        {
            Directory.CreateDirectory(path);
            return path;
        }

        File.WriteAllText(path, "f");
        return path;
    }

    private void AssertLinkTargetIgnored(DirLinkKind kind)
    {
        using var tmp = new TempDir();
        string outside = Path.Combine(tmp.Root, "outside");
        Directory.CreateDirectory(outside);
        string fresh = Path.Combine(outside, "fresh.txt");
        File.WriteAllText(fresh, "new");
        string left = Path.Combine(tmp.Root, "left");
        string nested = Path.Combine(left, "sub");
        Directory.CreateDirectory(nested);
        string keep = Path.Combine(left, "keep.txt");
        File.WriteAllText(keep, "old");
        string link = Path.Combine(nested, "jump");
        if (!TryCreateDirLink(kind, link, outside, out string reason))
        {
            Assert.Fail("能力在发现期可用，执行时失败：" + reason);
        }

        string right = Path.Combine(tmp.Root, "right");
        Directory.CreateDirectory(right);
        DateTime old = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(fresh, old.AddSeconds(100));
        SetUtc(keep, old);
        SetUtc(left, old);
        SetUtc(nested, old);
        SetUtc(right, old.AddSeconds(2));
        CliResult r = Run("--json", "--recursive", left, right);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal("second", result.GetProperty("newer").GetString());
        string? evidence = result.GetProperty("first_evidence_path").GetString();
        Assert.DoesNotContain(Path.GetFullPath(outside), evidence);
        Assert.NotEqual(Path.GetFullPath(fresh), evidence);
    }

    private void AssertAncestorLinkFinishes(DirLinkKind kind)
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, "left");
        Directory.CreateDirectory(left);
        string link = Path.Combine(left, "loop");
        if (!TryCreateDirLink(kind, link, left, out string reason))
        {
            Assert.Fail("能力在发现期可用，执行时失败：" + reason);
        }

        string right = Path.Combine(tmp.Root, "right");
        Directory.CreateDirectory(right);
        DateTime stamp = new(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);
        SetUtc(left, stamp);
        SetUtc(right, stamp);
        CliResult r = Run("-q", "--recursive", left, right);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("equal\n", r.StdOut);
    }

    private void AssertLinkRootRejected(DirLinkKind kind)
    {
        using var tmp = new TempDir();
        string real = Path.Combine(tmp.Root, "real");
        string other = Path.Combine(tmp.Root, "other");
        Directory.CreateDirectory(real);
        Directory.CreateDirectory(other);
        string link = Path.Combine(tmp.Root, "link");
        if (!TryCreateDirLink(kind, link, real, out string reason))
        {
            Assert.Fail("能力在发现期可用，执行时失败：" + reason);
        }

        CliResult r = Run("--json", "--recursive", link, other);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("not_a_file", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    internal enum DirLinkKind { Symlink, Junction }

    internal static bool TryCreateDirLink(DirLinkKind kind, string link, string target, out string reason)
    {
        if (kind == DirLinkKind.Junction && !OperatingSystem.IsWindows())
        {
            reason = "junction 仅 Windows 重解析点，当前平台跳过";
            return false;
        }

        try
        {
            if (kind == DirLinkKind.Symlink)
            {
                Directory.CreateSymbolicLink(link, target);
                reason = "";
                return true;
            }

            bool ok = RunCmd($"mklink /J \"{link}\" \"{target}\"", out reason);
            if (!ok)
            {
                reason = "无法创建 junction：" + reason;
            }

            return ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            reason = "无法创建符号链接：" + ex.GetType().Name + ": " + ex.Message;
            return false;
        }
    }

    internal static bool TryDenyList(string dir, out string reason)
    {
        if (OperatingSystem.IsWindows())
        {
            string user = WindowsIdentity.GetCurrent().Name;
            if (!RunTool("icacls", [dir, "/deny", $"{user}:(OI)(CI)(RX)"], out reason))
            {
                reason = "无法拒绝目录列出：" + reason;
                return false;
            }
        }
        else if (!RunTool("chmod", ["000", dir], out reason))
        {
            reason = "无法 chmod 000：" + reason;
            return false;
        }

        if (CanEnumerate(dir))
        {
            TryAllowList(dir);
            reason = "拒绝列出后仍可枚举（当前身份可能绕过权限），不伪报通过";
            return false;
        }

        reason = "";
        return true;
    }

    internal static void TryAllowList(string dir)
    {
        if (OperatingSystem.IsWindows())
        {
            string user = WindowsIdentity.GetCurrent().Name;
            RunTool("icacls", [dir, "/remove:d", user], out _);
            RunTool("icacls", [dir, "/grant", $"{user}:(OI)(CI)F"], out _);
            return;
        }

        RunTool("chmod", ["755", dir], out _);
    }

    private static bool CanEnumerate(string dir)
    {
        try
        {
            _ = Directory.EnumerateFileSystemEntries(dir).ToList();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    internal static bool TryCreateContentBlocked(string path, out string reason)
    {
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(path, "secret");
            string user = WindowsIdentity.GetCurrent().Name;
            if (!RunTool("icacls", [path, "/deny", $"{user}:(RD)"], out reason))
            {
                reason = "无法拒绝读取文件内容：" + reason;
                return false;
            }

            bool opened = false;
            try
            {
                using FileStream stream = File.OpenRead(path);
                opened = stream.CanRead;
            }
            catch (UnauthorizedAccessException)
            {
                opened = false;
            }
            catch (IOException)
            {
                opened = false;
            }

            if (opened)
            {
                TryRestoreContent(path);
                reason = "拒绝 RD 后仍能打开文件内容，不伪报通过";
                return false;
            }

            try
            {
                _ = File.GetLastWriteTimeUtc(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TryRestoreContent(path);
                reason = "属性时间被一并拒绝，无法区分打开内容：" + ex.Message;
                return false;
            }

            reason = "";
            return true;
        }

        if (!RunTool("mkfifo", [path], out reason))
        {
            reason = "无法创建 FIFO：" + reason;
            return false;
        }

        reason = "";
        return true;
    }

    internal static void TryRestoreContent(string path)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path))
        {
            return;
        }

        string user = WindowsIdentity.GetCurrent().Name;
        RunTool("icacls", [path, "/remove:d", user], out _);
        RunTool("icacls", [path, "/grant", $"{user}:F"], out _);
    }

    private static bool RunTool(string file, string[] args, out string detail)
    {
        try
        {
            var psi = new ProcessStartInfo(file)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            using Process? process = Process.Start(psi);
            if (process is null)
            {
                detail = "无法启动 " + file;
                return false;
            }

            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(15000))
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception) { }
                detail = file + " 超时";
                return false;
            }

            detail = (stdout + " " + stderr).Trim();
            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            detail = ex.Message;
            return false;
        }
    }

    internal static bool RunCmd(string command, out string detail)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c " + command,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using Process? process = Process.Start(psi);
            if (process is null)
            {
                detail = "无法启动 cmd.exe";
                return false;
            }

            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(15000))
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception) { }
                detail = "cmd.exe 超时";
                return false;
            }

            detail = (stdout + " " + stderr).Trim();
            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            detail = ex.Message;
            return false;
        }
    }
}
