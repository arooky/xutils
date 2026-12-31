using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Gitwhy;

namespace Gitwhy.Tests;

/// <summary>
/// 命令级测试（conventions §6：覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// Console 重定向为进程级共享状态，全部用例经全局锁串行执行。
/// Git 是 I/O：涉及仓库的用例在临时真实 git 仓库上跑，不把 git log 当纯函数。
/// </summary>
public class CliTests
{
    private static readonly Lock Gate = new();

    internal sealed record CliResult(int Exit, string StdOut, string StdErr);

    internal static CliResult Run(params string[] args) => RunCore(null, args, outputLimit: null);

    internal static CliResult RunInCwd(string cwd, params string[] args) => RunCore(cwd, args, outputLimit: null);

    internal static CliResult RunInCwdLimited(string cwd, long outputLimit, params string[] args)
        => RunCore(cwd, args, outputLimit);

    private static CliResult RunCore(string? cwd, string[] args, long? outputLimit)
    {
        lock (Gate)
        {
            string? oldCwd = cwd is null ? null : Environment.CurrentDirectory;
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            Action<ProcessStartInfo>? oldHook = GitProcess.TestEnvironmentHook;
            long oldLimit = GitProcess.CombinedOutputLimit;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
                GitProcess.TestEnvironmentHook = GitTestIsolation.ApplyQuery;
                if (outputLimit is long limit)
                {
                    GitProcess.CombinedOutputLimit = limit;
                }

                if (cwd is not null) Environment.CurrentDirectory = cwd;
                Console.SetOut(outWriter);
                Console.SetError(errWriter);
                int exit = Program.Run(args);
                return new CliResult(
                    exit,
                    outWriter.ToString().ReplaceLineEndings("\n"),
                    errWriter.ToString().ReplaceLineEndings("\n"));
            }
            finally
            {
                GitProcess.TestEnvironmentHook = oldHook;
                GitProcess.CombinedOutputLimit = oldLimit;
                Console.SetOut(oldOut);
                Console.SetError(oldErr);
                if (oldCwd is not null) Environment.CurrentDirectory = oldCwd;
            }
        }
    }

    private static JsonElement Envelope(string stdout)
    {
        using JsonDocument doc = JsonDocument.Parse(stdout);
        return doc.RootElement.Clone();
    }

    internal sealed class TempRepo : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("gitwhy-test-").FullName;

        private readonly string _home;
        private readonly string _template;
        private readonly string _hooks;

        public TempRepo(string? objectFormat = null)
        {
            _home = Path.Combine(Root, ".home");
            _template = Path.Combine(Root, ".template");
            _hooks = Path.Combine(Root, ".hooks");
            Directory.CreateDirectory(_home);
            Directory.CreateDirectory(_template);
            Directory.CreateDirectory(_hooks);
            if (objectFormat is null)
            {
                Git("init", "-b", "master");
            }
            else
            {
                Git("init", "--object-format=" + objectFormat, "-b", "master");
            }

            Git("config", "user.name", GitTestIsolation.AuthorName);
            Git("config", "user.email", GitTestIsolation.AuthorEmail);
            Git("config", "commit.gpgsign", "false");
            Git("config", "tag.gpgsign", "false");
            Git("config", "core.autocrlf", "false");
            Git("config", "core.safecrlf", "false");
            Git("config", "core.hooksPath", _hooks);
            Git("config", "advice.detachedHead", "false");
        }

        public void Write(string relative, string content)
        {
            string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        public void WriteBytes(string relative, byte[] content)
        {
            string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllBytes(path, content);
        }

        public void Commit(string relative, string content, string message, string? name = null, string? email = null)
        {
            Write(relative, content);
            Git("add", "--", relative.Replace('/', Path.DirectorySeparatorChar));
            CommitStaged(message, name, email);
        }

        public void CommitBytes(string relative, byte[] content, string message)
        {
            WriteBytes(relative, content);
            Git("add", "--", relative.Replace('/', Path.DirectorySeparatorChar));
            CommitStaged(message, name: null, email: null);
        }

        public void CommitStaged(string message, string? name, string? email)
            => RunGit(["commit", "-m", message], stdin: null, name, email);

        /// <summary>把内容直接写入索引。用于当前文件系统存不下的字面路径（如冒号）。</summary>
        public void CommitBlob(string gitPath, string content, string message, string? name = null, string? email = null, string mode = "100644")
        {
            string oid = RunGit(["hash-object", "-w", "--stdin"], content, name, email).Trim();
            RunGit(
                ["-c", "core.protectNTFS=false", "-c", "core.protectHFS=false", "update-index", "--add", "--cacheinfo", mode + "," + oid + "," + gitPath],
                stdin: null,
                name,
                email);
            CommitStaged(message, name, email);
        }

        public string RevParse(string revision)
            => RunGit(["rev-parse", "--verify", "--end-of-options", revision], stdin: null, name: null, email: null).Trim();

        public string Git(params string[] args) => RunGit(args, stdin: null, name: null, email: null);

        private string RunGit(IReadOnlyList<string> args, string? stdin, string? name, string? email)
        {
            var psi = new ProcessStartInfo("git")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            GitTestIsolation.Apply(
                psi,
                _home,
                _template,
                name ?? GitTestIsolation.AuthorName,
                email ?? GitTestIsolation.AuthorEmail,
                GitTestIsolation.When);
            psi.ArgumentList.Add("-C");
            psi.ArgumentList.Add(Root);
            foreach (string arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            using var process = new Process { StartInfo = psi };
            try
            {
                process.Start();
            }
            catch (Exception e)
            {
                throw new InvalidOperationException("git executable not found; gitwhy tests require git on PATH", e);
            }

            if (stdin is not null)
            {
                process.StandardInput.Write(stdin);
            }

            process.StandardInput.Close();
            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"git {string.Join(' ', args)} failed ({process.ExitCode}): {stderr} {stdout}");
            }

            return stdout;
        }

        public string LogPretty(bool follow, string pretty, string pathspec)
        {
            var args = new List<string> { "log" };
            if (follow)
            {
                args.Add("--follow");
            }

            args.Add("-1");
            args.Add("--pretty=format:" + pretty);
            args.Add("--");
            args.Add(pathspec);
            return Git([.. args]).ReplaceLineEndings("\n").TrimEnd('\n');
        }

        public string LogHistory(int n, string pretty, string pathspec, bool follow = false)
        {
            var args = new List<string> { "log" };
            if (follow)
            {
                args.Add("--follow");
            }

            args.Add("-" + n);
            args.Add("--pretty=tformat:" + pretty);
            args.Add("--");
            args.Add(pathspec);
            return Git([.. args]).ReplaceLineEndings("\n").TrimEnd('\n');
        }

        public string LogLineHistory(int line, int n, string pretty, string pathspec)
        {
            return Git(
                    "log",
                    "-L",
                    $"{line},{line}:{pathspec}",
                    "-" + n,
                    "--pretty=tformat:" + pretty,
                    "-s")
                .ReplaceLineEndings("\n")
                .TrimEnd('\n');
        }

        public string BlamePorcelain(int line, string pathspec)
        {
            return Git("blame", "-L", $"{line},{line}", "--porcelain", "--", pathspec)
                .ReplaceLineEndings("\n");
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Theory]
    [InlineData("-V")]
    [InlineData("--version")]
    public void Version_PrintsToolAndSemver(string flag)
    {
        CliResult r = Run(flag);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("gitwhy 0.9.1\n", r.StdOut);
    }

    [Theory]
    [InlineData("gitwhy README.md")]
    [InlineData("gitwhy --json README.md")]
    [InlineData("gitwhy --follow README.md")]
    [InlineData("gitwhy --line 1 README.md")]
    [InlineData("gitwhy --lines 1:1 README.md")]
    [InlineData("gitwhy --line 1 README.md --show-files")]
    [InlineData("gitwhy README.md --show-files")]
    [InlineData("gitwhy --history 2 README.md")]
    [InlineData("gitwhy --lines 1:2 README.md")]
    [InlineData("gitwhy --revision HEAD --line 1 README.md")]
    [InlineData("gitwhy --compare HEAD~1 --lines 1:2 README.md")]
    public void Help_ContainsExamples(string expectedExample)
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("gitwhy", r.StdOut);
        Assert.Contains("示例:", r.StdOut);
        string[] firstLines = r.StdOut.Split('\n').Take(15).Select(line => line.Trim()).ToArray();
        Assert.Contains("示例:", firstLines);
        Assert.Contains("gitwhy README.md", firstLines);
        Assert.Contains(expectedExample, r.StdOut);
    }

    [Fact]
    public void Help_ContainsTaskOptions()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("--completion", r.StdOut);
        Assert.DoesNotContain("退出码:", r.StdOut);
        CliResult man = Run("--man");
        Assert.Equal(0, man.Exit);
        Assert.Contains("124  超时", man.StdOut);
    }

    /// <summary>示例即契约：gitwhy README.md</summary>
    [Fact]
    public void Example_GitwhyReadme_PrintsLastChange()
    {
        using var repo = new TempRepo();
        repo.Commit("README.md", "hello\n", "init readme");
        CliResult r = RunInCwd(repo.Root, "README.md");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("README.md", r.StdOut);
        Assert.Contains("Tester", r.StdOut);
        Assert.Contains("init readme", r.StdOut);
        Assert.Contains("commit", r.StdOut);
        Assert.DoesNotContain("insertions", r.StdOut);
        Assert.DoesNotContain("revision", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    /// <summary>示例即契约：gitwhy --json README.md</summary>
    [Fact]
    public void Example_GitwhyJsonReadme_WritesEnvelope()
    {
        using var repo = new TempRepo();
        repo.Commit("README.md", "hello\n", "init readme");
        CliResult r = RunInCwd(repo.Root, "--json", "README.md");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("gitwhy", env.GetProperty("tool").GetString());
        Assert.Equal("0.9.1", env.GetProperty("version").GetString());
        Assert.Equal("gitwhy", env.GetProperty("command").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
        JsonElement result = env.GetProperty("result");
        Assert.Equal("README.md", result.GetProperty("path").GetString());
        Assert.Equal("init readme", result.GetProperty("subject").GetString());
        Assert.Equal("Tester", result.GetProperty("author_name").GetString());
        Assert.False(string.IsNullOrEmpty(result.GetProperty("sha").GetString()));
        Assert.Equal(7, result.GetProperty("short_sha").GetString()!.Length);
        Assert.Equal(JsonValueKind.Number, result.GetProperty("insertions").ValueKind);
        Assert.False(result.GetProperty("follow").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("line").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("history").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("commits").ValueKind);
        Assert.False(result.TryGetProperty("revision", out _));
    }

    /// <summary>示例即契约：gitwhy --follow README.md</summary>
    [Fact]
    public void Example_GitwhyFollowReadme_PrintsLastChange()
    {
        using var repo = new TempRepo();
        repo.Commit("README.md", "hello\n", "init readme");
        CliResult r = RunInCwd(repo.Root, "--follow", "README.md");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("README.md", r.StdOut);
        Assert.Contains("Tester", r.StdOut);
        Assert.Contains("init readme", r.StdOut);
        Assert.Contains("commit", r.StdOut);
        Assert.DoesNotContain("follow", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void Follow_RenamedFile_MatchesGitLogFollow()
    {
        using var repo = new TempRepo();
        repo.Commit("old-name.txt", "v1\n", "add old");
        repo.Git("mv", "old-name.txt", "new-name.txt");
        repo.CommitStaged("rename to new", name: null, email: null);
        repo.Commit("new-name.txt", "v2\n", "edit after rename");

        string expectedSha = repo.LogPretty(follow: true, "%H", "new-name.txt");
        string expectedSubject = repo.LogPretty(follow: true, "%s", "new-name.txt");
        CliResult r = RunInCwd(repo.Root, "--json", "--follow", "new-name.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.True(result.GetProperty("follow").GetBoolean());
        Assert.Equal(expectedSha, result.GetProperty("sha").GetString());
        Assert.Equal(expectedSubject, result.GetProperty("subject").GetString());
        Assert.Equal("edit after rename", result.GetProperty("subject").GetString());
    }

    [Fact]
    public void Follow_DefaultOmitsFollow_MatchesGitLogWithoutFollow()
    {
        using var repo = new TempRepo();
        repo.Commit("old-name.txt", "v1\n", "add old");
        repo.Git("mv", "old-name.txt", "new-name.txt");
        repo.CommitStaged("rename to new", name: null, email: null);
        repo.Commit("new-name.txt", "v2\n", "edit after rename");

        string expectedSha = repo.LogPretty(follow: false, "%H", "old-name.txt");
        CliResult without = RunInCwd(repo.Root, "--json", "old-name.txt");
        Assert.Equal(ExitCodes.Ok, without.Exit);
        JsonElement result = Envelope(without.StdOut).GetProperty("result");
        Assert.False(result.GetProperty("follow").GetBoolean());
        Assert.Equal(expectedSha, result.GetProperty("sha").GetString());
        Assert.Equal("rename to new", result.GetProperty("subject").GetString());
    }

    [Fact]
    public void LastChange_NotFirstCommit()
    {
        using var repo = new TempRepo();
        repo.Commit("README.md", "one\n", "first");
        repo.Commit("README.md", "two\n", "second");
        CliResult r = RunInCwd(repo.Root, "--json", "README.md");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("second", Envelope(r.StdOut).GetProperty("result").GetProperty("subject").GetString());
    }

    [Fact]
    public void Stat_PrintsInsertionsAndDeletions()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "line1\nline2\n", "add");
        CliResult r = RunInCwd(repo.Root, "--stat", "--no-color", "a.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("insertions", r.StdOut);
        Assert.Contains("deletions", r.StdOut);
        Assert.Contains("2", r.StdOut);
    }

    [Fact]
    public void Verbose_PrintsEmailAndFullIso()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "x\n", "one");
        CliResult r = RunInCwd(repo.Root, "-v", "--no-color", "a.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("tester@example.com", r.StdOut);
        Assert.Contains("T", r.StdOut);
        Assert.Contains("insertions", r.StdOut);
    }

    [Fact]
    public void Quiet_PrintsShortShaOnly()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "x\n", "one");
        CliResult r = RunInCwd(repo.Root, "-q", "a.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        string sha = r.StdOut.TrimEnd('\n');
        Assert.Equal(7, sha.Length);
        Assert.DoesNotContain("path", r.StdOut);
        Assert.DoesNotContain('\n', sha);
    }

    [Fact]
    public void QuietOverridesVerbose()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "x\n", "one");
        CliResult r = RunInCwd(repo.Root, "-q", "-v", "a.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.DoesNotContain("tester@example.com", r.StdOut);
        Assert.Equal(7, r.StdOut.TrimEnd('\n').Length);
    }

    [Fact]
    public void UnicodeFilename_RoundTrips()
    {
        using var repo = new TempRepo();
        repo.Commit("中文.txt", "你好\n", "unicode");
        CliResult r = RunInCwd(repo.Root, "--json", "中文.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("中文.txt", Envelope(r.StdOut).GetProperty("result").GetProperty("path").GetString());
        Assert.Equal("unicode", Envelope(r.StdOut).GetProperty("result").GetProperty("subject").GetString());
    }

    /// <summary>
    /// 仓库把 log 输出设成非 UTF-8 时，log / blame 仍应按 UTF-8 取回作者与主题。
    /// 只写临时仓库的本地配置，不碰全局 Git 配置，也不使用业务仓库。
    /// </summary>
    [Fact]
    public void NonUtf8LogOutputEncoding_KeepsAuthorAndSubject()
    {
        const string author = "李雷";
        const string subject = "主题：说明";
        using var repo = new TempRepo();
        repo.Git("config", "i18n.logOutputEncoding", "GBK");
        repo.Commit("note.txt", "hello\n", subject, author, "lilei@example.com");

        AssertNoReplacement(repo, ["--no-color", "note.txt"], ["--json", "note.txt"], history: false);
        AssertNoReplacement(repo, ["--no-color", "--line", "1", "note.txt"], ["--json", "--line", "1", "note.txt"], history: false);
        AssertNoReplacement(repo, ["--no-color", "--history", "1", "note.txt"], ["--json", "--history", "1", "note.txt"], history: true);
        AssertNoReplacement(
            repo,
            ["--no-color", "--history", "1", "--line", "1", "note.txt"],
            ["--json", "--history", "1", "--line", "1", "note.txt"],
            history: true);

        void AssertNoReplacement(TempRepo target, string[] humanArgs, string[] jsonArgs, bool history)
        {
            CliResult human = RunInCwd(target.Root, humanArgs);
            CliResult json = RunInCwd(target.Root, jsonArgs);
            Assert.Equal(ExitCodes.Ok, human.Exit);
            Assert.Equal(ExitCodes.Ok, json.Exit);
            Assert.Empty(human.StdErr);
            Assert.Empty(json.StdErr);
            Assert.DoesNotContain("\uFFFD", human.StdOut);
            Assert.DoesNotContain("\uFFFD", json.StdOut);
            Assert.Contains(author, human.StdOut);
            Assert.Contains(subject, human.StdOut);
            JsonElement result = Envelope(json.StdOut).GetProperty("result");
            Assert.Equal(author, result.GetProperty("author_name").GetString());
            Assert.Equal(subject, result.GetProperty("subject").GetString());
            if (!history)
            {
                return;
            }

            JsonElement commit = result.GetProperty("commits")[0];
            Assert.Equal(author, commit.GetProperty("author_name").GetString());
            Assert.Equal(subject, commit.GetProperty("subject").GetString());
        }
    }

    [Fact]
    public void WindowsSlashAndBackslash_SameFile()
    {
        using var repo = new TempRepo();
        repo.Commit("sub/cfg.txt", "x\n", "cfg");
        CliResult slash = RunInCwd(repo.Root, "sub/cfg.txt");
        Assert.Equal(ExitCodes.Ok, slash.Exit);
        Assert.Contains("cfg", slash.StdOut);
        Assert.DoesNotContain("cfg.txt", slash.StdErr);
    }

    /// <summary>反斜杠只在 Windows 上是分隔符；其他平台跳过，避免空返回冒充已验证。</summary>
    [WindowsOnlyFact("反斜杠路径分隔符仅 Windows 适用")]
    public void WindowsBackslash_SameFile()
    {
        using var repo = new TempRepo();
        repo.Commit("sub/cfg.txt", "x\n", "cfg");
        CliResult backslash = RunInCwd(repo.Root, @"sub\cfg.txt");
        Assert.Equal(ExitCodes.Ok, backslash.Exit);
        Assert.Contains("cfg", backslash.StdOut);
        Assert.Empty(backslash.StdErr);
    }

    [Fact]
    public void BinaryFile_NullStatInJson()
    {
        using var repo = new TempRepo();
        repo.CommitBytes("blob.bin", [0x00, 0x01, 0x02, 0xff], "binary");
        CliResult r = RunInCwd(repo.Root, "--json", "blob.bin");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(JsonValueKind.Null, result.GetProperty("insertions").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("deletions").ValueKind);
    }

    [Fact]
    public void UntrackedFile_NoHistoryExit4()
    {
        using var repo = new TempRepo();
        repo.Commit("tracked.txt", "x\n", "init");
        repo.Write("untracked.txt", "nope\n");
        CliResult r = RunInCwd(repo.Root, "--json", "untracked.txt");
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("no_history", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void EmptyRepo_NoHistoryExit4()
    {
        using var repo = new TempRepo();
        CliResult r = RunInCwd(repo.Root, "README.md");
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Contains("no commit history", r.StdErr);
    }

    [Fact]
    public void DeletedPath_StillFindsLastCommit()
    {
        using var repo = new TempRepo();
        repo.Commit("gone.txt", "bye\n", "add gone");
        repo.Git("rm", "--", "gone.txt");
        repo.CommitStaged("remove gone", name: null, email: null);
        CliResult r = RunInCwd(repo.Root, "--json", "gone.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("remove gone", Envelope(r.StdOut).GetProperty("result").GetProperty("subject").GetString());
    }

    [Fact]
    public void DirectoryPathspec_LastTouch()
    {
        using var repo = new TempRepo();
        repo.Commit("dir/a.txt", "a\n", "add dir");
        CliResult r = RunInCwd(repo.Root, "--json", "dir");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("add dir", Envelope(r.StdOut).GetProperty("result").GetProperty("subject").GetString());
    }

    [Fact]
    public void PlainDirectory_NotARepo()
    {
        string dir = Directory.CreateTempSubdirectory("gitwhy-plain-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "x.txt"), "x");
            CliResult r = RunInCwd(dir, "--json", "x.txt");
            Assert.Equal(ExitCodes.NotFound, r.Exit);
            JsonElement env = Envelope(r.StdOut);
            Assert.Equal("not_a_repo", env.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void WhitespacePath_Exit3()
    {
        CliResult r = Run(" ");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("invalid path", r.StdErr);
    }

    [Fact]
    public void MissingArg_Exit2()
    {
        CliResult r = Run();
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("gitwhy:", r.StdErr);
    }

    [Fact]
    public void ExtraArgs_Exit2()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "1\n", "one");
        CliResult r = RunInCwd(repo.Root, "a.txt", "extra");
        Assert.Equal(ExitCodes.Usage, r.Exit);
    }

    [Fact]
    public void UnknownFlag_Exit2()
    {
        CliResult r = Run("--no-such-flag");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("gitwhy:", r.StdErr);
    }

    [Fact]
    public void NoColor_ErrorHasNoAnsi()
    {
        string dir = Directory.CreateTempSubdirectory("gitwhy-plain-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "x.txt"), "x");
            CliResult r = RunInCwd(dir, "--no-color", "x.txt");
            Assert.Equal(ExitCodes.NotFound, r.Exit);
            Assert.DoesNotContain("\e[", r.StdErr);
            Assert.StartsWith("gitwhy:", r.StdErr);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    [Fact]
    public void DualTrack_ShareSubject()
    {
        using var repo = new TempRepo();
        repo.Commit("shared.txt", "s\n", "same-subject");
        CliResult human = RunInCwd(repo.Root, "--no-color", "shared.txt");
        CliResult json = RunInCwd(repo.Root, "--json", "shared.txt");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.Contains("same-subject", human.StdOut);
        Assert.Equal(
            "same-subject",
            Envelope(json.StdOut).GetProperty("result").GetProperty("subject").GetString());
        string shortSha = Envelope(json.StdOut).GetProperty("result").GetProperty("short_sha").GetString()!;
        Assert.Contains(shortSha, human.StdOut);
    }

    /// <summary>示例即契约：gitwhy --line 1 README.md</summary>
    [Fact]
    public void Example_GitwhyLineReadme_PrintsLineAndLastChange()
    {
        using var repo = new TempRepo();
        repo.Commit("README.md", "hello\n", "init readme");
        CliResult r = RunInCwd(repo.Root, "--line", "1", "README.md");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("README.md", r.StdOut);
        Assert.Contains("line", r.StdOut);
        Assert.Contains("1", r.StdOut);
        Assert.Contains("Tester", r.StdOut);
        Assert.Contains("init readme", r.StdOut);
        Assert.DoesNotContain("hello", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void Line_MatchesGitBlamePorcelain()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "first\n", "add first");
        repo.Commit("a.txt", "first\nsecond\n", "add second");

        string porcelain = repo.BlamePorcelain(1, "a.txt");
        ParsedChange? expected = GitBlameParser.Parse(porcelain);
        Assert.NotNull(expected);

        CliResult r = RunInCwd(repo.Root, "--json", "--line", "1", "a.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("line").GetInt32());
        Assert.False(result.GetProperty("follow").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("insertions").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("deletions").ValueKind);
        Assert.Equal(expected.Sha, result.GetProperty("sha").GetString());
        Assert.Equal(expected.AuthorName, result.GetProperty("author_name").GetString());
        Assert.Equal(expected.Subject, result.GetProperty("subject").GetString());
        Assert.Equal("add first", result.GetProperty("subject").GetString());
    }

    [Fact]
    public void Line_DifferentLines_DifferentCommits()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "first\n", "add first");
        repo.Commit("a.txt", "first\nsecond\n", "add second");

        CliResult line1 = RunInCwd(repo.Root, "--json", "--line", "1", "a.txt");
        CliResult line2 = RunInCwd(repo.Root, "--json", "--line", "2", "a.txt");
        Assert.Equal(ExitCodes.Ok, line1.Exit);
        Assert.Equal(ExitCodes.Ok, line2.Exit);
        Assert.Equal("add first", Envelope(line1.StdOut).GetProperty("result").GetProperty("subject").GetString());
        Assert.Equal("add second", Envelope(line2.StdOut).GetProperty("result").GetProperty("subject").GetString());
        Assert.NotEqual(
            Envelope(line1.StdOut).GetProperty("result").GetProperty("sha").GetString(),
            Envelope(line2.StdOut).GetProperty("result").GetProperty("sha").GetString());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("foo")]
    [InlineData("1.5")]
    [InlineData(" ")]
    public void Line_IllegalN_Exit3(string n)
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "x\n", "one");
        CliResult r = RunInCwd(repo.Root, "--json", "--line", n, "a.txt");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_line", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void Line_MissingValue_Exit2()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "x\n", "one");
        CliResult r = RunInCwd(repo.Root, "--line");
        Assert.Equal(ExitCodes.Usage, r.Exit);
    }

    [Fact]
    public void Line_WithFollow_Exit2()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "x\n", "one");
        CliResult r = RunInCwd(repo.Root, "--json", "--line", "1", "--follow", "a.txt");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("usage", env.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Line_OutOfRange_Exit3()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "only\n", "one");
        CliResult r = RunInCwd(repo.Root, "--json", "--line", "99", "a.txt");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("invalid_line", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Line_Directory_Exit3()
    {
        using var repo = new TempRepo();
        repo.Commit("dir/a.txt", "a\n", "add dir");
        CliResult r = RunInCwd(repo.Root, "--json", "--line", "1", "dir");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("invalid_path", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void Line_DefaultOmitsLineRow_JsonLineNull()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "x\n", "one");
        CliResult human = RunInCwd(repo.Root, "--no-color", "a.txt");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.DoesNotContain("line", human.StdOut);
        CliResult json = RunInCwd(repo.Root, "--json", "a.txt");
        Assert.Equal(JsonValueKind.Null, Envelope(json.StdOut).GetProperty("result").GetProperty("line").ValueKind);
    }

    /// <summary>示例即契约：gitwhy --history 2 README.md</summary>
    [Fact]
    public void Example_GitwhyHistory2Readme_PrintsTwoChanges()
    {
        using var repo = new TempRepo();
        repo.Commit("README.md", "one\n", "first");
        repo.Commit("README.md", "two\n", "second");
        CliResult r = RunInCwd(repo.Root, "--no-color", "--history", "2", "README.md");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        string[] lines = r.StdOut.TrimEnd('\n').Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.Contains("second", lines[0]);
        Assert.Contains("first", lines[1]);
        Assert.DoesNotContain("path", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void History_JsonCommitsMatchGitLogN()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "one\n", "first");
        repo.Commit("a.txt", "two\n", "second");
        repo.Commit("a.txt", "three\n", "third");

        string expected = repo.LogHistory(2, "%H\n%s", "a.txt");
        string[] expectedLines = expected.Split('\n');
        Assert.Equal(4, expectedLines.Length);

        CliResult r = RunInCwd(repo.Root, "--json", "--history", "2", "a.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(2, result.GetProperty("history").GetInt32());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("line").ValueKind);
        JsonElement commits = result.GetProperty("commits");
        Assert.Equal(2, commits.GetArrayLength());
        Assert.Equal(expectedLines[0], commits[0].GetProperty("sha").GetString());
        Assert.Equal(expectedLines[1], commits[0].GetProperty("subject").GetString());
        Assert.Equal(expectedLines[2], commits[1].GetProperty("sha").GetString());
        Assert.Equal(expectedLines[3], commits[1].GetProperty("subject").GetString());
        Assert.Equal(commits[0].GetProperty("sha").GetString(), result.GetProperty("sha").GetString());
        Assert.Equal("third", result.GetProperty("subject").GetString());
    }

    [Fact]
    public void History_DefaultCountIsTen()
    {
        using var repo = new TempRepo();
        for (int i = 1; i <= 12; i++)
        {
            repo.Commit("a.txt", i + "\n", "c" + i);
        }

        CliResult r = RunInCwd(repo.Root, "--json", "--history", "a.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(10, result.GetProperty("history").GetInt32());
        Assert.Equal(10, result.GetProperty("commits").GetArrayLength());
        Assert.Equal("c12", result.GetProperty("subject").GetString());
    }

    [Fact]
    public void History_FewerThanN_ReturnsAll()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "one\n", "only");
        CliResult r = RunInCwd(repo.Root, "--json", "--history", "5", "a.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(5, result.GetProperty("history").GetInt32());
        Assert.Equal(1, result.GetProperty("commits").GetArrayLength());
    }

    [Fact]
    public void History_DoesNotChangeDefaultLastCommit()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "one\n", "first");
        repo.Commit("a.txt", "two\n", "second");
        CliResult r = RunInCwd(repo.Root, "--json", "a.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal("second", result.GetProperty("subject").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("history").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("commits").ValueKind);
        CliResult human = RunInCwd(repo.Root, "--no-color", "a.txt");
        Assert.Contains("path", human.StdOut);
        Assert.Contains("commit", human.StdOut);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("foo")]
    [InlineData("1.5")]
    public void History_IllegalN_Exit3(string n)
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "x\n", "one");
        CliResult r = RunInCwd(repo.Root, "--json", "--history=" + n, "a.txt");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_history", env.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void History_NegativeEqualsForm_Exit3()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "x\n", "one");
        CliResult r = RunInCwd(repo.Root, "--json", "--history=-1", "a.txt");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("invalid_history", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void History_WithFollow_MatchesGitLogFollowN()
    {
        using var repo = new TempRepo();
        repo.Commit("old-name.txt", "v1\n", "add old");
        repo.Git("mv", "old-name.txt", "new-name.txt");
        repo.CommitStaged("rename to new", name: null, email: null);
        repo.Commit("new-name.txt", "v2\n", "edit after rename");

        string expected = repo.LogHistory(2, "%H", "new-name.txt", follow: true);
        string[] shas = expected.Split('\n');
        CliResult r = RunInCwd(repo.Root, "--json", "--history", "2", "--follow", "new-name.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.True(result.GetProperty("follow").GetBoolean());
        Assert.Equal(2, result.GetProperty("commits").GetArrayLength());
        Assert.Equal(shas[0], result.GetProperty("commits")[0].GetProperty("sha").GetString());
        Assert.Equal(shas[1], result.GetProperty("commits")[1].GetProperty("sha").GetString());
    }

    [Fact]
    public void History_WithLine_MatchesGitLogL()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "keep\n", "add keep");
        repo.Commit("a.txt", "keep\nchanged\n", "add changed");
        repo.Commit("a.txt", "keep\nedited\n", "edit line2");

        string expected = repo.LogLineHistory(2, 5, "%H\n%s", "a.txt");
        string[] expectedLines = expected.Split('\n');
        CliResult r = RunInCwd(repo.Root, "--json", "--history", "5", "--line", "2", "a.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(2, result.GetProperty("line").GetInt32());
        Assert.Equal(5, result.GetProperty("history").GetInt32());
        JsonElement commits = result.GetProperty("commits");
        Assert.True(commits.GetArrayLength() >= 1);
        Assert.Equal(expectedLines[0], commits[0].GetProperty("sha").GetString());
        Assert.Equal(expectedLines[1], commits[0].GetProperty("subject").GetString());
        Assert.Equal(JsonValueKind.Null, commits[0].GetProperty("insertions").ValueKind);
    }

    [Fact]
    public void History_Quiet_OneShortShaPerLine()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "one\n", "first");
        repo.Commit("a.txt", "two\n", "second");
        CliResult r = RunInCwd(repo.Root, "-q", "--history", "2", "a.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        string[] lines = r.StdOut.TrimEnd('\n').Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.Equal(7, lines[0].Length);
        Assert.Equal(7, lines[1].Length);
        Assert.DoesNotContain("Tester", r.StdOut);
    }

    [Fact]
    public void History_DefaultOmitsHistoryFields()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "x\n", "one");
        CliResult json = RunInCwd(repo.Root, "--json", "a.txt");
        Assert.Equal(JsonValueKind.Null, Envelope(json.StdOut).GetProperty("result").GetProperty("history").ValueKind);
        Assert.Equal(JsonValueKind.Null, Envelope(json.StdOut).GetProperty("result").GetProperty("commits").ValueKind);
    }

    /// <summary>
    /// <c>--</c> 之后以 <c>-</c> 开头的路径是 pathspec，不是未知选项。
    /// 期望来自本次提交的字面消息与 <c>git rev-parse</c>，不用 gitwhy 解析器生成。
    /// </summary>
    [Fact]
    public void EndOfOptions_DashPath_ReturnsLastCommitWithoutEchoingSource()
    {
        const string name = "-synthetic-path";
        const string secret = "SOURCE-LINE-MUST-NOT-ECHO-7f3a";
        const string message = "track dash path";
        using var repo = new TempRepo();
        repo.Commit(name, secret + "\n", message);
        string head = repo.Git("rev-parse", "HEAD").Trim();
        string status = repo.Git("status", "--porcelain");

        CliResult json = RunInCwd(repo.Root, "--json", "--", name);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.Equal("", json.StdErr);
        Assert.Contains("\"ok\":true", json.StdOut);
        Assert.Contains("\"path\":\"-synthetic-path\"", json.StdOut);
        Assert.Contains("\"subject\":\"track dash path\"", json.StdOut);
        Assert.Contains("\"error\":null", json.StdOut);
        AssertNoSecret(json, secret);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(name, result.GetProperty("path").GetString());
        Assert.Equal(message, result.GetProperty("subject").GetString());
        Assert.Equal(head, result.GetProperty("sha").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("line").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("history").ValueKind);
        Assert.False(result.GetProperty("follow").GetBoolean());

        CliResult human = RunInCwd(repo.Root, "--no-color", "--", name);
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Equal("", human.StdErr);
        Assert.Contains("path       -synthetic-path\n", human.StdOut);
        Assert.Contains("message    track dash path\n", human.StdOut);
        AssertNoSecret(human, secret);
        AssertRepoUntouched(repo, head, status);
        Assert.Equal(secret + "\n", File.ReadAllText(Path.Combine(repo.Root, name)));
    }

    [Fact]
    public void DashPath_WithoutEndOfOptions_IsUsage()
    {
        const string name = "-synthetic-path";
        const string secret = "SOURCE-LINE-MUST-NOT-ECHO-7f3a";
        using var repo = new TempRepo();
        repo.Commit(name, secret + "\n", "track dash path");
        string head = repo.Git("rev-parse", "HEAD").Trim();
        string status = repo.Git("status", "--porcelain");

        CliResult r = RunInCwd(repo.Root, "--json", name);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        AssertNoSecret(r, secret);
        Assert.DoesNotContain("\"ok\":true", r.StdOut);
        if (r.StdOut.TrimStart().StartsWith('{'))
        {
            JsonElement env = Envelope(r.StdOut);
            Assert.False(env.GetProperty("ok").GetBoolean());
            Assert.Equal("usage", env.GetProperty("error").GetProperty("code").GetString());
            Assert.Contains("unknown option", env.GetProperty("error").GetProperty("message").GetString());
        }
        else
        {
            Assert.Contains("gitwhy:", r.StdErr);
        }

        AssertRepoUntouched(repo, head, status);
    }

    [Fact]
    public void DotSlashDashPath_ReturnsLastCommit()
    {
        const string name = "-synthetic-path";
        const string secret = "SOURCE-LINE-MUST-NOT-ECHO-7f3a";
        using var repo = new TempRepo();
        repo.Commit(name, secret + "\n", "track dash path");
        CliResult r = RunInCwd(repo.Root, "--json", "./" + name);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("", r.StdErr);
        Assert.Equal("./" + name, Envelope(r.StdOut).GetProperty("result").GetProperty("path").GetString());
        Assert.Equal("track dash path", Envelope(r.StdOut).GetProperty("result").GetProperty("subject").GetString());
        AssertNoSecret(r, secret);
    }

    [Fact]
    public void EndOfOptions_MissingDashPath_IsNoHistoryNotUsage()
    {
        using var repo = new TempRepo();
        repo.Commit("tracked.txt", "x\n", "init");
        CliResult r = RunInCwd(repo.Root, "--json", "--", "-not-in-history");
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal("", r.StdErr);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("no_history", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.DoesNotContain("unknown option", r.StdOut);
    }

    [Fact]
    public void EndOfOptions_HistoryDoesNotSwallowDashPath()
    {
        const string name = "-synthetic-path";
        const string secret = "SOURCE-LINE-MUST-NOT-ECHO-7f3a";
        using var repo = new TempRepo();
        repo.Commit(name, secret + "\n", "only dash");
        string head = repo.Git("rev-parse", "HEAD").Trim();

        CliResult r = RunInCwd(repo.Root, "--json", "--history", "--", name);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("", r.StdErr);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(name, result.GetProperty("path").GetString());
        Assert.Equal(10, result.GetProperty("history").GetInt32());
        Assert.Equal(1, result.GetProperty("commits").GetArrayLength());
        Assert.Equal("only dash", result.GetProperty("subject").GetString());
        Assert.Equal(head, result.GetProperty("sha").GetString());
        AssertNoSecret(r, secret);

        CliResult bare = RunInCwd(repo.Root, "--json", "--history", name);
        Assert.Equal(ExitCodes.Usage, bare.Exit);
        AssertNoSecret(bare, secret);
        Assert.DoesNotContain("\"ok\":true", bare.StdOut);
    }

    [Fact]
    public void EndOfOptions_LineDoesNotEchoSource()
    {
        const string name = "-synthetic-path";
        const string secret = "SOURCE-LINE-MUST-NOT-ECHO-7f3a";
        using var repo = new TempRepo();
        repo.Commit(name, secret + "\n", "blame dash");
        string head = repo.Git("rev-parse", "HEAD").Trim();

        CliResult ok = RunInCwd(repo.Root, "--json", "--line", "1", "--", name);
        Assert.Equal(ExitCodes.Ok, ok.Exit);
        Assert.Equal("", ok.StdErr);
        JsonElement result = Envelope(ok.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("line").GetInt32());
        Assert.Equal("blame dash", result.GetProperty("subject").GetString());
        Assert.Equal(head, result.GetProperty("sha").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("insertions").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("deletions").ValueKind);
        AssertNoSecret(ok, secret);

        CliResult human = RunInCwd(repo.Root, "--no-color", "--line", "1", "--", name);
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Contains("line       1\n", human.StdOut);
        AssertNoSecret(human, secret);

        CliResult illegal = RunInCwd(repo.Root, "--json", "--line", "0", "--", name);
        Assert.Equal(ExitCodes.InvalidInput, illegal.Exit);
        Assert.Equal("invalid_line", Envelope(illegal.StdOut).GetProperty("error").GetProperty("code").GetString());
        AssertNoSecret(illegal, secret);

        CliResult range = RunInCwd(repo.Root, "--json", "--line", "99", "--", name);
        Assert.Equal(ExitCodes.InvalidInput, range.Exit);
        Assert.Equal("invalid_line", Envelope(range.StdOut).GetProperty("error").GetProperty("code").GetString());
        AssertNoSecret(range, secret);
        Assert.DoesNotContain(secret, range.StdOut);
        Assert.DoesNotContain(secret, range.StdErr);
    }

    [Fact]
    public void EndOfOptions_LineAndFollow_IsUsageNotUnknownOption()
    {
        const string name = "-synthetic-path";
        const string secret = "SOURCE-LINE-MUST-NOT-ECHO-7f3a";
        using var repo = new TempRepo();
        repo.Commit(name, secret + "\n", "blame dash");
        CliResult r = RunInCwd(repo.Root, "--json", "--line", "1", "--follow", "--", name);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        JsonElement error = Envelope(r.StdOut).GetProperty("error");
        Assert.Equal("usage", error.GetProperty("code").GetString());
        Assert.Contains("cannot be combined", error.GetProperty("message").GetString());
        Assert.DoesNotContain("unknown option", r.StdOut);
        AssertNoSecret(r, secret);
    }

    [Fact]
    public void EndOfOptions_DeletedDashPath_StillFindsCommit()
    {
        const string name = "-synthetic-path";
        const string secret = "SOURCE-LINE-MUST-NOT-ECHO-7f3a";
        using var repo = new TempRepo();
        repo.Commit(name, secret + "\n", "add dash");
        repo.Git("rm", "--", name);
        repo.CommitStaged("remove dash", name: null, email: null);
        string head = repo.Git("rev-parse", "HEAD").Trim();
        string status = repo.Git("status", "--porcelain");

        CliResult r = RunInCwd(repo.Root, "--json", "--", name);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("", r.StdErr);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal("remove dash", result.GetProperty("subject").GetString());
        Assert.Equal(head, result.GetProperty("sha").GetString());
        Assert.Equal(name, result.GetProperty("path").GetString());
        AssertNoSecret(r, secret);
        AssertRepoUntouched(repo, head, status);
    }

    [Fact]
    public void EndOfOptions_FollowRenamedDashPath_MatchesHead()
    {
        const string secret = "SOURCE-LINE-MUST-NOT-ECHO-7f3a";
        using var repo = new TempRepo();
        repo.Commit("old.txt", "v1\n", "add old");
        repo.Git("mv", "--", "old.txt", "-new.txt");
        repo.CommitStaged("rename to dash", name: null, email: null);
        repo.Commit("-new.txt", secret + "\n", "edit dash");
        string head = repo.Git("rev-parse", "HEAD").Trim();

        CliResult followed = RunInCwd(repo.Root, "--json", "--follow", "--", "-new.txt");
        Assert.Equal(ExitCodes.Ok, followed.Exit);
        JsonElement result = Envelope(followed.StdOut).GetProperty("result");
        Assert.True(result.GetProperty("follow").GetBoolean());
        Assert.Equal("edit dash", result.GetProperty("subject").GetString());
        Assert.Equal(head, result.GetProperty("sha").GetString());
        Assert.Equal("-new.txt", result.GetProperty("path").GetString());
        AssertNoSecret(followed, secret);

        CliResult oldPath = RunInCwd(repo.Root, "--json", "old.txt");
        Assert.Equal(ExitCodes.Ok, oldPath.Exit);
        Assert.Equal("rename to dash", Envelope(oldPath.StdOut).GetProperty("result").GetProperty("subject").GetString());
    }

    [Fact]
    public void EndOfOptions_HistoryAndLine_DoesNotEchoSource()
    {
        const string name = "-synthetic-path";
        const string secret = "SOURCE-LINE-MUST-NOT-ECHO-7f3a";
        using var repo = new TempRepo();
        repo.Commit(name, secret + "\n", "line hist");
        CliResult r = RunInCwd(repo.Root, "--json", "--history", "2", "--line", "1", "--", name);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("line").GetInt32());
        Assert.Equal(2, result.GetProperty("history").GetInt32());
        Assert.Equal("line hist", result.GetProperty("subject").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("commits")[0].GetProperty("insertions").ValueKind);
        AssertNoSecret(r, secret);
    }

    [Fact]
    public void UnknownFlag_StillUsageBesideDashPath()
    {
        const string secret = "SOURCE-LINE-MUST-NOT-ECHO-7f3a";
        using var repo = new TempRepo();
        repo.Commit("-synthetic-path", secret + "\n", "track dash path");
        CliResult r = RunInCwd(repo.Root, "--json", "--no-such-flag", "--", "-synthetic-path");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.DoesNotContain("\"ok\":true", r.StdOut);
        AssertNoSecret(r, secret);
        Assert.Contains("gitwhy:", r.StdErr);
    }

    [Fact]
    public void LoneDash_IsPathNotUnknownOption()
    {
        using var repo = new TempRepo();
        repo.Commit("tracked.txt", "x\n", "init");
        CliResult r = RunInCwd(repo.Root, "--json", "-");
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal("no_history", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.DoesNotContain("unknown option", r.StdOut);
    }

    private static void DeleteTempDir(string dir)
    {
        if (string.Equals(Environment.CurrentDirectory, dir, StringComparison.OrdinalIgnoreCase))
        {
            Environment.CurrentDirectory = Path.GetTempPath();
        }

        for (int i = 0; i < 8; i++)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }

                return;
            }
            catch (IOException) when (i < 7)
            {
                Thread.Sleep(50 * (i + 1));
            }
            catch (UnauthorizedAccessException) when (i < 7)
            {
                Thread.Sleep(50 * (i + 1));
            }
        }
    }

    private static void AssertNoSecret(CliResult result, string secret)
    {
        Assert.DoesNotContain(secret, result.StdOut);
        Assert.DoesNotContain(secret, result.StdErr);
    }

    private static void AssertRepoUntouched(TempRepo repo, string head, string status)
    {
        Assert.Equal(head, repo.Git("rev-parse", "HEAD").Trim());
        Assert.Equal(status, repo.Git("status", "--porcelain"));
    }
}

/// <summary>xUnit 2：发现期写入 Skip，非 Windows 明确跳过而不是提前 return。</summary>
public sealed class WindowsOnlyFactAttribute : FactAttribute
{
    public WindowsOnlyFactAttribute(string reason)
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = reason;
        }
    }
}
