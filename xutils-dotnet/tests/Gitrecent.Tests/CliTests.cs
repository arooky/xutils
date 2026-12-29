using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Gitrecent;

namespace Gitrecent.Tests;

/// <summary>
/// 命令级测试（conventions §6：覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// Console 重定向为进程级共享状态，全部用例经全局锁串行执行。
/// Git 是 I/O：涉及仓库的用例在临时真实 git 仓库上跑，不把 git log 当纯函数。
/// 临时仓库隔离全局/系统 Git 配置、hooks 与模板，不碰用户环境里的其它仓库。
/// </summary>
public partial class CliTests
{
    private static readonly Lock Gate = new();

    /// <summary>
    /// 只在 <see cref="RunCore"/> 持有 <see cref="Gate"/> 期间改本进程环境，结束时原样恢复。
    /// 让待测 gitrecent 的子进程看不到用户的 GIT_DIR / 全局配置；不写用户 Git 配置。
    /// </summary>
    private sealed class GitEnvScope : IDisposable
    {
        private static readonly string EmptyConfig = CreateEmptyConfig();
        private readonly (string Name, string? Value)[] _saved;
        private readonly string _home = Directory.CreateTempSubdirectory("gitrecent-run-home-").FullName;

        private static readonly string[] Names =
        [
            "GIT_CONFIG_GLOBAL",
            "GIT_CONFIG_NOSYSTEM",
            "GIT_CONFIG_SYSTEM",
            "GIT_DIR",
            "GIT_WORK_TREE",
            "GIT_INDEX_FILE",
            "GIT_NAMESPACE",
            "GIT_CONFIG_COUNT",
            "GIT_CONFIG_PARAMETERS",
            "GIT_COMMON_DIR",
            "GIT_OBJECT_DIRECTORY",
            "GIT_ALTERNATE_OBJECT_DIRECTORIES",
            "GIT_CEILING_DIRECTORIES",
            "GIT_TEMPLATE_DIR",
            "HOME",
            "XDG_CONFIG_HOME",
        ];

        internal GitEnvScope()
        {
            _saved = Names.Select(name => (name, Environment.GetEnvironmentVariable(name))).ToArray();
            Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", EmptyConfig);
            Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
            Environment.SetEnvironmentVariable("GIT_CONFIG_SYSTEM", EmptyConfig);
            Environment.SetEnvironmentVariable("HOME", _home);
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", _home);
            for (int i = 3; i < Names.Length; i++)
            {
                if (Names[i] is "HOME" or "XDG_CONFIG_HOME")
                {
                    continue;
                }
                Environment.SetEnvironmentVariable(Names[i], null);
            }
        }

