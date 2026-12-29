using System.Text.Json;
using Gitwhy;

namespace Gitwhy.Tests;

/// <summary>
/// v0.5：--revision 与 --lines。全部在临时仓库上跑，不读本仓库源码。
/// </summary>
public class CliLinesTests
{
    private const string Secret = "SOURCE-LINE-MUST-NOT-ECHO";

    private static JsonElement Envelope(string stdout)
    {
        using JsonDocument doc = JsonDocument.Parse(stdout);
        return doc.RootElement.Clone();
    }

    private static void AssertNoSecret(CliTests.CliResult result)
    {
        Assert.DoesNotContain(Secret, result.StdOut);
        Assert.DoesNotContain(Secret, result.StdErr);
    }

    /// <summary>示例即契约：gitwhy --lines 1:2 README.md</summary>
    [Fact]
    public void Example_Lines_PrintsRangeWithoutSource()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("README.md", "alpha\nbeta\n", "init readme");
        string oid = repo.RevParse("HEAD^{commit}");
        CliTests.CliResult human = CliTests.RunInCwd(repo.Root, "--no-color", "--lines", "1:2", "README.md");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Contains("path       README.md\n", human.StdOut);
        Assert.Contains("revision   " + oid + "\n", human.StdOut);
        Assert.Contains("lines      1:2\n", human.StdOut);
        Assert.Contains("init readme", human.StdOut);
        Assert.DoesNotContain("alpha", human.StdOut);
        Assert.DoesNotContain("beta", human.StdOut);
        Assert.Empty(human.StdErr);

