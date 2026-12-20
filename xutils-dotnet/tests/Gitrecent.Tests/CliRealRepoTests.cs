using System.Text;
using System.Text.Json;
using Gitrecent;

namespace Gitrecent.Tests;

/// <summary>
/// 真实临时 Git 仓库上的回归：路径引用、字段分隔、编码、空仓与失败分类、pathspec 边界、
/// 目录分组只消费已选出的提交，以及只读副作用。期望值来自测试写入的路径与契约常量，
/// 不用待测解析器生成期望。
/// </summary>
public partial class CliTests
{
    private const string Sentinel = "secret-token-9f3a";

    [Fact]
    public void RealRepo_RenameDeleteUnicodeSpaceAndSpecialNames()
    {
        using var repo = new TempRepo();
        repo.Commit("docs/old.md", "old\n", "docs", date: "2020-01-01T00:00:00Z");
        repo.Commit("中文.txt", "你好\n", "add special");
        repo.Commit("src/a file.txt", "space\n", "add space");
        repo.Commit("it's.txt", "sq\n", "add apostrophe");
        repo.Commit("semi;name.txt", "semi\n", "add semi");
        repo.Commit("hash#name.txt", "hash\n", "add hash");
        repo.Commit("dollar$name.txt", "dollar\n", "add dollar");
        repo.Git("mv", "--", "src/a file.txt", "src/renamed file.txt");
        File.Delete(Path.Combine(repo.Root, "it's.txt"));
        repo.Git("add", "-A", "--");
        repo.Git("commit", "-m", "rename and delete");

        CliResult limited = Run("--json", "--group", "directory", "--limit", "1", "--no-color", repo.Root);
        Assert.Equal(0, limited.Exit);
        Assert.Equal("", limited.StdErr);
        JsonElement limitedResult = Envelope(limited.StdOut).GetProperty("result");
        Assert.Equal(1, limitedResult.GetProperty("commit_count").GetInt32());
        Assert.Equal("rename and delete", limitedResult.GetProperty("commits")[0].GetProperty("subject").GetString());
        string[] limitedFiles = FilePaths(limitedResult);
        Assert.Equal(
            new[] { "it's.txt", "src/renamed file.txt" }.OrderBy(p => p, StringComparer.Ordinal).ToArray(),
            limitedFiles.OrderBy(p => p, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("src/a file.txt", limitedFiles);
        Assert.DoesNotContain("docs/old.md", limitedFiles);
        Assert.DoesNotContain("中文.txt", limitedFiles);
        Dictionary<string, (int Files, int Commits)> limitedGroups = ReadGroups(limitedResult);
        Assert.Equal(2, limitedGroups.Count);
        Assert.Equal((1, 1), limitedGroups["_"]);
        Assert.Equal((1, 1), limitedGroups["src"]);
        Assert.False(limitedGroups.ContainsKey("docs"));

        CliResult all = Run("--json", "--group", "directory", "--limit", "20", repo.Root);
        Assert.Equal(0, all.Exit);
        JsonElement allResult = Envelope(all.StdOut).GetProperty("result");
        string[] allFiles = FilePaths(allResult);
        Assert.Contains("中文.txt", allFiles);
        Assert.Contains("src/a file.txt", allFiles);
        Assert.Contains("src/renamed file.txt", allFiles);
        Assert.Contains("it's.txt", allFiles);
        Assert.Contains("semi;name.txt", allFiles);
        Assert.Contains("hash#name.txt", allFiles);
        Assert.Contains("dollar$name.txt", allFiles);
        Assert.Contains("docs/old.md", allFiles);
        Assert.Equal(2, FileCommitCount(allResult, "it's.txt"));
        Assert.Equal(2, CommitTouches(allResult, "it's.txt"));
        Assert.Equal(1, CommitTouches(allResult, "src/renamed file.txt"));
        Assert.Equal(1, CommitTouches(allResult, "src/a file.txt"));
        Dictionary<string, (int Files, int Commits)> allGroups = ReadGroups(allResult);
        Assert.True(allGroups["docs"].Commits >= 1);
        Assert.True(allGroups["_"].Files >= 2);
        Assert.Equal("directory", allResult.GetProperty("group").GetString());
    }

    [Fact]
    public void QuotedIndexPaths_RoundTripThroughRealGit()
    {
        using var repo = new TempRepo();
        repo.Commit("docs/old.md", "old\n", "docs", date: "2020-01-01T00:00:00Z");
        string blob = repo.GitStdin(Encoding.UTF8.GetBytes("body"), "hash-object", "-w", "--stdin").Trim();
        string[] weird =
        [
            "qdir/a\"b.txt",
            "qdir/a\tb.txt",
            "qdir/a\nb.txt",
            "qdir/a\\b.txt",
            "qdir/a\u001fb.txt",
            "README.md",
        ];
        foreach (string path in weird)
        {
            TryIndex(repo, blob, path);
        }
        repo.Git("commit", "-m", "weird");

        string log = repo.GitCapture(
            "-c", "core.quotepath=false",
            "-c", "i18n.logOutputEncoding=utf-8",
            "log", "--pretty=format:" + GitLogParser.PrettyFormat, "--name-only", "-n", "1");
        Assert.Contains("\\037", log);
        Assert.Contains("\\\"", log);

        CliResult json = Run("--json", "--group", "directory", "--limit", "1", repo.Root);
        Assert.Equal(0, json.Exit);
        Assert.Equal("", json.StdErr);
        Assert.DoesNotContain(Sentinel, json.StdOut);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("commit_count").GetInt32());
        Assert.Equal(weird.OrderBy(p => p, StringComparer.Ordinal).ToArray(), FilePaths(result).OrderBy(p => p, StringComparer.Ordinal).ToArray());
        Dictionary<string, (int Files, int Commits)> groups = ReadGroups(result);
        Assert.Equal(2, groups.Count);
        Assert.Equal((5, 1), groups["qdir"]);
        Assert.Equal((1, 1), groups["_"]);
        Assert.False(groups.ContainsKey("docs"));
        Assert.False(groups.ContainsKey("\"qdir"));

        CliResult quiet = Run("-q", "--limit", "1", repo.Root);
        Assert.Equal(0, quiet.Exit);
        Assert.Equal("", quiet.StdErr);
        Assert.Contains("qdir/a\"b.txt", quiet.StdOut);
        Assert.DoesNotContain("\\037", quiet.StdOut);
        Assert.DoesNotContain("\\\"", quiet.StdOut);
    }

    [Fact]
    public void MixedUnicodeAndTabPath_RoundTripsFromRealGitLog()
    {
        using var repo = new TempRepo();
        string blob = repo.GitStdin(Encoding.UTF8.GetBytes("body"), "hash-object", "-w", "--stdin").Trim();
        string path = "中文\t.txt";
        TryIndex(repo, blob, path);
        repo.Git("commit", "-m", "mixed");
        string log = repo.GitCapture(
            "-c", "core.quotepath=false",
            "-c", "i18n.logOutputEncoding=utf-8",
            "log", "--name-only", "-n", "1", "--pretty=format:%s");
        Assert.Contains("\"中文\\t.txt\"", log);

        CliResult json = Run("--json", "--limit", "1", repo.Root);
        Assert.Equal(0, json.Exit);
        Assert.Equal("", json.StdErr);
        JsonElement commit = Envelope(json.StdOut).GetProperty("result").GetProperty("commits")[0];
        Assert.Equal(path, Assert.Single(commit.GetProperty("files").EnumerateArray()).GetString());
    }

    [Fact]
    public void DetachedHead_KeepsCommitAndOrdinaryUnicodeName()
    {
        using var repo = new TempRepo();
        repo.Commit("中文.txt", "你好\n", "主题");
        string sha = repo.ReadHeadSha();
        repo.Git("checkout", "--detach", sha);
        CliResult r = Run("--json", repo.Root, "--", "中文.txt");
        Assert.Equal(0, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(sha, result.GetProperty("head").GetString());
        Assert.Equal("HEAD", result.GetProperty("branch").GetString());
        Assert.Equal("主题", result.GetProperty("commits")[0].GetProperty("subject").GetString());
        Assert.Equal("中文.txt", result.GetProperty("commits")[0].GetProperty("files")[0].GetString());
    }

    [Fact]
    public void RealGitQuotedUnicode_ParsesToOriginalPath()
    {
        using var repo = new TempRepo();
        repo.Commit("中文.txt", "你好\n", "主题");
        string log = repo.GitCapture(
            "-c", "core.quotepath=true",
            "-c", "i18n.logOutputEncoding=utf-8",
            "log", "--pretty=format:" + GitLogParser.PrettyFormat, "--name-only", "-n", "1");
        Assert.Contains("\\344", log);
        ParsedCommit[] parsed = GitLogParser.Parse(log);
        Assert.Equal("中文.txt", Assert.Single(parsed).Files[0]);
        Assert.Equal("主题", parsed[0].Subject);
    }

    [Fact]
    public void LogOutputEncoding_Utf16ConfigStillDecodesUtf8()
    {
        using var repo = new TempRepo();
        repo.Git("config", "i18n.logOutputEncoding", "UTF-16");
        repo.Commit("中文.txt", "你好\n", "主题");
        CliResult json = Run("--json", repo.Root);
        Assert.Equal(0, json.Exit);
        Assert.Equal("", json.StdErr);
        JsonElement commit = Envelope(json.StdOut).GetProperty("result").GetProperty("commits")[0];
        Assert.Equal("主题", commit.GetProperty("subject").GetString());
        Assert.Equal("中文.txt", commit.GetProperty("files")[0].GetString());

        CliResult human = Run("--no-color", repo.Root);
        Assert.Equal(0, human.Exit);
        Assert.Contains("主题", human.StdOut);
        Assert.Contains("中文.txt", human.StdOut);
        Assert.DoesNotContain("\uFEFF", human.StdOut);
    }

    [Fact]
    public void AuthorAndSubject_WithUnitSeparator_RoundTrip()
    {
        using var repo = new TempRepo();
        repo.Git(
            "-c", "user.name=Ada\u001fLovelace",
            "-c", "user.email=ada@example.com",
            "commit", "--allow-empty", "-m", "sub\u001fject");
        CliResult r = Run("--json", repo.Root);
        Assert.Equal(0, r.Exit);
        JsonElement commit = Envelope(r.StdOut).GetProperty("result").GetProperty("commits")[0];
        Assert.Equal("Ada\u001fLovelace", commit.GetProperty("author_name").GetString());
        Assert.Equal("ada@example.com", commit.GetProperty("author_email").GetString());
        Assert.Equal("sub\u001fject", commit.GetProperty("subject").GetString());
        Assert.Equal("Ada\u001fLovelace", Envelope(r.StdOut).GetProperty("result").GetProperty("authors")[0].GetProperty("name").GetString());
    }

    [Fact]
    public void EmptyRepo_HeadNull_AndBrokenRepoIsNotEmpty()
    {
        using (var empty = new TempRepo())
        {
            CliResult r = Run("--json", empty.Root);
            Assert.Equal(0, r.Exit);
            Assert.Equal("", r.StdErr);
            JsonElement env = Envelope(r.StdOut);
            Assert.True(env.GetProperty("ok").GetBoolean());
            Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
            JsonElement result = env.GetProperty("result");
            Assert.Equal(JsonValueKind.Null, result.GetProperty("head").ValueKind);
            Assert.Equal(0, result.GetProperty("commit_count").GetInt32());
            Assert.Equal(0, result.GetProperty("files").GetArrayLength());
            Assert.Equal("master", result.GetProperty("branch").GetString());
        }

        using (var broken = new TempRepo())
        {
            broken.Commit("a.txt", "a\n", "one");
            File.WriteAllText(Path.Combine(broken.Root, ".git", "refs", "heads", "master"), "not-a-sha", Encoding.ASCII);
            CliResult r = RunWithSentinel("--json", broken.Root);
            Assert.Equal(1, r.Exit);
            AssertFailure(r, "git_failed");
            Assert.DoesNotContain("\"head\"", r.StdOut);
        }

        using (var brokenSibling = new TempRepo())
        {
            File.WriteAllText(
                Path.Combine(brokenSibling.Root, ".git", "refs", "heads", "main"),
                "not-a-sha\n",
                Encoding.ASCII);
            string listed = brokenSibling.GitCapture("for-each-ref");
            Assert.Contains("ignoring broken ref refs/heads/main", brokenSibling.LastStderr);
            Assert.Equal("", listed.Trim());
            CliResult r = Run("--json", brokenSibling.Root);
            Assert.Equal(1, r.Exit);
            AssertFailure(r, "git_failed");
            Assert.Equal(JsonValueKind.Null, Envelope(r.StdOut).GetProperty("result").ValueKind);
        }

        using (var missingObject = new TempRepo())
        {
            missingObject.Commit("a.txt", "a\n", "one");
            string sha = missingObject.ReadHeadSha();
            string objectPath = Path.Combine(missingObject.Root, ".git", "objects", sha[..2], sha[2..]);
            Assert.True(File.Exists(objectPath));
            File.SetAttributes(objectPath, FileAttributes.Normal);
            File.Delete(objectPath);
            CliResult r = RunWithSentinel("--json", missingObject.Root);
            Assert.Equal(1, r.Exit);
            AssertFailure(r, "git_failed");
            Assert.Contains("bad object", Envelope(r.StdOut).GetProperty("error").GetProperty("message").GetString());
        }
    }

    [Fact]
    public void BareRepo_IsNotARepo_NotEmptySuccess()
    {
        using var repo = new TempRepo();
        string bare = Path.Combine(Path.GetTempPath(), "gitrecent-bare-" + Guid.NewGuid().ToString("N"));
        repo.Git("init", "--bare", "-b", "master", bare);
        try
        {
            CliResult r = Run("--json", bare);
            Assert.Equal(4, r.Exit);
            AssertFailure(r, "not_a_repo");
        }
        finally
        {
            try { Directory.Delete(bare, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void PathspecAndDashBoundary_DaysSinceAndLimitRange()
    {
        using var repo = new TempRepo();
        repo.Commit("old.txt", "o\n", "old", date: "2020-06-01T00:00:00Z", name: "Bob", email: "bob@example.com");
        repo.Commit("my file.txt", "space\n", "spaced", date: "2026-06-01T00:00:00Z", name: "Ada Lovelace", email: "ada@example.com");
        repo.Commit("-dash.txt", "d\n", "dashed", name: "Ada Lovelace", email: "ada@example.com");
        string head = repo.ReadHeadSha();

        CliResult spaced = Run("--json", "--since", "2023-06-01 00:00:00", "--author", "Ada Lovelace", repo.Root, "--", "my file.txt");
        Assert.Equal(0, spaced.Exit);
        Assert.Equal("", spaced.StdErr);
        JsonElement spacedResult = Envelope(spaced.StdOut).GetProperty("result");
        Assert.Equal("2023-06-01 00:00:00", spacedResult.GetProperty("since").GetString());
        Assert.Equal("Ada Lovelace", spacedResult.GetProperty("author").GetString());
        Assert.Equal("my file.txt", spacedResult.GetProperty("paths")[0].GetString());
        Assert.Equal(1, spacedResult.GetProperty("commit_count").GetInt32());
        Assert.Equal("spaced", spacedResult.GetProperty("commits")[0].GetProperty("subject").GetString());
        Assert.Equal(head, spacedResult.GetProperty("head").GetString());

        CliResult dashAsPath = Run("--json", repo.Root, "--", "--limit");
        Assert.Equal(0, dashAsPath.Exit);
        JsonElement dashResult = Envelope(dashAsPath.StdOut).GetProperty("result");
        Assert.Equal("--limit", dashResult.GetProperty("paths")[0].GetString());
        Assert.Equal(0, dashResult.GetProperty("commit_count").GetInt32());
        Assert.Equal(head, dashResult.GetProperty("head").GetString());
        Assert.Equal(JsonValueKind.String, dashResult.GetProperty("head").ValueKind);

        CliResult dashFileBare = Run("--json", repo.Root, "-dash.txt");
        Assert.Equal(2, dashFileBare.Exit);
        Assert.Equal("", dashFileBare.StdErr);
        Assert.Equal("usage", Envelope(dashFileBare.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(dashFileBare.StdOut).GetProperty("result").ValueKind);

        CliResult dashFileHuman = Run("--no-color", repo.Root, "-dash.txt");
        Assert.Equal(2, dashFileHuman.Exit);
        Assert.Equal("", dashFileHuman.StdOut);
        Assert.Equal("gitrecent: unknown option '-dash.txt'\n用 gitrecent --help 查看仓库、路径和时间筛选用法。\n", dashFileHuman.StdErr);

        CliResult dashFile = RunInCwd(repo.Root, "--json", "--", "-dash.txt");
        Assert.Equal(0, dashFile.Exit);
        JsonElement dashFileResult = Envelope(dashFile.StdOut).GetProperty("result");
        Assert.Equal("-dash.txt", dashFileResult.GetProperty("paths")[0].GetString());
        Assert.Equal("dashed", dashFileResult.GetProperty("commits")[0].GetProperty("subject").GetString());

        CliResult emptyDash = Run("--json", repo.Root, "--");
        Assert.Equal(0, emptyDash.Exit);
        JsonElement emptyDashResult = Envelope(emptyDash.StdOut).GetProperty("result");
        Assert.Equal(0, emptyDashResult.GetProperty("paths").GetArrayLength());
        Assert.True(emptyDashResult.GetProperty("commit_count").GetInt32() >= 3);

        CliResult days = Run("--json", "--days", "1", repo.Root);
        Assert.Equal(0, days.Exit);
        JsonElement daysResult = Envelope(days.StdOut).GetProperty("result");
        Assert.Equal(1, daysResult.GetProperty("days").GetInt32());
        Assert.Equal(JsonValueKind.Null, daysResult.GetProperty("since").ValueKind);
        Assert.DoesNotContain("old", Subjects(daysResult));
        Assert.Contains("dashed", Subjects(daysResult));

        CliResult covered = Run("--json", "--days", "10000", repo.Root);
        Assert.Equal(0, covered.Exit);
        Assert.Contains("old", Subjects(Envelope(covered.StdOut).GetProperty("result")));

        CliResult wide = Run("--json", "--days", "36500", "--limit", "1000", repo.Root);
        Assert.Equal(0, wide.Exit);
        JsonElement wideResult = Envelope(wide.StdOut).GetProperty("result");
        Assert.Equal(36500, wideResult.GetProperty("days").GetInt32());
        Assert.Equal(1000, wideResult.GetProperty("limit").GetInt32());
        Assert.Equal(JsonValueKind.Null, wideResult.GetProperty("since").ValueKind);

        CliResult limitLow = Run("--json", "--limit", "1", repo.Root);
        Assert.Equal(0, limitLow.Exit);
        Assert.Equal(1, Envelope(limitLow.StdOut).GetProperty("result").GetProperty("commit_count").GetInt32());

        CliResult badLimit = Run("--limit", "1001", "--no-color");
        Assert.Equal(3, badLimit.Exit);
        Assert.Equal("", badLimit.StdOut);
        Assert.Equal("gitrecent: invalid --limit '1001' (expected 1-1000)\n请检查范围、时间、数量和路径；用 gitrecent --man 查看限制。\n", badLimit.StdErr);

        CliResult badDays = Run("--json", "--days", "36501");
        Assert.Equal(3, badDays.Exit);
        Assert.Equal("", badDays.StdErr);
        Assert.Equal("invalid_days", Envelope(badDays.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(badDays.StdOut).GetProperty("result").ValueKind);

        CliResult blankSince = Run("--json", "--since", " \t ");
        Assert.Equal(3, blankSince.Exit);
        Assert.Equal("invalid_since", Envelope(blankSince.StdOut).GetProperty("error").GetProperty("code").GetString());

        CliResult both = Run("--days", "7", "--since", "yesterday", "--no-color");
        Assert.Equal(2, both.Exit);
        Assert.Equal("", both.StdOut);
        Assert.Equal("gitrecent: --days and --since cannot be used together\n用 gitrecent --help 查看仓库、路径和时间筛选用法。\n", both.StdErr);
    }

    [Fact]
    public void SpawnArguments_KeepSpacesAndDoNotRunGitOnUsageErrors()
    {
        using var repo = new TempRepo();
        repo.Commit("my file.txt", "x\n", "one", name: "Ada Lovelace", email: "ada@example.com");
        string trace = Path.Combine(Path.GetTempPath(), "gitrecent-trace-" + Guid.NewGuid().ToString("N"));
        string? oldTrace = Environment.GetEnvironmentVariable("GIT_TRACE2_EVENT");
        string? oldSentinel = Environment.GetEnvironmentVariable("GITRECENT_SENTINEL");
        try
        {
            Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", trace);
            Environment.SetEnvironmentVariable("GITRECENT_SENTINEL", Sentinel);
            CliResult r = Run(
                "--json", "--limit", "3", "--since", "2 weeks ago", "--author", "Ada Lovelace",
                repo.Root, "--", "my file.txt");
            Assert.Equal(0, r.Exit);
            Assert.DoesNotContain(Sentinel, r.StdOut);
            Assert.DoesNotContain(Sentinel, r.StdErr);
            Assert.True(File.Exists(trace));
            string[][] argvs = ReadTraceArgv(trace);
            string[] log = argvs.First(a => a.Contains("log", StringComparer.Ordinal));
            AssertContiguous(log, "-c", "core.quotepath=false");
            AssertContiguous(log, "-c", "i18n.logOutputEncoding=utf-8");
            Assert.Contains("--pretty=format:" + GitLogParser.PrettyFormat, log);
            Assert.Contains("%x00", log.First(a => a.StartsWith("--pretty=format:", StringComparison.Ordinal)));
            AssertContiguous(log, "-n", "3");
            Assert.Contains("--since=2 weeks ago", log);
            Assert.Contains("--author=Ada Lovelace", log);
            AssertContiguous(log, "--", "my file.txt");
            Assert.DoesNotContain(Sentinel, string.Join("\n", log));

            File.Delete(trace);
            CliResult usage = Run("--days", "7", "--since", "yesterday", repo.Root);
            Assert.Equal(2, usage.Exit);
            Assert.False(File.Exists(trace));

            CliResult invalid = Run("--limit", "0", repo.Root);
            Assert.Equal(3, invalid.Exit);
            Assert.False(File.Exists(trace));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", oldTrace);
            Environment.SetEnvironmentVariable("GITRECENT_SENTINEL", oldSentinel);
            if (File.Exists(trace))
            {
                File.Delete(trace);
            }
        }
    }

    [Fact]
    public void SubdirectoryRepo_UsesTopLevelWithoutChangingSelection()
    {
        using var repo = new TempRepo();
        repo.Commit("src/a.cs", "a\n", "src file");
        repo.Commit("README.md", "r\n", "root file");
        string top = repo.GitCapture("rev-parse", "--show-toplevel").Trim();
        string sub = Path.Combine(repo.Root, "src");
        CliResult r = Run("--json", "--limit", "1", sub);
        Assert.Equal(0, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(top, result.GetProperty("repo").GetString());
        Assert.Equal(1, result.GetProperty("commit_count").GetInt32());
        Assert.Equal("root file", result.GetProperty("commits")[0].GetProperty("subject").GetString());
        Assert.Equal("README.md", result.GetProperty("files")[0].GetProperty("path").GetString());
    }

    [Fact]
    public void ReadOnly_DoesNotChangeHeadIndexOrWorktree()
    {
        using var repo = new TempRepo();
        repo.Commit("tracked.txt", "v1\n", "init");
        File.WriteAllText(Path.Combine(repo.Root, "tracked.txt"), "dirty\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(repo.Root, "staged.txt"), "s\n", new UTF8Encoding(false));
        repo.Git("add", "--", "staged.txt");
        File.WriteAllText(Path.Combine(repo.Root, "untracked.txt"), "u\n", new UTF8Encoding(false));

        string headPath = Path.Combine(repo.Root, ".git", "HEAD");
        string refPath = Path.Combine(repo.Root, ".git", "refs", "heads", "master");
        string indexPath = Path.Combine(repo.Root, ".git", "index");
        string headBefore = File.ReadAllText(headPath);
        string refBefore = File.ReadAllText(refPath);
        byte[] indexBefore = File.ReadAllBytes(indexPath);
        string dirtyBefore = File.ReadAllText(Path.Combine(repo.Root, "tracked.txt"));
        string stagedBefore = File.ReadAllText(Path.Combine(repo.Root, "staged.txt"));
        string untrackedBefore = File.ReadAllText(Path.Combine(repo.Root, "untracked.txt"));

        CliResult r = Run("--json", "--group", "directory", repo.Root);
        Assert.Equal(0, r.Exit);

        Assert.Equal(headBefore, File.ReadAllText(headPath));
        Assert.Equal(refBefore, File.ReadAllText(refPath));
        Assert.Equal(indexBefore, File.ReadAllBytes(indexPath));
        Assert.Equal(dirtyBefore, File.ReadAllText(Path.Combine(repo.Root, "tracked.txt")));
        Assert.Equal(stagedBefore, File.ReadAllText(Path.Combine(repo.Root, "staged.txt")));
        Assert.Equal(untrackedBefore, File.ReadAllText(Path.Combine(repo.Root, "untracked.txt")));
    }

    [Fact]
    public void Extensions_CaseDotfileAndCompoundSuffix()
    {
        using var repo = new TempRepo();
        repo.Commit("Src/File.CS", "a\n", "upper", name: "Ada", email: "ada@example.com");
        repo.Commit(".gitignore", "temp\n", "ignore", name: "Bea", email: "bea@example.com");
        repo.Commit("readme", "r\n", "plain", name: "Bea", email: "bea@example.com");
        repo.Commit("pkg/archive.tar.gz", "z\n", "archive", name: "Ada", email: "ada@example.com");
        repo.Commit("docs/guide.md", "m\n", "guide", name: "Cy", email: "cy@example.com");

        CliResult cs = Run("--json", "--extensions", ".CS,cs", repo.Root);
        Assert.Equal(0, cs.Exit);
        JsonElement csResult = Envelope(cs.StdOut).GetProperty("result");
        Assert.Equal([".cs"], Strings(csResult.GetProperty("extensions")));
        Assert.Equal(1, csResult.GetProperty("commit_count").GetInt32());
        Assert.Equal("upper", csResult.GetProperty("commits")[0].GetProperty("subject").GetString());
        Assert.Equal(["Src/File.CS"], Strings(csResult.GetProperty("commits")[0].GetProperty("files")));
        Assert.Equal("Ada", AssertSingleAuthor(csResult));
        Assert.Equal(["Src/File.CS"], FilePaths(csResult));
        Assert.Equal(repo.ReadHeadSha(), csResult.GetProperty("head").GetString());

        CliResult gz = Run("--json", "--extensions", "GZ", repo.Root);
        Assert.Equal(0, gz.Exit);
        JsonElement gzResult = Envelope(gz.StdOut).GetProperty("result");
        Assert.Equal([".gz"], Strings(gzResult.GetProperty("extensions")));
        Assert.Equal("archive", gzResult.GetProperty("commits")[0].GetProperty("subject").GetString());
        Assert.Equal(["pkg/archive.tar.gz"], FilePaths(gzResult));
        Assert.Equal(1, gzResult.GetProperty("author_count").GetInt32());

        CliResult none = Run("--json", "--extensions", "gitignore", repo.Root);
        Assert.Equal(0, none.Exit);
        JsonElement noneResult = Envelope(none.StdOut).GetProperty("result");
        Assert.Equal(0, noneResult.GetProperty("commit_count").GetInt32());
        Assert.Equal(0, noneResult.GetProperty("author_count").GetInt32());
        Assert.Equal(0, noneResult.GetProperty("file_count").GetInt32());
        Assert.Equal(0, noneResult.GetProperty("commits").GetArrayLength());
        Assert.Equal(0, noneResult.GetProperty("authors").GetArrayLength());
        Assert.Equal(0, noneResult.GetProperty("files").GetArrayLength());
        Assert.Equal([".gitignore"], Strings(noneResult.GetProperty("extensions")));
        Assert.Equal("master", noneResult.GetProperty("branch").GetString());
        Assert.False(string.IsNullOrEmpty(noneResult.GetProperty("repo").GetString()));
        Assert.Equal(repo.ReadHeadSha(), noneResult.GetProperty("head").GetString());
    }

    [Fact]
    public void Extensions_MixedCommitPathspecAndGroupUseOneFilteredSequence()
    {
        using var repo = new TempRepo();
        repo.Write("src/a.cs", "a\n");
        repo.Write("docs/b.md", "b\n");
        repo.Git("add", "--", "src/a.cs", "docs/b.md");
        repo.Git("-c", "user.name=Ada", "-c", "user.email=ada@example.com", "commit", "-m", "mixed");
        repo.Commit("src/c.md", "c\n", "src md", name: "Bea", email: "bea@example.com");
        repo.Commit("docs/d.cs", "d\n", "docs cs", name: "Cy", email: "cy@example.com");

        CliResult scoped = Run(
            "--json", "--extensions", "cs, md", "--group", "directory", repo.Root, "--", "src");
        Assert.Equal(0, scoped.Exit);
        JsonElement scopedResult = Envelope(scoped.StdOut).GetProperty("result");
        Assert.Equal([".cs", ".md"], Strings(scopedResult.GetProperty("extensions")));
        Assert.Equal(["src"], Strings(scopedResult.GetProperty("paths")));
        Assert.Equal(2, scopedResult.GetProperty("commit_count").GetInt32());
        Assert.Equal(["src/c.md"], Strings(scopedResult.GetProperty("commits")[0].GetProperty("files")));
        Assert.Equal(["src/a.cs"], Strings(scopedResult.GetProperty("commits")[1].GetProperty("files")));
        Assert.Equal(["src/a.cs", "src/c.md"], FilePaths(scopedResult).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(2, scopedResult.GetProperty("author_count").GetInt32());
        Assert.DoesNotContain("Cy", scopedResult.GetProperty("authors").EnumerateArray().Select(a => a.GetProperty("name").GetString()));
        JsonElement group = Assert.Single(scopedResult.GetProperty("groups").EnumerateArray());
        Assert.Equal("src", group.GetProperty("name").GetString());
        Assert.Equal(2, group.GetProperty("files").GetInt32());
        Assert.Equal(2, group.GetProperty("commits").GetInt32());
        Assert.Contains("directories\n", Run("--group", "directory", "--extensions", "cs,md", "--no-color", repo.Root, "--", "src").StdOut);

        CliResult all = Run("--json", "--extensions", ".cs,.md", "--group", "directory", repo.Root);
        Assert.Equal(0, all.Exit);
        JsonElement allResult = Envelope(all.StdOut).GetProperty("result");
        Assert.Equal(3, allResult.GetProperty("commit_count").GetInt32());
        Assert.Contains(allResult.GetProperty("groups").EnumerateArray(), g => g.GetProperty("name").GetString() == "docs" && g.GetProperty("files").GetInt32() == 2);
        Assert.Contains(allResult.GetProperty("groups").EnumerateArray(), g => g.GetProperty("name").GetString() == "src" && g.GetProperty("files").GetInt32() == 2);
        Assert.Contains("docs/b.md", FilePaths(allResult));
        Assert.Contains("docs/d.cs", FilePaths(allResult));
    }

    [Fact]
    public void Extensions_UnsetKeepsCommitsThatHaveNoFiles()
    {
        using var repo = new TempRepo();
        repo.Commit("keep.cs", "a\n", "base");
        repo.Git("checkout", "-b", "side");
        repo.Commit("side.md", "b\n", "side work");
        repo.Git("checkout", "master");
        repo.Git("merge", "--no-ff", "-m", "merge side", "side");

        CliResult plain = Run("--json", "--limit", "10", repo.Root);
        Assert.Equal(0, plain.Exit);
        JsonElement plainResult = Envelope(plain.StdOut).GetProperty("result");
        Assert.False(plainResult.TryGetProperty("extensions", out _));
        Assert.Equal(3, plainResult.GetProperty("commit_count").GetInt32());
        JsonElement merge = plainResult.GetProperty("commits").EnumerateArray().First(c => c.GetProperty("subject").GetString() == "merge side");
        Assert.Equal(0, merge.GetProperty("files").GetArrayLength());
        Assert.Contains("keep.cs", FilePaths(plainResult));
        Assert.Contains("side.md", FilePaths(plainResult));

        CliResult filtered = Run("--json", "--extensions", "cs", repo.Root);
        Assert.Equal(0, filtered.Exit);
        JsonElement filteredResult = Envelope(filtered.StdOut).GetProperty("result");
        Assert.Equal(1, filteredResult.GetProperty("commit_count").GetInt32());
        Assert.Equal("base", filteredResult.GetProperty("commits")[0].GetProperty("subject").GetString());
        Assert.Equal(["keep.cs"], FilePaths(filteredResult));
        Assert.Equal([".cs"], Strings(filteredResult.GetProperty("extensions")));
        Assert.Equal(plainResult.GetProperty("head").GetString(), filteredResult.GetProperty("head").GetString());
        Assert.Equal(plainResult.GetProperty("repo").GetString(), filteredResult.GetProperty("repo").GetString());
    }

    [Fact]
    public void Extensions_LimitRunsTheOriginalLogOnceAndDoesNotBackfill()
    {
        using var repo = new TempRepo();
        repo.Commit("old.cs", "a\n", "old cs", name: "Ada", email: "ada@example.com");
        repo.Commit("new.md", "b\n", "new md", name: "Bea", email: "bea@example.com");
        string trace = Path.Combine(Path.GetTempPath(), "gitrecent-ext-" + Guid.NewGuid().ToString("N"));
        string? oldTrace = Environment.GetEnvironmentVariable("GIT_TRACE2_EVENT");
        try
        {
            Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", trace);
            CliResult narrow = Run("--json", "--limit", "1", "--extensions", "cs", repo.Root);
            Assert.Equal(0, narrow.Exit);
            JsonElement narrowResult = Envelope(narrow.StdOut).GetProperty("result");
            Assert.Equal(0, narrowResult.GetProperty("commit_count").GetInt32());
            Assert.Equal(0, narrowResult.GetProperty("commits").GetArrayLength());
            Assert.Equal(1, narrowResult.GetProperty("limit").GetInt32());
            Assert.Equal(repo.ReadHeadSha(), narrowResult.GetProperty("head").GetString());
            Assert.Equal(1, CountLogStarts(trace));
            string[] log = ReadTraceArgv(trace).First(a => a.Contains("log", StringComparer.Ordinal));
            AssertContiguous(log, "-n", "1");
            Assert.Contains("--name-only", log);
            Assert.DoesNotContain(log, a => a.Contains("extension", StringComparison.OrdinalIgnoreCase));

            File.Delete(trace);
            CliResult wider = Run("--json", "--limit", "2", "--extensions", "cs", repo.Root);
            Assert.Equal(0, wider.Exit);
            JsonElement widerResult = Envelope(wider.StdOut).GetProperty("result");
            Assert.Equal(1, widerResult.GetProperty("commit_count").GetInt32());
            Assert.Equal("old cs", widerResult.GetProperty("commits")[0].GetProperty("subject").GetString());
            Assert.Equal("old.cs", widerResult.GetProperty("commits")[0].GetProperty("files")[0].GetString());
            Assert.Equal(1, CountLogStarts(trace));
            string[] widerLog = ReadTraceArgv(trace).First(a => a.Contains("log", StringComparer.Ordinal));
            AssertContiguous(widerLog, "-n", "2");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", oldTrace);
            if (File.Exists(trace))
            {
                File.Delete(trace);
            }
        }
    }

    [Fact]
    public void Extensions_InvalidValuesDoNotSpawnGit()
    {
        using var repo = new TempRepo();
        repo.Commit("a.cs", "a\n", "one");
        string trace = Path.Combine(Path.GetTempPath(), "gitrecent-bad-ext-" + Guid.NewGuid().ToString("N"));
        string? oldTrace = Environment.GetEnvironmentVariable("GIT_TRACE2_EVENT");
        try
        {
            Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", trace);
            string[] bad =
            [
                "", " ", ",", "cs,", "cs,,md", ".", "..", ".tar.gz", "tar.gz",
                "a/b", "a\\b", "*.cs", "cs*", "a?b", "[cs]",
            ];
            foreach (string csv in bad)
            {
                if (File.Exists(trace))
                {
                    File.Delete(trace);
                }
                CliResult r = Run("--json", "--extensions", csv, repo.Root);
                Assert.Equal(3, r.Exit);
                Assert.Equal("invalid_extensions", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
                Assert.Equal(JsonValueKind.Null, Envelope(r.StdOut).GetProperty("result").ValueKind);
                Assert.False(File.Exists(trace));
            }

            CliResult human = Run("--extensions", "tar.gz", "--no-color", repo.Root);
            Assert.Equal(3, human.Exit);
            Assert.Equal("", human.StdOut);
            Assert.Equal("gitrecent: invalid --extensions (expected comma-separated extensions like cs,.md)\n请检查范围、时间、数量和路径；用 gitrecent --man 查看限制。\n", human.StdErr);
            Assert.False(File.Exists(trace));

            CliResult missing = Run("--extensions");
            Assert.Equal(2, missing.Exit);
            Assert.Equal("", missing.StdOut);
            Assert.Contains("extensions", missing.StdErr, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(trace));

            CliResult missingJson = Run("--json", "--extensions");
            Assert.Equal(2, missingJson.Exit);
            Assert.Equal("usage", Envelope(missingJson.StdOut).GetProperty("error").GetProperty("code").GetString());
            Assert.Empty(missingJson.StdErr);
            Assert.False(File.Exists(trace));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_TRACE2_EVENT", oldTrace);
            if (File.Exists(trace))
            {
                File.Delete(trace);
            }
        }
    }

    private static string[] Strings(JsonElement array)
        => array.EnumerateArray().Select(e => e.GetString() ?? "").ToArray();

    private static string AssertSingleAuthor(JsonElement result)
    {
        Assert.Equal(1, result.GetProperty("author_count").GetInt32());
        return result.GetProperty("authors")[0].GetProperty("name").GetString() ?? "";
    }

    private static int CountLogStarts(string tracePath)
    {
        if (!File.Exists(tracePath))
        {
            return 0;
        }
        int count = 0;
        foreach (string line in File.ReadAllLines(tracePath))
        {
            if (line.Length == 0)
            {
                continue;
            }
            using JsonDocument doc = JsonDocument.Parse(line);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("event", out JsonElement ev) || ev.GetString() != "start")
            {
                continue;
            }
            if (!root.TryGetProperty("argv", out JsonElement argv))
            {
                continue;
            }
            if (argv.EnumerateArray().Any(a => a.GetString() == "log"))
            {
                count++;
            }
        }
        return count;
    }

    private static void TryIndex(TempRepo repo, string blob, string path)
    {
        try
        {
            repo.Git(
                "-c", "core.protectNTFS=false",
                "-c", "core.protectHFS=false",
                "update-index", "--add", "--cacheinfo", $"100644,{blob},{path}");
        }
        catch (InvalidOperationException e)
        {
            throw Xunit.Sdk.SkipException.ForSkip(
                "本机 Git 拒绝将该路径写入索引，引用路径用例未在此平台验证: " + DescribePath(path) + " (" + FirstLine(e.Message) + ")");
        }
    }

    private static string DescribePath(string path)
    {
        var sb = new StringBuilder();
        foreach (char c in path)
        {
            if (c is >= ' ' and <= '~' && c != '"')
            {
                sb.Append(c);
            }
            else
            {
                sb.Append("\\u");
                sb.Append(((int)c).ToString("X4"));
            }
        }
        return sb.ToString();
    }

    private static string FirstLine(string text)
    {
        int cut = text.IndexOf('\n');
        string line = cut < 0 ? text : text[..cut];
        return line.Length > 180 ? line[..180] : line;
    }

    private static string[] FilePaths(JsonElement result)
    {
        var list = new List<string>();
        foreach (JsonElement file in result.GetProperty("files").EnumerateArray())
        {
            list.Add(file.GetProperty("path").GetString() ?? "");
        }
        return [.. list];
    }

    private static int FileCommitCount(JsonElement result, string path)
    {
        foreach (JsonElement file in result.GetProperty("files").EnumerateArray())
        {
            if (file.GetProperty("path").GetString() == path)
            {
                return file.GetProperty("commits").GetInt32();
            }
        }
        return 0;
    }

    private static int CommitTouches(JsonElement result, string path)
    {
        int n = 0;
        foreach (JsonElement commit in result.GetProperty("commits").EnumerateArray())
        {
            foreach (JsonElement file in commit.GetProperty("files").EnumerateArray())
            {
                if (file.GetString() == path)
                {
                    n++;
                    break;
                }
            }
        }
        return n;
    }

    private static void AssertFailure(CliResult r, string code)
    {
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.Equal(code, env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("gitrecent", env.GetProperty("tool").GetString());
        Assert.Equal("0.11.0", env.GetProperty("version").GetString());
        Assert.DoesNotContain(Sentinel, r.StdOut);
        Assert.DoesNotContain(Sentinel, r.StdErr);
        Assert.Equal("", r.StdErr);
    }

    private static CliResult RunWithSentinel(params string[] args)
    {
        string? old = Environment.GetEnvironmentVariable("GITRECENT_SENTINEL");
        Environment.SetEnvironmentVariable("GITRECENT_SENTINEL", Sentinel);
        try
        {
            return Run(args);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GITRECENT_SENTINEL", old);
        }
    }

    private static string[][] ReadTraceArgv(string tracePath)
    {
        var list = new List<string[]>();
        foreach (string line in File.ReadAllLines(tracePath))
        {
            if (line.Length == 0)
            {
                continue;
            }
            using JsonDocument doc = JsonDocument.Parse(line);
            if (!doc.RootElement.TryGetProperty("argv", out JsonElement argv) || argv.ValueKind != JsonValueKind.Array)
            {
                continue;
            }
            list.Add(argv.EnumerateArray().Select(e => e.GetString() ?? "").ToArray());
        }
        return [.. list];
    }

    private static void AssertContiguous(string[] argv, params string[] expected)
    {
        for (int i = 0; i <= argv.Length - expected.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < expected.Length; j++)
            {
                if (!string.Equals(argv[i + j], expected[j], StringComparison.Ordinal))
                {
                    match = false;
                    break;
                }
            }
            if (match)
            {
                return;
            }
        }
        Assert.Fail("argv 缺少连续参数: " + string.Join(" | ", expected));
    }
}