        public void Dispose()
        {
            foreach ((string name, string? value) in _saved)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
            try { Directory.Delete(_home, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static string CreateEmptyConfig()
        {
            string path = Path.Combine(Path.GetTempPath(), "gitrecent-test-gitconfig-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(path, "");
            return path;
        }
    }

    private sealed record CliResult(int Exit, string StdOut, string StdErr);

    private static CliResult Run(params string[] args) => RunCore(null, args);

    private static CliResult RunInCwd(string cwd, params string[] args) => RunCore(cwd, args);

    private static CliResult RunCore(string? cwd, string[] args)
    {
        lock (Gate)
        {
            using var gitEnv = new GitEnvScope();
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
                int exit = Program.Run(args);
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

    private sealed partial class TempRepo : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("gitrecent-test-").FullName;
        private readonly string _emptyConfig;
        private readonly string _emptyTemplate;
        private readonly string _emptyHooks;
        private readonly string _emptyHome;

        private static readonly string[] ScrubbedGitEnv =
        [
            "GIT_DIR",
            "GIT_WORK_TREE",
            "GIT_INDEX_FILE",
            "GIT_NAMESPACE",
            "GIT_CONFIG_COUNT",
            "GIT_CONFIG_PARAMETERS",
            "GIT_AUTHOR_NAME",
            "GIT_AUTHOR_EMAIL",
            "GIT_AUTHOR_DATE",
            "GIT_COMMITTER_NAME",
            "GIT_COMMITTER_EMAIL",
            "GIT_COMMITTER_DATE",
            "GIT_COMMON_DIR",
            "GIT_OBJECT_DIRECTORY",
            "GIT_ALTERNATE_OBJECT_DIRECTORIES",
            "GIT_CEILING_DIRECTORIES",
            "GIT_TEMPLATE_DIR",
        ];

        public TempRepo(bool sha256 = false)
        {
            _emptyConfig = Path.Combine(Path.GetTempPath(), "gitrecent-repo-gitconfig-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(_emptyConfig, "");
            _emptyTemplate = Directory.CreateTempSubdirectory("gitrecent-template-").FullName;
            _emptyHooks = Directory.CreateTempSubdirectory("gitrecent-hooks-").FullName;
            _emptyHome = Directory.CreateTempSubdirectory("gitrecent-repo-home-").FullName;
            if (sha256)
            {
                Git("init", "--object-format=sha256", "-b", "master", "--template=" + _emptyTemplate);
            }
            else
            {
                Git("init", "-b", "master", "--template=" + _emptyTemplate);
            }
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

        public void Commit(
            string relative,
            string content,
            string message,
            string? name = null,
            string? email = null,
            string? date = null,
            string? committerDate = null)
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
            Dictionary<string, string>? env = null;
            if (date is not null || committerDate is not null)
            {
                env = new Dictionary<string, string>(StringComparer.Ordinal);
                if (date is not null)
                {
                    env["GIT_AUTHOR_DATE"] = date;
                }
                env["GIT_COMMITTER_DATE"] = committerDate ?? date ?? "";
            }
            Git(args.ToArray(), env);
        }

        /// <summary>空提交（无文件）。身份与日期只通过本次子进程传入。</summary>
        public void CommitEmpty(string message, string? date = null, string? committerDate = null)
        {
            Dictionary<string, string>? env = null;
            if (date is not null || committerDate is not null)
            {
                env = new Dictionary<string, string>(StringComparer.Ordinal);
                if (date is not null)
                {
                    env["GIT_AUTHOR_DATE"] = date;
                }
                env["GIT_COMMITTER_DATE"] = committerDate ?? date ?? "";
            }
            Git(["commit", "--allow-empty", "-m", message], env);
        }

        public void Git(params string[] args) => Git(args, env: null);

        public string LastStderr { get; private set; } = "";

        public string GitCapture(params string[] args) => GitOk(args, stdin: null, env: null).Stdout;

        public string GitStdin(byte[] stdin, params string[] args) => GitOk(args, stdin, env: null).Stdout;

        /// <summary>当前分支 ref 文件中的 sha。读文件，不调用 gitrecent。</summary>
        public string ReadHeadSha()
        {
            string path = Path.Combine(Root, ".git", "refs", "heads", "master");
            return File.ReadAllText(path).Trim();
        }

        public void Git(string[] args, IReadOnlyDictionary<string, string>? env) => GitOk(args, stdin: null, env);

        private GitResult GitOk(string[] args, byte[]? stdin, IReadOnlyDictionary<string, string>? env)
        {
            GitResult result = RunGit(args, stdin, env);
            if (result.Exit != 0)
            {
                throw new InvalidOperationException(
                    $"git {string.Join(' ', args)} failed ({result.Exit}): {result.Stderr}");
            }
            return result;
        }

        private GitResult RunGit(string[] args, byte[]? stdin, IReadOnlyDictionary<string, string>? env)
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
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("core.hooksPath=" + _emptyHooks);
            foreach (string name in ScrubbedGitEnv)
            {
                psi.Environment.Remove(name);
            }
            psi.Environment["GIT_CONFIG_GLOBAL"] = _emptyConfig;
            psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            psi.Environment["GIT_CONFIG_SYSTEM"] = _emptyConfig;
            psi.Environment["HOME"] = _emptyHome;
            psi.Environment["XDG_CONFIG_HOME"] = _emptyHome;
            foreach (string arg in args)
            {
                psi.ArgumentList.Add(arg);
            }
            if (env is not null)
            {
                foreach (KeyValuePair<string, string> kv in env)
                {
                    psi.Environment[kv.Key] = kv.Value;
                }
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
            if (stdin is not null)
            {
                process.StandardInput.BaseStream.Write(stdin, 0, stdin.Length);
            }
            process.StandardInput.Close();
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(60_000))
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                throw new InvalidOperationException("git timed out in test fixture");
            }
            var result = new GitResult(
                process.ExitCode,
                stdoutTask.GetAwaiter().GetResult(),
                stderrTask.GetAwaiter().GetResult());
            LastStderr = result.Stderr;
            return result;
        }

        private readonly record struct GitResult(int Exit, string Stdout, string Stderr);

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            try { Directory.Delete(_emptyTemplate, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            try { Directory.Delete(_emptyHooks, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            try { File.Delete(_emptyConfig); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            try { Directory.Delete(_emptyHome, recursive: true); }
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
        Assert.Equal("gitrecent 0.13.0\n", r.StdOut);
    }

    [Theory]
    [InlineData("gitrecent --files-only")]
    [InlineData("gitrecent --files-only -0")]
    [InlineData("gitrecent --files-only --existing -0")]
    [InlineData("gitrecent --staged")]
    [InlineData("gitrecent --unstaged --json")]
    [InlineData("gitrecent --untracked --files-only --existing -0")]
    [InlineData("gitrecent --files-only --net --range base..topic")]
    [InlineData("gitrecent --net --range base..topic --renames --status AMR --json")]
    [InlineData("gitrecent --net --range base..topic --renames --status R --files-only -0")]
    [InlineData("gitrecent --days 7 --json")]
    [InlineData("gitrecent --since \"2 weeks ago\" --json")]
    [InlineData("gitrecent --first-parent")]
    [InlineData("gitrecent -- README.md")]
    [InlineData("gitrecent --group directory --limit 5")]
    [InlineData("gitrecent --extensions cs,md")]
    [InlineData("gitrecent --heatmap --json")]
    [InlineData("gitrecent --range base..topic --json")]
    [InlineData("gitrecent --completion bash > gitrecent-completion.bash")]
    [InlineData("gitrecent --man > gitrecent.1")]
    public void Help_ContainsExamples(string expectedExample)
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains(expectedExample, r.StdOut);
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void Help_ExplainsTasksAndPaths_WithExitReference()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.StartsWith("查看近期提交、作者和文件变更，并按条件筛选。", r.StdOut);
        Assert.Contains("--days 互斥", r.StdOut);
        Assert.Contains("单独一个位置参数是repo", r.StdOut);
        string[] firstLines = r.StdOut.Split('\n').Take(15).Select(line => line.Trim()).ToArray();
        Assert.Contains("示例:", firstLines);
        Assert.Contains("gitrecent", firstLines);
        Assert.Contains("Git 仓库", r.StdOut);
        Assert.Contains("查看版本", r.StdOut);
        Assert.DoesNotContain("envelope", r.StdOut);
        Assert.Contains(HelpText.ExitCodeTable.ReplaceLineEndings("\n"), r.StdOut);
        Assert.DoesNotContain("Show help", r.StdOut);
        CliResult man = Run("--man");
        Assert.Equal(0, man.Exit);
        Assert.Contains("1    git 子进程失败", man.StdOut);
        Assert.Contains("124  超时", man.StdOut);
        Assert.Contains("UTF8", man.StdOut);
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
        Assert.DoesNotContain("range      ", r.StdOut);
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
        Assert.Equal("0.13.0", env.GetProperty("version").GetString());
        Assert.False(env.GetProperty("result").TryGetProperty("range", out _));
        Assert.False(env.GetProperty("result").TryGetProperty("heatmap", out _));
        Assert.False(env.GetProperty("result").TryGetProperty("extensions", out _));
        Assert.Equal("gitrecent", env.GetProperty("command").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
        JsonElement result = env.GetProperty("result");
        Assert.Equal(7, result.GetProperty("days").GetInt32());
        Assert.Equal(10, result.GetProperty("limit").GetInt32());
        Assert.True(result.GetProperty("commit_count").GetInt32() >= 1);
        Assert.Equal("add a", result.GetProperty("commits")[0].GetProperty("subject").GetString());
        Assert.Equal("a.txt", result.GetProperty("commits")[0].GetProperty("files")[0].GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("since").ValueKind);
        Assert.False(result.GetProperty("first_parent").GetBoolean());
        Assert.Equal(0, result.GetProperty("paths").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("group").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("groups").ValueKind);
    }

    /// <summary>示例即契约：gitrecent --since "2 weeks ago" --json</summary>
    [Fact]
    public void Example_SinceJson_WritesEnvelope()
    {
        using var repo = new TempRepo();
        repo.Commit("a.txt", "x\n", "add a");
        CliResult r = RunInCwd(repo.Root, "--since", "2 weeks ago", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal("2 weeks ago", result.GetProperty("since").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("days").ValueKind);
        Assert.True(result.GetProperty("commit_count").GetInt32() >= 1);
        Assert.Equal("add a", result.GetProperty("commits")[0].GetProperty("subject").GetString());
    }

    /// <summary>示例即契约：gitrecent --first-parent</summary>
    [Fact]
    public void Example_FirstParent_SummarizesMainline()
    {
        using var repo = new TempRepo();
        repo.Commit("README.md", "hello\n", "init");
        CliResult r = RunInCwd(repo.Root, "--first-parent");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("commits    1", r.StdOut);
        Assert.Contains("README.md", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    /// <summary>示例即契约：gitrecent -- README.md</summary>
    [Fact]
    public void Example_PathspecAfterDash_FiltersPath()
    {
        using var repo = new TempRepo();
        repo.Commit("README.md", "hello\n", "docs");
        repo.Commit("other.txt", "x\n", "other");
        CliResult r = RunInCwd(repo.Root, "--", "README.md");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("README.md", r.StdOut);
        Assert.DoesNotContain("other.txt", r.StdOut);
        Assert.Contains("docs", r.StdOut);
        Assert.DoesNotContain("other", r.StdOut);
    }

    /// <summary>示例即契约：gitrecent --group directory --limit 5</summary>
    [Fact]
    public void Example_GroupDirectory_Limit5_TempRepo()
    {
        using var repo = new TempRepo();
        repo.Commit("src/a.cs", "a\n", "src");
        repo.Commit("README.md", "r\n", "root");
        string repoRoot = repo.Root;
        CliResult human = RunInCwd(repoRoot, "--group", "directory", "--limit", "5", "--no-color");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Contains("directories\n", human.StdOut);
        Assert.Empty(human.StdErr);

        CliResult json = RunInCwd(repoRoot, "--group", "directory", "--limit", "5", "--json");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal("directory", result.GetProperty("group").GetString());
        Assert.True(result.GetProperty("commit_count").GetInt32() <= 5);
        Assert.True(result.GetProperty("commit_count").GetInt32() >= 1);
        JsonElement groups = result.GetProperty("groups");
        Assert.Equal(JsonValueKind.Array, groups.ValueKind);
        Assert.True(groups.GetArrayLength() >= 1);
        JsonElement first = groups[0];
        Assert.False(string.IsNullOrEmpty(first.GetProperty("name").GetString()));
        Assert.True(first.GetProperty("files").GetInt32() >= 1);
        Assert.True(first.GetProperty("commits").GetInt32() >= 1);
        Assert.Contains(first.GetProperty("name").GetString()!, human.StdOut);
    }

    /// <summary>示例即契约：gitrecent --extensions cs,md</summary>
    [Fact]
    public void Example_Extensions_KeepsOnlyMatchingFiles()
    {
        using var repo = new TempRepo();
        repo.Commit("src/a.cs", "a\n", "code");
        repo.Commit("docs/b.md", "b\n", "doc");
        repo.Commit("readme.txt", "t\n", "text");
        CliResult human = RunInCwd(repo.Root, "--extensions", "cs,md", "--no-color");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Contains("commits    2", human.StdOut);
        Assert.Contains("src/a.cs", human.StdOut);
        Assert.Contains("docs/b.md", human.StdOut);
        Assert.DoesNotContain("readme.txt", human.StdOut);
        Assert.Empty(human.StdErr);

        CliResult json = RunInCwd(repo.Root, "--extensions", "cs,md", "--json");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(2, result.GetProperty("commit_count").GetInt32());
        Assert.Equal(".cs", result.GetProperty("extensions")[0].GetString());
        Assert.Equal(".md", result.GetProperty("extensions")[1].GetString());
        Assert.Equal(2, result.GetProperty("extensions").GetArrayLength());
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
        Assert.Equal(JsonValueKind.Null, result.GetProperty("since").ValueKind);
        Assert.False(result.GetProperty("first_parent").GetBoolean());
        Assert.Equal(0, result.GetProperty("paths").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("group").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("groups").ValueKind);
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
    public void ExtraPositional_IsPathspecNotUsage()
    {
        using var repo = new TempRepo();
        repo.Commit("keep.txt", "1\n", "keep");
        repo.Commit("drop.txt", "2\n", "drop");
        CliResult r = Run("--json", repo.Root, "keep.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("commit_count").GetInt32());
        Assert.Equal("keep.txt", result.GetProperty("paths")[0].GetString());
        Assert.Equal("keep.txt", result.GetProperty("files")[0].GetProperty("path").GetString());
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

    [Fact]
    public void Since_DropsOlderCommits()
    {
        using var repo = new TempRepo();
        repo.Commit("old.txt", "o\n", "old", date: "2020-06-01T00:00:00+00:00");
        repo.Commit("new.txt", "n\n", "new", date: "2026-06-01T00:00:00+00:00");
        CliResult r = Run("--json", "--since", "2023-01-01", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("commit_count").GetInt32());
        Assert.Equal("new", result.GetProperty("commits")[0].GetProperty("subject").GetString());
        Assert.Equal("2023-01-01", result.GetProperty("since").GetString());
    }

    [Fact]
    public void Since_Blank_Exit3()
    {
        CliResult r = Run("--json", "--since", "");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_since", env.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void DaysAndSince_Exit2()
    {
        CliResult r = Run("--days", "7", "--since", "yesterday");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("--days and --since", r.StdErr);
    }

    [Fact]
    public void DashPathspec_FromCwd()
    {
        using var repo = new TempRepo();
        repo.Commit("keep.txt", "1\n", "keep");
        repo.Commit("drop.txt", "2\n", "drop");
        CliResult r = RunInCwd(repo.Root, "--json", "--", "keep.txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("commit_count").GetInt32());
        Assert.Equal("keep.txt", result.GetProperty("paths")[0].GetString());
        Assert.Equal("keep", result.GetProperty("commits")[0].GetProperty("subject").GetString());
    }

    [Fact]
    public void ShortHelp_ExamplesAndLiteralHelpPath()
    {
        CliResult help = Run("-h");
        Assert.Equal(0, help.Exit);
        Assert.Empty(help.StdErr);
        Assert.Equal(help, Run("-h", "--no-color"));
        Assert.Equal(help, Run("--no-color", "-h"));
        Assert.Equal(Run("--help"), Run("-h", "--help"));
        Assert.Contains("gitrecent --help", help.StdOut);
        Assert.Contains("磁盘内容", help.StdOut);
        Assert.DoesNotContain('\u001b', help.StdOut);
        string[] lines = help.StdOut.TrimEnd().Split('\n');
        Assert.InRange(lines.Length, 1, 24);
        Assert.All(lines, line => Assert.InRange(line.Sum(c => c < 128 ? 1 : 2), 0, 58));
        Assert.Contains("  gitrecent", lines);
        Assert.Contains("  gitrecent --limit 5 -- README.md", lines);
        using var repo = new TempRepo();
        repo.Commit("README.md", "one\n", "readme");
        repo.Commit("other", "two\n", "other");
        Assert.Contains("commits    2", RunInCwd(repo.Root).StdOut);
        Assert.Contains("commits    1", RunInCwd(repo.Root, "--limit", "5", "--", "README.md").StdOut);
        Assert.Contains("commits    0", RunInCwd(repo.Root, "--", "-h").StdOut);
    }

    [Fact]
    public void SingleFilePositional_StillRepoNotPathspec()
    {
        using var repo = new TempRepo();
        repo.Commit("keep.txt", "1\n", "keep");
        CliResult r = RunInCwd(repo.Root, "keep.txt");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("not a directory", r.StdErr);
        Assert.Contains("gitrecent -- README.md", r.StdErr);
        CliResult json = RunInCwd(repo.Root, "keep.txt", "--json");
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        Assert.Empty(json.StdErr);
        JsonElement error = Envelope(json.StdOut).GetProperty("error");
        Assert.Equal("not_a_directory", error.GetProperty("code").GetString());
        Assert.Contains("gitrecent -- README.md", error.GetProperty("message").GetString());
        CliResult staged = RunInCwd(repo.Root, "--repo", "keep.txt", "--staged-content", "readme");
        Assert.Equal(ExitCodes.InvalidInput, staged.Exit);
        Assert.Contains("--repo 需要仓库目录", staged.StdErr);
        Assert.DoesNotContain("gitrecent -- README.md", staged.StdErr);
    }

    [Fact]
    public void FirstParent_OmitsSideBranchCommits()
    {
        using var repo = new TempRepo();
        repo.Commit("main.txt", "m\n", "mainline");
        repo.Git("checkout", "-b", "side");
        repo.Commit("side.txt", "s\n", "side work");
        repo.Git("checkout", "master");
        repo.Commit("more.txt", "k\n", "more main");
        repo.Git("merge", "--no-ff", "--no-edit", "-m", "merge side", "side");

        CliResult all = Run("--json", repo.Root);
        CliResult first = Run("--json", "--first-parent", repo.Root);
        Assert.Equal(ExitCodes.Ok, all.Exit);
        Assert.Equal(ExitCodes.Ok, first.Exit);

        JsonElement allResult = Envelope(all.StdOut).GetProperty("result");
        JsonElement firstResult = Envelope(first.StdOut).GetProperty("result");
        Assert.False(allResult.GetProperty("first_parent").GetBoolean());
        Assert.True(firstResult.GetProperty("first_parent").GetBoolean());
        Assert.Contains("side work", Subjects(allResult));
        Assert.DoesNotContain("side work", Subjects(firstResult));
        Assert.Contains("merge side", Subjects(firstResult));
    }

    [Fact]
    public void GroupDirectory_AggregatesTopLevelAndNested()
    {
        using var repo = new TempRepo();
        repo.Commit("README.md", "r\n", "root file");
        repo.Commit("src/a.cs", "a\n", "src a");
        repo.Commit("src/b.cs", "b\n", "src b");
        repo.Commit("docs/x.md", "d\n", "docs");
        CliResult r = Run("--json", "--group", "directory", "--limit", "10", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal("directory", result.GetProperty("group").GetString());
        Dictionary<string, (int Files, int Commits)> groups = ReadGroups(result);
        Assert.Equal((2, 2), groups["src"]);
        Assert.Equal((1, 1), groups["docs"]);
        Assert.Equal((1, 1), groups["_"]);
        Assert.Equal("src", result.GetProperty("groups")[0].GetProperty("name").GetString());
    }

    [Fact]
    public void GroupDirectory_WithPathspec_OnlySelectedFiles()
    {
        using var repo = new TempRepo();
        repo.Commit("src/a.cs", "a\n", "src");
        repo.Commit("README.md", "r\n", "root");
        CliResult r = Run("--json", "--group", "directory", repo.Root, "--", "src");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("groups").GetArrayLength());
        Assert.Equal("src", result.GetProperty("groups")[0].GetProperty("name").GetString());
    }

    [Fact]
    public void GroupDirectory_WithSince_StillGroups()
    {
        using var repo = new TempRepo();
        repo.Commit("old.txt", "o\n", "old", date: "2020-06-01T00:00:00+00:00");
        repo.Commit("src/new.cs", "n\n", "new", date: "2026-06-01T00:00:00+00:00");
        CliResult r = Run("--json", "--group", "directory", "--since", "2023-01-01", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("commit_count").GetInt32());
        Assert.Equal("src", result.GetProperty("groups")[0].GetProperty("name").GetString());
    }

    [Fact]
    public void GroupDirectory_WithDays_StillGroups()
    {
        using var repo = new TempRepo();
        repo.Commit("src/a.cs", "a\n", "src");
        CliResult r = Run("--json", "--group", "directory", "--days", "7", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(7, result.GetProperty("days").GetInt32());
        Assert.Equal("directory", result.GetProperty("group").GetString());
        Assert.Equal("src", result.GetProperty("groups")[0].GetProperty("name").GetString());
    }

    [Fact]
    public void GroupDirectory_HumanTable_AfterFiles()
    {
        using var repo = new TempRepo();
        repo.Commit("README.md", "r\n", "root");
        repo.Commit("src/a.cs", "a\n", "src");
        CliResult r = Run("--no-color", "--group", "directory", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        int filesAt = r.StdOut.IndexOf("files\n", StringComparison.Ordinal);
        int dirsAt = r.StdOut.IndexOf("directories\n", StringComparison.Ordinal);
        Assert.True(filesAt >= 0 && dirsAt > filesAt);
        Assert.Contains("src", r.StdOut[(dirsAt + "directories\n".Length)..]);
        Assert.Contains("_\n", r.StdOut[dirsAt..]);
    }

    [Fact]
    public void GroupDirectory_Quiet_StillFileRankingOnly()
    {
        using var repo = new TempRepo();
        repo.Commit("src/a.cs", "a\n", "src");
        CliResult r = Run("-q", "--group", "directory", repo.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("1\tsrc/a.cs\n", r.StdOut);
        Assert.DoesNotContain("directories", r.StdOut);
    }

    [Fact]
    public void InvalidGroup_Exit3()
    {
        CliResult r = Run("--json", "--group", "heatmap");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_group", env.GetProperty("error").GetProperty("code").GetString());
    }

    private static Dictionary<string, (int Files, int Commits)> ReadGroups(JsonElement result)
    {
        var map = new Dictionary<string, (int Files, int Commits)>(StringComparer.Ordinal);
        foreach (JsonElement g in result.GetProperty("groups").EnumerateArray())
        {
            map[g.GetProperty("name").GetString() ?? ""] =
                (g.GetProperty("files").GetInt32(), g.GetProperty("commits").GetInt32());
        }
        return map;
    }

    private static List<string> Subjects(JsonElement result)
    {
        var list = new List<string>();
        foreach (JsonElement commit in result.GetProperty("commits").EnumerateArray())
        {
            list.Add(commit.GetProperty("subject").GetString() ?? "");
        }
        return list;
    }
}