        CliTests.CliResult json = CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:2", "README.md");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(oid, result.GetProperty("revision").GetString());
        Assert.Equal(1, result.GetProperty("start_line").GetInt32());
        Assert.Equal(2, result.GetProperty("end_line").GetInt32());
        Assert.Equal(2, result.GetProperty("lines").GetArrayLength());
        Assert.False(result.TryGetProperty("author_name", out _));
        Assert.False(result.TryGetProperty("sha", out _));
        Assert.False(result.TryGetProperty("subject", out _));
        Assert.Equal(1, result.GetProperty("lines")[0].GetProperty("line").GetInt32());
        Assert.Equal(2, result.GetProperty("lines")[1].GetProperty("line").GetInt32());
        Assert.DoesNotContain("alpha", json.StdOut);
        Assert.DoesNotContain("beta", json.StdOut);
    }

    /// <summary>示例即契约：gitwhy --revision HEAD --line 1 README.md</summary>
    [Fact]
    public void Example_RevisionLine_CarriesSnapshot()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("README.md", "hello\n", "init readme");
        string oid = repo.RevParse("HEAD^{commit}");
        CliTests.CliResult human = CliTests.RunInCwd(repo.Root, "--no-color", "--revision", "HEAD", "--line", "1", "README.md");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Contains("line       1\n", human.StdOut);
        Assert.Contains("revision   " + oid + "\n", human.StdOut);
        Assert.Contains("init readme", human.StdOut);
        Assert.DoesNotContain("hello", human.StdOut);

        CliTests.CliResult json = CliTests.RunInCwd(repo.Root, "--json", "--revision", "HEAD", "--line", "1", "README.md");
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("line").GetInt32());
        Assert.Equal(oid, result.GetProperty("revision").GetString());
        Assert.Equal(oid, result.GetProperty("sha").GetString());
        Assert.Equal("init readme", result.GetProperty("subject").GetString());
    }

    [Fact]
    public void Lines_AdjacentAuthors_StaySeparate()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("a.txt", "one\ntwo\n", "add both", "Alice", "a@example.com");
        repo.Commit("a.txt", "one\nTWO\n", "edit two", "Bob", "b@example.com");
        CliTests.CliResult json = CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:2", "a.txt");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement lines = Envelope(json.StdOut).GetProperty("result").GetProperty("lines");
        Assert.Equal("Alice", lines[0].GetProperty("author_name").GetString());
        Assert.Equal("add both", lines[0].GetProperty("subject").GetString());
        Assert.Equal("Bob", lines[1].GetProperty("author_name").GetString());
        Assert.Equal("edit two", lines[1].GetProperty("subject").GetString());
        Assert.NotEqual(lines[0].GetProperty("sha").GetString(), lines[1].GetProperty("sha").GetString());
        Assert.DoesNotContain("TWO", json.StdOut);
        Assert.DoesNotContain("one", json.StdOut);
    }

    [Fact]
    public void Lines_SameCommit_KeepsBothRows()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("a.txt", "one\ntwo\n", "both");
        CliTests.CliResult json = CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:2", "a.txt");
        JsonElement lines = Envelope(json.StdOut).GetProperty("result").GetProperty("lines");
        Assert.Equal(2, lines.GetArrayLength());
        Assert.Equal(lines[0].GetProperty("sha").GetString(), lines[1].GetProperty("sha").GetString());
        Assert.Equal(1, lines[0].GetProperty("line").GetInt32());
        Assert.Equal(2, lines[1].GetProperty("line").GetInt32());
        Assert.Equal(1, lines[0].GetProperty("original_line").GetInt32());
        Assert.Equal(2, lines[1].GetProperty("original_line").GetInt32());
    }

    [Fact]
    public void Lines_Quiet_IsLineTabShortSha()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("a.txt", "one\ntwo\n", "both");
        CliTests.CliResult quiet = CliTests.RunInCwd(repo.Root, "-q", "--lines", "1:2", "a.txt");
        Assert.Equal(ExitCodes.Ok, quiet.Exit);
        string[] rows = quiet.StdOut.TrimEnd('\n').Split('\n');
        Assert.Equal(2, rows.Length);
        Assert.StartsWith("1\t", rows[0]);
        Assert.StartsWith("2\t", rows[1]);
        Assert.Equal(7, rows[0].Split('\t')[1].Length);
        Assert.DoesNotContain("Tester", quiet.StdOut);
        Assert.DoesNotContain("both", quiet.StdOut);
    }

    [Fact]
    public void InsertedLine_ChangesWorktreeCoordinatesOnly()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("README.md", "one\ntwo\n", "first");
        string first = repo.RevParse("HEAD");
        repo.Commit("README.md", "one\nchanged\n", "second");
        string head = repo.RevParse("HEAD");
        repo.Write("README.md", Secret + "\none\nchanged\n");

        var inserted = CliTests.RunInCwd(repo.Root, "--line", "1", "README.md");
        Assert.Equal(ExitCodes.NotFound, inserted.Exit);
        Assert.Empty(inserted.StdOut);
        Assert.Contains("工作树第 1 行尚未提交", inserted.StdErr);
        Assert.Contains("--revision HEAD", inserted.StdErr);
        Assert.Contains("行号可能不同", inserted.StdErr);
        AssertNoSecret(inserted);

        var moved = CliTests.RunInCwd(repo.Root, "--line", "2", "README.md");
        Assert.Contains("revision   工作树", moved.StdOut);
        Assert.Contains(first[..7], moved.StdOut);
        var quiet = CliTests.RunInCwd(repo.Root, "-q", "--line", "2", "README.md");
        Assert.Equal(first[..7] + "\n", quiet.StdOut);
        var json = CliTests.RunInCwd(repo.Root, "--json", "--line", "2", "README.md");
        JsonElement work = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(first, work.GetProperty("sha").GetString());
        Assert.False(work.TryGetProperty("revision", out _));

        var history = CliTests.RunInCwd(repo.Root, "--json", "--line", "2", "--history", "1", "README.md");
        Assert.Equal(head, Envelope(history.StdOut).GetProperty("result").GetProperty("sha").GetString());
        var single = CliTests.RunInCwd(repo.Root, "--json", "--revision", "HEAD", "--line", "2", "README.md");
        Assert.Equal(head, Envelope(single.StdOut).GetProperty("result").GetProperty("sha").GetString());
        foreach (string[] args in new[] { new[] { "--json", "--lines", "2:2", "README.md" },
                                        new[] { "--json", "--revision", "HEAD", "--lines", "2:2", "README.md" } })
        {
            var range = CliTests.RunInCwd(repo.Root, args);
            JsonElement result = Envelope(range.StdOut).GetProperty("result");
            Assert.Equal(head, result.GetProperty("revision").GetString());
            Assert.Equal(head, result.GetProperty("lines")[0].GetProperty("sha").GetString());
            AssertNoSecret(range);
        }
    }

    [Fact]
    public void Lines_DirtyTree_DoesNotLeakUncommitted()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("a.txt", "clean\n", "committed");
        string oid = repo.RevParse("HEAD^{commit}");
        repo.Write("a.txt", Secret + "\n");
        CliTests.CliResult lines = CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:1", "a.txt");
        Assert.Equal(ExitCodes.Ok, lines.Exit);
        Assert.Equal(oid, Envelope(lines.StdOut).GetProperty("result").GetProperty("revision").GetString());
        Assert.Equal("committed", Envelope(lines.StdOut).GetProperty("result").GetProperty("lines")[0].GetProperty("subject").GetString());
        AssertNoSecret(lines);

        CliTests.CliResult worktree = CliTests.RunInCwd(repo.Root, "--json", "--line", "1", "a.txt");
        Assert.Equal(ExitCodes.NotFound, worktree.Exit);
        Assert.Equal("no_history", Envelope(worktree.StdOut).GetProperty("error").GetProperty("code").GetString());
        AssertNoSecret(worktree);

        CliTests.CliResult pinned = CliTests.RunInCwd(repo.Root, "--json", "--revision", oid, "--line", "1", "a.txt");
        Assert.Equal(ExitCodes.Ok, pinned.Exit);
        Assert.Equal("committed", Envelope(pinned.StdOut).GetProperty("result").GetProperty("subject").GetString());
        Assert.Equal(oid, Envelope(pinned.StdOut).GetProperty("result").GetProperty("revision").GetString());
        AssertNoSecret(pinned);
    }

    [Fact]
    public void Revision_LastChange_StopsBeforeLaterCommit()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("a.txt", "a\n", "file-change");
        string fileCommit = repo.RevParse("HEAD^{commit}");
        repo.Commit("other.txt", "b\n", "other-change");
        string head = repo.RevParse("HEAD^{commit}");
        CliTests.CliResult json = CliTests.RunInCwd(repo.Root, "--json", "--revision", "HEAD", "a.txt");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(head, result.GetProperty("revision").GetString());
        Assert.Equal(fileCommit, result.GetProperty("sha").GetString());
        Assert.Equal("file-change", result.GetProperty("subject").GetString());
        Assert.NotEqual(head, fileCommit);
    }

    [Fact]
    public void Revision_History_OmitsCommitsAfterSnapshot()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("a.txt", "1\n", "c1");
        string first = repo.RevParse("HEAD^{commit}");
        repo.Commit("a.txt", "2\n", "c2");
        string second = repo.RevParse("HEAD^{commit}");
        repo.Commit("a.txt", "3\n", "c3");
        CliTests.CliResult json = CliTests.RunInCwd(repo.Root, "--json", "--history", "5", "--revision", second, "a.txt");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(second, result.GetProperty("revision").GetString());
        Assert.Equal("c2", result.GetProperty("subject").GetString());
        Assert.Equal(second, result.GetProperty("sha").GetString());
        JsonElement commits = result.GetProperty("commits");
        Assert.Equal(2, commits.GetArrayLength());
        Assert.Equal(second, commits[0].GetProperty("sha").GetString());
        Assert.Equal("c2", commits[0].GetProperty("subject").GetString());
        Assert.Equal(first, commits[1].GetProperty("sha").GetString());
        Assert.Equal("c1", commits[1].GetProperty("subject").GetString());
    }

    [Fact]
    public void Revision_AnnotatedTag_PeelsToCommit()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("a.txt", "v1\n", "first");
        string commit = repo.RevParse("HEAD^{commit}");
        repo.Git("tag", "-a", "v1", "-m", "note", commit);
        repo.Commit("a.txt", "v2\n", "second");
        string tagObject = repo.RevParse("v1");
        Assert.NotEqual(commit, tagObject);
        CliTests.CliResult json = CliTests.RunInCwd(repo.Root, "--json", "--revision", "v1", "a.txt");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(commit, result.GetProperty("revision").GetString());
        Assert.Equal("first", result.GetProperty("subject").GetString());
        Assert.DoesNotContain("v1\n", json.StdOut);
    }

    [Fact]
    public void Lines_DeletedAndRenamed_UseTreeName()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("old-name.txt", "kept\n", "add old");
        string old = repo.RevParse("HEAD^{commit}");
        repo.Git("mv", "--", "old-name.txt", "new-name.txt");
        repo.CommitStaged("rename", name: null, email: null);
        CliTests.CliResult renamed = CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:1", "new-name.txt");
        Assert.Equal(ExitCodes.Ok, renamed.Exit);
        Assert.Equal("old-name.txt", Envelope(renamed.StdOut).GetProperty("result").GetProperty("lines")[0].GetProperty("original_path").GetString());
        Assert.DoesNotContain("kept", renamed.StdOut);

        repo.Git("rm", "--", "new-name.txt");
        repo.CommitStaged("remove", name: null, email: null);
        CliTests.CliResult missing = CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:1", "new-name.txt");
        Assert.Equal(ExitCodes.NotFound, missing.Exit);
        Assert.Equal("no_history", Envelope(missing.StdOut).GetProperty("error").GetProperty("code").GetString());

        CliTests.CliResult historical = CliTests.RunInCwd(repo.Root, "--json", "--revision", old, "--lines", "1:1", "old-name.txt");
        Assert.Equal(ExitCodes.Ok, historical.Exit);
        Assert.Equal("add old", Envelope(historical.StdOut).GetProperty("result").GetProperty("lines")[0].GetProperty("subject").GetString());
        Assert.Equal(old, Envelope(historical.StdOut).GetProperty("result").GetProperty("revision").GetString());
    }

    [Fact]
    public void Lines_FileBecameDirectory_UsesSnapshotNotDisk()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("item", "text\n", "was-file");
        string old = repo.RevParse("HEAD^{commit}");
        repo.Git("rm", "--", "item");
        repo.CommitStaged("rm-file", name: null, email: null);
        repo.Commit("item/inside.txt", "x\n", "now-dir");

        CliTests.CliResult now = CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:1", "item");
        Assert.Equal(ExitCodes.InvalidInput, now.Exit);
        Assert.Equal("invalid_path", Envelope(now.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("not a blameable file", Envelope(now.StdOut).GetProperty("error").GetProperty("message").GetString());

        CliTests.CliResult then = CliTests.RunInCwd(repo.Root, "--json", "--revision", old, "--lines", "1:1", "item");
        Assert.Equal(ExitCodes.Ok, then.Exit);
        Assert.Equal("was-file", Envelope(then.StdOut).GetProperty("result").GetProperty("lines")[0].GetProperty("subject").GetString());
        Assert.DoesNotContain("text", then.StdOut);

        CliTests.CliResult worktreeLine = CliTests.RunInCwd(repo.Root, "--json", "--line", "1", "item");
        Assert.Equal(ExitCodes.InvalidInput, worktreeLine.Exit);
        Assert.Equal("invalid_path", Envelope(worktreeLine.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Lines_Symlink_IsNotBlameable()
    {
        using var repo = new CliTests.TempRepo();
        repo.CommitBlob("link.txt", "LINK-TARGET-SECRET\n", "add link", mode: "120000");
        CliTests.CliResult json = CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:1", "link.txt");
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        Assert.Equal("invalid_path", Envelope(json.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.DoesNotContain("LINK-TARGET-SECRET", json.StdOut);
        Assert.DoesNotContain("LINK-TARGET-SECRET", json.StdErr);
    }

    [Fact]
    public void Lines_Merge_AttributesEachSide()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("a.txt", "L1\n\nL2\n\nL3\n", "base", "Alice", "a@example.com");
        repo.Git("branch", "side");
        repo.Commit("a.txt", "L1\n\nL2\n\nL3m\n", "master-3", "Carol", "c@example.com");
        repo.Git("checkout", "side");
        repo.Commit("a.txt", "L1\n\nL2s\n\nL3\n", "side-2", "Bob", "b@example.com");
        repo.Git("checkout", "master");
        repo.Git("merge", "--no-ff", "-m", "merge-side", "side");

        CliTests.CliResult json = CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:5", "a.txt");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement lines = Envelope(json.StdOut).GetProperty("result").GetProperty("lines");
        Assert.Equal("Alice", lines[0].GetProperty("author_name").GetString());
        Assert.Equal("Bob", lines[2].GetProperty("author_name").GetString());
        Assert.Equal("Carol", lines[4].GetProperty("author_name").GetString());
        Assert.Equal("base", lines[0].GetProperty("subject").GetString());
        Assert.Equal("side-2", lines[2].GetProperty("subject").GetString());
        Assert.Equal("master-3", lines[4].GetProperty("subject").GetString());
        Assert.DoesNotContain("L2s", json.StdOut);
        Assert.DoesNotContain("L3m", json.StdOut);
    }

    [Fact]
    public void Lines_RootCommit_KeepsRealSha()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("a.txt", "root-line\n", "root-subject");
        string oid = repo.RevParse("HEAD^{commit}");
        CliTests.CliResult json = CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:1", "a.txt");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement line = Envelope(json.StdOut).GetProperty("result").GetProperty("lines")[0];
        Assert.Equal(oid, line.GetProperty("sha").GetString());
        Assert.Equal("root-subject", line.GetProperty("subject").GetString());
        Assert.NotEqual(new string('0', oid.Length), line.GetProperty("sha").GetString());
        Assert.DoesNotContain("root-line", json.StdOut);
    }

    [Fact]
    public void Lines_Sha256_UsesFullOid()
    {
        using var repo = new CliTests.TempRepo("sha256");
        repo.Commit("a.txt", "one\ntwo\n", "sha256-root");
        string oid = repo.RevParse("HEAD^{commit}");
        Assert.Equal(64, oid.Length);
        CliTests.CliResult json = CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:2", "a.txt");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(oid, result.GetProperty("revision").GetString());
        Assert.Equal(64, result.GetProperty("lines")[0].GetProperty("sha").GetString()!.Length);
        Assert.Equal(7, result.GetProperty("lines")[0].GetProperty("short_sha").GetString()!.Length);
        Assert.Equal("sha256-root", result.GetProperty("lines")[0].GetProperty("subject").GetString());
    }

    [Theory]
    [InlineData("2:1")]
    [InlineData("0:1")]
    [InlineData("1:0")]
    [InlineData("1:10001")]
    [InlineData("foo")]
    [InlineData("1: 2")]
    public void Lines_IllegalRange_Exit3(string range)
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("a.txt", "only\n", "one");
        CliTests.CliResult json = CliTests.RunInCwd(repo.Root, "--json", "--lines", range, "a.txt");
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        Assert.Equal("invalid_lines", Envelope(json.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(json.StdOut).GetProperty("result").ValueKind);
    }

    [Fact]
    public void Lines_PastEnd_DoesNotReturnPartialList()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("a.txt", Secret + "\n", "one");
        CliTests.CliResult json = CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:5", "a.txt");
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        Assert.Equal("invalid_lines", Envelope(json.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(json.StdOut).GetProperty("result").ValueKind);
        Assert.False(Envelope(json.StdOut).GetProperty("ok").GetBoolean());
        AssertNoSecret(json);

        CliTests.CliResult single = CliTests.RunInCwd(repo.Root, "--json", "--lines", "9:9", "a.txt");
        Assert.Equal(ExitCodes.InvalidInput, single.Exit);
        Assert.Equal("invalid_lines", Envelope(single.StdOut).GetProperty("error").GetProperty("code").GetString());
        AssertNoSecret(single);
    }

    [Fact]
    public void Lines_BoundsOfRealFile()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("a.txt", "a\nb\n", "two");
        CliTests.CliResult first = CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:1", "a.txt");
        CliTests.CliResult second = CliTests.RunInCwd(repo.Root, "--json", "--lines", "2:2", "a.txt");
        Assert.Equal(ExitCodes.Ok, first.Exit);
        Assert.Equal(ExitCodes.Ok, second.Exit);
        Assert.Equal(1, Envelope(first.StdOut).GetProperty("result").GetProperty("lines").GetArrayLength());
        Assert.Equal(2, Envelope(second.StdOut).GetProperty("result").GetProperty("lines")[0].GetProperty("line").GetInt32());
        Assert.DoesNotContain("\na\n", first.StdOut);
    }

    [Fact]
    public void Lines_MissingValue_AndCombinations_Exit2()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("a.txt", "a\n", "one");
        Assert.Equal(ExitCodes.Usage, CliTests.RunInCwd(repo.Root, "--lines").Exit);
        Assert.Equal(ExitCodes.Usage, CliTests.RunInCwd(repo.Root, "--revision").Exit);
        CliTests.CliResult combined = CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:1", "--follow", "a.txt");
        Assert.Equal(ExitCodes.Usage, combined.Exit);
        Assert.Equal("usage", Envelope(combined.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(ExitCodes.Usage, CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:1", "--line", "1", "a.txt").Exit);
        Assert.Equal(ExitCodes.Usage, CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:1", "--history", "2", "a.txt").Exit);
    }

    [Fact]
    public void Revision_Unknown_Exit3()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("a.txt", "a\n", "one");
        CliTests.CliResult json = CliTests.RunInCwd(repo.Root, "--json", "--revision", "not-a-real-rev", "a.txt");
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        Assert.Equal("invalid_revision", Envelope(json.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(json.StdOut).GetProperty("result").ValueKind);
    }

    [Fact]
    public void LiteralPath_BracketAndDashAcrossAllQueries()
        => CheckLiteralQueries("-中文 文件[1].txt", "-中文 文件1.txt");

    [UnixOnlyFact("反斜杠只在 Unix 上是文件名的一部分")]
    public void LiteralPath_UnixBackslashAcrossAllQueries()
        => CheckLiteralQueries(@"a\b", "a/b");

    private static void CheckLiteralQueries(string path, string decoy)
    {
        using var repo = new CliTests.TempRepo();
        repo.Write(path, Secret + "\n");
        repo.Git("--literal-pathspecs", "add", "--", path);
        repo.CommitStaged("target", null, null);
        string oid = repo.RevParse("HEAD");
        repo.Commit(decoy, "other\n", "decoy");
        string head = repo.RevParse("HEAD");
        Assert.NotEqual(oid, head);
        Assert.Equal(oid, repo.Git("--literal-pathspecs", "log", "-1", "--format=%H", "--", path).Trim());

        JsonElement Query(params string[] args)
        {
            CliTests.CliResult r = CliTests.RunInCwd(repo.Root, ["--json", .. args, "--", path]);
            Assert.Equal(ExitCodes.Ok, r.Exit);
            Assert.Empty(r.StdErr);
            AssertNoSecret(r);
            JsonElement result = Envelope(r.StdOut).GetProperty("result");
            Assert.Equal(path, result.GetProperty("path").GetString());
            return result;
        }

        foreach (string[] options in new string[][]
        {
            [], ["--follow"], ["--history", "2"], ["--history", "2", "--follow"],
            ["--line", "1"], ["--line", "1", "--history", "2"], ["--revision", "HEAD"],
        })
        {
            JsonElement result = Query(options);
            Assert.Equal(oid, result.GetProperty("sha").GetString());
            if (options.Contains("--history"))
            {
                JsonElement commit = Assert.Single(result.GetProperty("commits").EnumerateArray());
                Assert.Equal(oid, commit.GetProperty("sha").GetString());
            }
        }

        void AssertAttribution(JsonElement record)
        {
            Assert.Equal(oid, record.GetProperty("sha").GetString());
            Assert.Equal(path, record.GetProperty("original_path").GetString());
        }

        JsonElement range = Query("--lines", "1:1");
        Assert.Equal(head, range.GetProperty("revision").GetString());
        AssertAttribution(range.GetProperty("lines")[0]);
        JsonElement comparison = Query("--compare", "HEAD~1", "--lines", "1:1");
        Assert.Equal(oid, comparison.GetProperty("from_revision").GetString());
        Assert.Equal(head, comparison.GetProperty("to_revision").GetString());
        JsonElement change = comparison.GetProperty("changes")[0];
        Assert.Equal("unchanged", change.GetProperty("status").GetString());
        AssertAttribution(change.GetProperty("before"));
        AssertAttribution(change.GetProperty("after"));

        repo.Git("--literal-pathspecs", "rm", "--", path);
        repo.CommitStaged("delete target", null, null);
        string deletion = repo.RevParse("HEAD");
        repo.Commit(decoy, "updated\n", "later decoy");
        Assert.Equal(deletion, Query().GetProperty("sha").GetString());
        Assert.Equal(oid, Query("--history", "2").GetProperty("commits")[1].GetProperty("sha").GetString());
    }

    [UnixOnlyFact("Unix 支持含冒号和星号的文件名")]
    public void LiteralPath_MagicAndStarNeverSelectOtherFiles()
    {
        using var repo = new CliTests.TempRepo();
        const string name = ":(glob)foo*.txt";
        repo.Write(name, Secret + "\n");
        repo.Git("--literal-pathspecs", "add", "--", name);
        repo.CommitStaged("target", null, null);
        string oid = repo.RevParse("HEAD");
        repo.Commit("foo1.txt", "other\n", "decoy");
        CliTests.CliResult r = CliTests.RunInCwd(repo.Root, "--json", name);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Empty(r.StdErr);
        Assert.Equal(oid, Envelope(r.StdOut).GetProperty("result").GetProperty("sha").GetString());
        CliTests.CliResult missing = CliTests.RunInCwd(repo.Root, "--json", "foo*.txt");
        Assert.Equal(ExitCodes.NotFound, missing.Exit);
        Assert.Equal("no_history", Envelope(missing.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Lines_LiteralNames_SpaceUnicodeDashColonGlob()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("my file.txt", Secret + "\n", "space-subject");
        repo.Commit("中文.txt", Secret + "\n", "uni-subject");
        repo.Commit("-dash.txt", Secret + "\n", "dash-subject");
        repo.CommitBlob("star*.txt", Secret + "\n", "star-subject");
        repo.Commit("starX.txt", Secret + "\n", "other-subject");
        repo.CommitBlob("foo:bar", Secret + "\n", "colon-subject");
        repo.CommitBlob(":hidden.txt", Secret + "\n", "hidden-subject");

        AssertSubject(repo, ["--lines", "1:1", "my file.txt"], "space-subject");
        AssertSubject(repo, ["--lines", "1:1", "中文.txt"], "uni-subject");
        AssertSubject(repo, ["--lines", "1:1", "--", "-dash.txt"], "dash-subject");
        AssertSubject(repo, ["--lines", "1:1", "--", "star*.txt"], "star-subject");
        AssertSubject(repo, ["--lines", "1:1", "foo:bar"], "colon-subject");
        AssertSubject(repo, ["--lines", "1:1", ":hidden.txt"], "hidden-subject");
    }

    [UnixOnlyFact("反斜杠只在 Unix 上是文件名的一部分")]
    public void Lines_UnixBackslash_IsLiteralName()
    {
        using var repo = new CliTests.TempRepo();
        repo.CommitBlob("a\\b.txt", "slash\n", "slash-subject");
        CliTests.CliResult json = CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:1", "--", "a\\b.txt");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal("slash-subject", result.GetProperty("lines")[0].GetProperty("subject").GetString());
        Assert.Equal("a\\b.txt", result.GetProperty("lines")[0].GetProperty("original_path").GetString());
        Assert.DoesNotContain("slash\n", json.StdOut);
    }

    [Fact]
    public void Lines_LfAndCrlf_CountLinesByLf()
    {
        using var repo = new CliTests.TempRepo();
        repo.WriteBytes("lf.txt", "a\nb\n"u8.ToArray());
        repo.Git("add", "--", "lf.txt");
        repo.CommitStaged("lf", name: null, email: null);
        repo.WriteBytes("crlf.txt", "a\r\nb\r\n"u8.ToArray());
        repo.Git("add", "--", "crlf.txt");
        repo.CommitStaged("crlf", name: null, email: null);

        CliTests.CliResult lf = CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:2", "lf.txt");
        CliTests.CliResult crlf = CliTests.RunInCwd(repo.Root, "--json", "--lines", "1:2", "crlf.txt");
        Assert.Equal(ExitCodes.Ok, lf.Exit);
        Assert.Equal(ExitCodes.Ok, crlf.Exit);
        Assert.Equal(2, Envelope(lf.StdOut).GetProperty("result").GetProperty("lines").GetArrayLength());
        Assert.Equal(2, Envelope(crlf.StdOut).GetProperty("result").GetProperty("lines").GetArrayLength());
        Assert.Equal("lf", Envelope(lf.StdOut).GetProperty("result").GetProperty("lines")[0].GetProperty("subject").GetString());
        Assert.Equal("crlf", Envelope(crlf.StdOut).GetProperty("result").GetProperty("lines")[1].GetProperty("subject").GetString());
    }

    [Fact]
    public void Lines_OutputOverLimit_Exit3WithoutPartial()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("a.txt", new string('A', 8000) + Secret + "\n", "limit");
        CliTests.CliResult json = CliTests.RunInCwdLimited(repo.Root, 1024, "--json", "--lines", "1:1", "a.txt");
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("output_limit", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.DoesNotContain("\"lines\"", json.StdOut);
        AssertNoSecret(json);
    }

    [Fact]
    public void Revision_Follow_StillFindsRename()
    {
        using var repo = new CliTests.TempRepo();
        repo.Commit("old.txt", "v1\n", "add old");
        repo.Git("mv", "--", "old.txt", "new.txt");
        repo.CommitStaged("rename", name: null, email: null);
        repo.Commit("new.txt", "v2\n", "edit new");
        string head = repo.RevParse("HEAD^{commit}");
        CliTests.CliResult json = CliTests.RunInCwd(repo.Root, "--json", "--follow", "--revision", "HEAD", "new.txt");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.True(result.GetProperty("follow").GetBoolean());
        Assert.Equal(head, result.GetProperty("revision").GetString());
        Assert.Equal("edit new", result.GetProperty("subject").GetString());
        Assert.DoesNotContain("v2", json.StdOut);
    }

    private static void AssertSubject(CliTests.TempRepo repo, string[] args, string subject)
    {
        var all = new List<string> { "--json" };
        all.AddRange(args);
        CliTests.CliResult json = CliTests.RunInCwd(repo.Root, [.. all]);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.Equal(subject, Envelope(json.StdOut).GetProperty("result").GetProperty("lines")[0].GetProperty("subject").GetString());
        AssertNoSecret(json);
    }
}

/// <summary>xUnit 2：非 Unix 明确跳过。</summary>
public sealed class UnixOnlyFactAttribute : FactAttribute
{
    public UnixOnlyFactAttribute(string reason)
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = reason;
        }
    }
}
