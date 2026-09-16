using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Gitrecent;

namespace Gitrecent.Tests;

/// <summary>
/// 命令级测试（conventions §6：覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// Console 重定向为进程级共享状态，全部用例经全局锁串行执行。
/// Git 是 I/O：涉及仓库的用例在临时真实 git 仓库上跑，不把 git log 当纯函数。
/// </summary>
public class CliTests
{
    private static readonly Lock Gate = new();

    private sealed record CliResult(int Exit, string StdOut, string StdErr);

    private static CliResult Run(params string[] args) => RunCore(null, args);

    private static CliResult RunInCwd(string cwd, params string[] args) => RunCore(cwd, args);

    private static CliResult RunCore(string? cwd, string[] args)
    {
        lock (Gate)
        {
            string? oldCwd = cwd is null ? null : Environment.CurrentDirectory;
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
                if (cwd is not null) Environment.CurrentDirectory = cwd;
                Console.SetOut(outWriter);
                Console.SetError(errWriter);
                int exit = Program.Main(args);
                return new CliResult(
                    exit,
                    outWriter.ToString().ReplaceLineEndings("\n"),
                    errWriter.ToString().ReplaceLineEndings("\n"));
            }
            finally
            {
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

    private sealed class TempRepo : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("gitrecent-test-").FullName;

        public TempRepo()
        {
            Git("init", "-b", "master");
            Git("config", "user.name", "Tester");
            Git("config", "user.email", "tester@example.com");
            Git("config", "commit.gpgsign", "false");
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

        public void Commit(string relative, string content, string message, string? name = null, string? email = null)
        {
            Write(relative, content);
            Git("add", "--", relative.Replace('/', Path.DirectorySeparatorChar));
            var args = new List<string>();
            if (name is not null)
            {
                args.Add("-c");
                args.Add("user.name=" + name);
            }
            if (email is not null)
            {
                args.Add("-c");
                args.Add("user.email=" + email);
            }
            args.Add("commit");
            args.Add("-m");
            args.Add(message);
            Git([.. args]);
        }

        public void Git(params string[] args)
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
                throw new InvalidOperationException("git executable not found; gitrecent tests require git on PATH", e);
            }
            process.StandardInput.Close();
            string stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"git {string.Join(' ', args)} failed ({process.ExitCode}): {stderr}");
            }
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
        Assert.Equal("gitrecent 0.1.0\n", r.StdOut);
    }

    [Theory]
    [InlineData("gitrecent                     当前目录所在仓库的近期摘要")]
    [InlineData("gitrecent --days 7 --json     近 7 天变更的机器轨摘要")]
    public void Help_ContainsExamples(string expectedExample)
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("gitrecent", r.StdOut);
        Assert.Contains("示例:", r.StdOut);
        Assert.Contains(expectedExample, r.StdOut);
    }

    [Fact]
    public void Help_ContainsExitCodeTable()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("退出码:", r.StdOut);
        Assert.Contains("1    git 子进程失败", r.StdOut);
        Assert.Contains("2    用法错误", r.StdOut);
        Assert.Contains("4    资源不存在", r.StdOut);
        Assert.Contains("124  超时", r.StdOut);
    }

    /// <summary>示例即契约：gitrecent</summary>
    [Fact]
    public void Example_Gitrecent_SummarizesCwdRepo()
    {
        using var repo = new TempRepo();
        repo.Commit("README.md", "hello\n", "init");
        CliResult r = RunInCwd(repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("commits    1", r.StdOut);
        Assert.Contains("authors    1", r.StdOut);
        Assert.Contains("files      1", r.StdOut);
        Assert.Contains("README.md", r.StdOut);
        Assert.Contains("init", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    /// <summary>示例即契约：gitrecent --days 7 --json</summary>
    [Fact]
    public void Example_DaysJson_WritesEnvelope()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "x\n", "add a");
        CliResult r = RunInCwd(repo.Root, "--days", "7", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("gitrecent", env.GetProperty("tool").GetString());
        Assert.Equal("0.1.0", env.GetProperty("version").GetString());
        Assert.Equal("gitrecent", env.GetProperty("command").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
        JsonElement result = env.GetProperty("result");
        Assert.Equal(7, result.GetProperty("days").GetInt32());
        Assert.Equal(10, result.GetProperty("limit").GetInt32());
        Assert.True(result.GetProperty("commit_count").GetInt32() >= 1);
        Assert.Equal("add a", result.GetProperty("commits")[0].GetProperty("subject").GetString());
        Assert.Equal("a.txt", result.GetProperty("commits")[0].GetProperty("files")[0].GetString());
    }

    [Fact]
    public void EmptyRepo_SucceedsWithNullHead()
    {
        using var repo = new TempRepo();
        CliResult r = Run("--json", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(JsonValueKind.Null, result.GetProperty("head").ValueKind);
        Assert.Equal(0, result.GetProperty("commit_count").GetInt32());
        Assert.Equal("master", result.GetProperty("branch").GetString());
    }

    [Fact]
    public void AuthorFilter_KeepsMatchingCommits()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "a\n", "from alice", name: "Alice", email: "alice@example.com");
        repo.Commit("b.txt", "b\n", "from bob", name: "Bob", email: "bob@example.com");
        CliResult r = Run("--json", "--author", "Alice", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("commit_count").GetInt32());
        Assert.Equal("Alice", result.GetProperty("commits")[0].GetProperty("author_name").GetString());
        Assert.Equal("Alice", result.GetProperty("author").GetString());
    }

    [Fact]
    public void Quiet_PrintsFileRanking()
    {
        using var repo = new TempRepo();
        repo.Commit("keep.txt", "1\n", "one");
        CliResult r = Run("-q", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("1\tkeep.txt\n", r.StdOut);
    }

    [Fact]
    public void Verbose_ListsFilesUnderCommit()
    {
        using var repo = new TempRepo();
        repo.Commit("keep.txt", "1\n", "one");
        CliResult r = Run("-v", "--no-color", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("tester@example.com", r.StdOut);
        Assert.Contains("  keep.txt", r.StdOut);
    }

    [Fact]
    public void UnicodeFilename_AppearsInFiles()
    {
        using var repo = new TempRepo();
        repo.Commit("中文.txt", "你好\n", "unicode");
        CliResult r = Run("--json", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement files = Envelope(r.StdOut).GetProperty("result").GetProperty("files");
        Assert.Equal("中文.txt", files[0].GetProperty("path").GetString());
    }

    [Fact]
    public void WindowsSlashAndBackslash_SameRepo()
    {
        using var repo = new TempRepo();
        repo.Commit("cfg.txt", "x\n", "cfg");
        string slash = repo.Root.Replace('\\', '/');
        CliResult backslash = Run(repo.Root);
        CliResult forward = Run(slash);
        Assert.Equal(ExitCodes.Ok, backslash.Exit);
        Assert.Equal(ExitCodes.Ok, forward.Exit);
        Assert.Contains("cfg.txt", backslash.StdOut);
        Assert.Contains("cfg.txt", forward.StdOut);
    }

    [Fact]
    public void Limit_CapsCommitCount()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "1\n", "one");
        repo.Commit("b.txt", "2\n", "two");
        CliResult r = Run("--json", "--limit", "1", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(1, Envelope(r.StdOut).GetProperty("result").GetProperty("commit_count").GetInt32());
    }

    [Fact]
    public void InvalidLimit_Exit3()
    {
        CliResult r = Run("--limit", "0");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("invalid --limit", r.StdErr);
    }

    [Fact]
    public void InvalidDays_JsonEnvelope()
    {
        CliResult r = Run("--json", "--days", "0");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_days", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void MissingPath_Exit4()
    {
        string missing = Path.Combine(Path.GetTempPath(), "gitrecent-missing-" + Guid.NewGuid().ToString("N"));
        CliResult r = Run(missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Contains("does not exist", r.StdErr);
        Assert.StartsWith("gitrecent:", r.StdErr);
    }

    [Fact]
    public void FileInsteadOfDirectory_Exit3()
    {
        string path = Path.Combine(Path.GetTempPath(), "gitrecent-file-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, "x");
        try
        {
            CliResult r = Run(path);
            Assert.Equal(ExitCodes.InvalidInput, r.Exit);
            Assert.Contains("not a directory", r.StdErr);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PlainDirectory_NotARepo()
    {
        string dir = Directory.CreateTempSubdirectory("gitrecent-plain-").FullName;
        try
        {
            CliResult r = Run("--json", dir);
            Assert.Equal(ExitCodes.NotFound, r.Exit);
            JsonElement env = Envelope(r.StdOut);
            Assert.Equal("not_a_repo", env.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void UnknownFlag_Exit2()
    {
        CliResult r = Run("--no-such-flag");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("gitrecent:", r.StdErr);
    }

    [Fact]
    public void ExtraArgs_Exit2()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "1\n", "one");
        CliResult r = Run(repo.Root, "extra");
        Assert.Equal(ExitCodes.Usage, r.Exit);
    }

    [Fact]
    public void NoColor_ErrorHasNoAnsi()
    {
        string missing = Path.Combine(Path.GetTempPath(), "gitrecent-missing-" + Guid.NewGuid().ToString("N"));
        CliResult r = Run("--no-color", missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.DoesNotContain("\e[", r.StdErr);
        Assert.StartsWith("gitrecent:", r.StdErr);
    }

    [Fact]
    public void DualTrack_ShareCommitSubject()
    {
        using var repo = new TempRepo();
        repo.Commit("shared.txt", "s\n", "same-subject");
        CliResult human = Run("--no-color", repo.Root);
        CliResult json = Run("--json", repo.Root);
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.Contains("same-subject", human.StdOut);
        Assert.Equal(
            "same-subject",
            Envelope(json.StdOut).GetProperty("result").GetProperty("commits")[0].GetProperty("subject").GetString());
    }
}
