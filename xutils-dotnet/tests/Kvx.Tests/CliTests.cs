using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Kvx;

namespace Kvx.Tests;

/// <summary>
/// 命令级测试（conventions §6：覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// Console 重定向为进程级共享状态，全部用例经全局锁串行执行。读文件是 I/O。
/// </summary>
[Collection("KvxConsole")]
public class CliTests
{
    private static readonly Lock Gate = new();

    private sealed record CliResult(int Exit, string StdOut, string StdErr);

    private static CliResult Run(params string[] args) => RunCore(null, null, args);

    private static CliResult RunWithStdin(string stdin, params string[] args) => RunCore(null, stdin, args);

    private static CliResult RunInCwd(string cwd, params string[] args) => RunCore(cwd, null, args);

    private static CliResult RunCore(string? cwd, string? stdin, string[] args)
    {
        lock (Gate)
        {
            string? oldCwd = cwd is null ? null : Environment.CurrentDirectory;
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            TextReader oldIn = Console.In;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
                if (cwd is not null)
                {
                    Environment.CurrentDirectory = cwd;
                }

                Console.SetOut(outWriter);
                Console.SetError(errWriter);
                if (stdin is not null)
                {
                    Console.SetIn(new StringReader(stdin));
                }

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
                Console.SetIn(oldIn);
                if (oldCwd is not null)
                {
                    Environment.CurrentDirectory = oldCwd;
                }
            }
        }
    }

    private static JsonElement Envelope(string stdout)
    {
        using JsonDocument doc = JsonDocument.Parse(stdout);
        return doc.RootElement.Clone();
    }

    private sealed class TempDir : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("kvx-test-").FullName;

        public string Write(string name, string content, bool crlf = false, bool bom = false)
        {
            string path = Path.Combine(Root, name);
            string text = crlf ? content.Replace("\n", "\r\n") : content;
            var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: bom);
            File.WriteAllText(path, text, encoding);
            return path;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private const string AppEnv = """
        # sample
        DB_HOST=localhost
        DB_PORT=1433
        PASSWORD=s3cret
        RETRY=1
        RETRY=2
        GREETING=你好
        """;

    private const string AppIni = """
        [database]
        host=localhost
        port=1433
        """;

    private const string AppToml = """
        # sample
        [database]
        host = "localhost"
        port = 1433
        enabled = true
        ratio = 1.5
        """;

    [Theory]
    [InlineData("-V")]
    [InlineData("--version")]
    public void Version_PrintsToolAndSemver(string flag)
    {
        CliResult r = Run(flag);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("kvx 0.12.0\n", r.StdOut);
    }

    [Theory]
    [InlineData("kvx inspect app.env")]
    [InlineData("kvx get app.env DB_HOST")]
    [InlineData("kvx get app.ini database.host")]
    [InlineData("kvx inspect --format toml app.toml")]
    [InlineData("kvx completion bash")]
    [InlineData("kvx man")]
    public void Help_ContainsRootExamples(string expectedExample)
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("kvx", r.StdOut);
        Assert.Contains("示例:", r.StdOut);
        string[] firstLines = r.StdOut.Split('\n').Take(15).Select(line => line.Trim()).ToArray();
        Assert.Contains("示例:", firstLines);
        Assert.Contains("kvx inspect app.env", firstLines);
        Assert.Contains(expectedExample, r.StdOut);
    }

    [Fact]
    public void Help_ExplainsTasks_AndManualOwnsExitCodes()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("用法:", r.StdOut);
        Assert.Contains("配置", r.StdOut);
        Assert.DoesNotContain("退出码:", r.StdOut);
        Assert.Contains("EXIT STATUS", Run("man").StdOut);
    }

    [Fact]
    public void InspectHelp_ContainsExamples()
    {
        CliResult r = Run("inspect", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("kvx inspect app.env", r.StdOut);
        Assert.Contains("kvx inspect --json app.env", r.StdOut);
        Assert.Contains("kvx inspect --format toml app.toml", r.StdOut);
    }

    [Fact]
    public void GetHelp_ContainsExamples()
    {
        CliResult r = Run("get", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("kvx get app.env DB_HOST", r.StdOut);
        Assert.Contains("kvx get --json app.env DB_HOST", r.StdOut);
        Assert.Contains("kvx get app.ini database.host", r.StdOut);
        Assert.Contains("kvx get --section database app.ini host", r.StdOut);
        Assert.Contains("kvx get --format toml app.toml database.host", r.StdOut);
    }

    [Fact]
    public void DiffHelp_ContainsExamples()
    {
        CliResult r = Run("diff", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("kvx diff dev.env prod.env", r.StdOut);
        Assert.Contains("kvx --json diff dev.env prod.env", r.StdOut);
        Assert.Contains("kvx diff --format toml left.toml right.toml", r.StdOut);
        Assert.Contains("kvx diff - right.env", r.StdOut);
        Assert.Contains("kvx diff left.env -", r.StdOut);
    }

    /// <summary>示例即契约：kvx inspect app.env</summary>
    [Fact]
    public void Example_InspectAppEnv()
    {
        using var tmp = new TempDir();
        tmp.Write("app.env", AppEnv);
        CliResult r = RunInCwd(tmp.Root, "--no-color", "inspect", "app.env");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("source", r.StdOut);
        Assert.Contains("DB_HOST", r.StdOut);
        Assert.Contains("PASSWORD", r.StdOut);
        Assert.DoesNotContain("s3cret", r.StdOut);
        Assert.DoesNotContain("localhost", r.StdOut);
    }

    /// <summary>示例即契约：kvx get app.env DB_HOST</summary>
    [Fact]
    public void Example_GetDbHost()
    {
        using var tmp = new TempDir();
        tmp.Write("app.env", AppEnv);
        CliResult r = RunInCwd(tmp.Root, "--no-color", "get", "app.env", "DB_HOST");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("exists   true", r.StdOut);
        Assert.Contains("localhost", r.StdOut);
        Assert.DoesNotContain("section", r.StdOut);
    }

    /// <summary>示例即契约：kvx get app.ini database.host</summary>
    [Fact]
    public void Example_GetSectionQualified()
    {
        using var tmp = new TempDir();
        tmp.Write("app.ini", AppIni);
        CliResult r = RunInCwd(tmp.Root, "--no-color", "get", "app.ini", "database.host");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("section  database", r.StdOut);
        Assert.Contains("key      database.host", r.StdOut);
        Assert.Contains("localhost", r.StdOut);
    }

    /// <summary>示例即契约：kvx get --section database app.ini host</summary>
    [Fact]
    public void Example_GetSectionFlag()
    {
        using var tmp = new TempDir();
        tmp.Write("app.ini", AppIni);
        CliResult r = RunInCwd(tmp.Root, "--no-color", "get", "--section", "database", "app.ini", "host");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("section  database", r.StdOut);
        Assert.Contains("localhost", r.StdOut);
    }

    /// <summary>示例即契约：kvx inspect --format toml app.toml</summary>
    [Fact]
    public void Example_InspectToml()
    {
        using var tmp = new TempDir();
        tmp.Write("app.toml", AppToml);
        CliResult r = RunInCwd(tmp.Root, "--no-color", "inspect", "--format", "toml", "app.toml");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("database.host", r.StdOut);
        Assert.Contains("database.port", r.StdOut);
        Assert.DoesNotContain("localhost", r.StdOut);
        Assert.DoesNotContain("1433", r.StdOut);
    }

    /// <summary>示例即契约：kvx get --format toml app.toml database.host</summary>
    [Fact]
    public void Example_GetTomlQualified()
    {
        using var tmp = new TempDir();
        tmp.Write("app.toml", AppToml);
        CliResult r = RunInCwd(tmp.Root, "--no-color", "get", "--format", "toml", "app.toml", "database.host");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("section  database", r.StdOut);
        Assert.Contains("localhost", r.StdOut);
    }

    /// <summary>示例即契约：kvx diff --format toml left.toml right.toml</summary>
    [Fact]
    public void Example_DiffToml()
    {
        using var tmp = new TempDir();
        tmp.Write("left.toml", "[database]\nhost = \"localhost\"\nport = 1433\n");
        tmp.Write("right.toml", "[database]\nhost = \"db.prod\"\nuser = \"app\"\n");
        CliResult r = RunInCwd(tmp.Root, "--no-color", "diff", "--format", "toml", "left.toml", "right.toml");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Contains("database.port", r.StdOut);
        Assert.Contains("database.user", r.StdOut);
        Assert.Contains("database.host", r.StdOut);
        Assert.DoesNotContain("localhost", r.StdOut);
        Assert.DoesNotContain("db.prod", r.StdOut);
    }

    [Fact]
    public void InspectRevealJson_HasFullValuesAndEnvelope()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", AppEnv);
        CliResult r = Run("--reveal", "--json", "inspect", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("kvx", env.GetProperty("tool").GetString());
        Assert.Equal("0.12.0", env.GetProperty("version").GetString());
        Assert.Equal("inspect", env.GetProperty("command").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
        JsonElement result = env.GetProperty("result");
        Assert.Equal(5, result.GetProperty("count").GetInt32());
        Assert.Equal(1, result.GetProperty("duplicate_count").GetInt32());
        Assert.Equal("s3cret", FindEntry(result, "PASSWORD").GetProperty("value").GetString());
        Assert.Equal("", FindEntry(result, "PASSWORD").GetProperty("section").GetString());
        Assert.Equal("2", FindEntry(result, "RETRY").GetProperty("value").GetString());
        Assert.Equal(2, FindEntry(result, "RETRY").GetProperty("occurrences").GetInt32());
        Assert.Equal("你好", FindEntry(result, "GREETING").GetProperty("value").GetString());
    }

    [Fact]
    public void InspectVerbose_ShowsMetadataWithoutValues()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", AppEnv);
        CliResult r = Run("--no-color", "-v", "inspect", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.DoesNotContain("localhost", r.StdOut);
        Assert.Contains("出现 2 次", r.StdOut);
        Assert.DoesNotContain("s3cret", r.StdOut);
    }

    [Fact]
    public void InspectReveal_PrintsSecret()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", AppEnv);
        CliResult r = Run("--no-color", "--reveal", "inspect", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("s3cret", r.StdOut);
    }

    [Fact]
    public void InspectQuiet_KeysOnly()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", "A=1\nB=2\n");
        CliResult r = Run("-q", "inspect", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("A\nB\n", r.StdOut);
    }

    [Fact]
    public void GetMissingKey_Exit1_JsonKeepsResult()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", "A=1\n");
        CliResult r = Run("--json", "get", path, "NO_SUCH");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("missing_key", env.GetProperty("error").GetProperty("code").GetString());
        Assert.False(env.GetProperty("result").GetProperty("exists").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").GetProperty("value").ValueKind);
    }

    [Fact]
    public void GetQuiet_WritesValueOnly()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", "DB_HOST=localhost\n");
        CliResult r = Run("-q", "get", path, "DB_HOST");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("localhost\n", r.StdOut);
    }

    [Fact]
    public void GetEmptyKey_Exit3()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", "A=1\n");
        CliResult r = Run("get", path, "   ");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
    }

    [Fact]
    public void DiffIdentical_Exit0()
    {
        using var tmp = new TempDir();
        string a = tmp.Write("a.env", "X=1\n");
        string b = tmp.Write("b.env", "X=1\n");
        CliResult r = Run("--no-color", "diff", a, b);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Matches(@"identical\s+true", r.StdOut);
    }

    [Fact]
    public void DiffDifferent_Exit1_JsonKeepsResult()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("dev.env", "DEBUG=true\nDB_HOST=localhost\nLOG_LEVEL=debug\n");
        string right = tmp.Write("prod.env", "DB_HOST=db.prod\nLOG_LEVEL=info\nTLS_CERT_PATH=/etc/tls\n");
        CliResult r = Run("--json", "diff", left, right);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("not_identical", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("diff", env.GetProperty("command").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.False(result.GetProperty("identical").GetBoolean());
        Assert.Equal("DEBUG", result.GetProperty("only_left")[0].GetString());
        Assert.Equal("TLS_CERT_PATH", result.GetProperty("only_right")[0].GetString());
        Assert.Equal("DB_HOST", result.GetProperty("different")[0].GetProperty("key").GetString());
    }

    [Fact]
    public void Example_DiffDevProd_HumanKeysOnly()
    {
        using var tmp = new TempDir();
        tmp.Write("dev.env", "DEBUG=true\nDB_HOST=localhost\n");
        tmp.Write("prod.env", "DB_HOST=db.prod\nTLS_CERT_PATH=/etc/tls\n");
        CliResult r = RunInCwd(tmp.Root, "--no-color", "diff", "dev.env", "prod.env");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Contains("DEBUG", r.StdOut);
        Assert.Contains("TLS_CERT_PATH", r.StdOut);
        Assert.DoesNotContain("localhost", r.StdOut);
        Assert.DoesNotContain("db.prod", r.StdOut);
    }

    [Fact]
    public void InspectStdin_Json()
    {
        CliResult r = RunWithStdin("A=1\nB=2\n", "--json", "inspect", "-");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("-", env.GetProperty("result").GetProperty("source").GetString());
        Assert.Equal(2, env.GetProperty("result").GetProperty("count").GetInt32());
    }

    [Fact]
    public void MissingFile_Exit4()
    {
        string path = Path.Combine(Path.GetTempPath(), "kvx-missing-" + Guid.NewGuid().ToString("N") + ".env");
        CliResult r = Run("--json", "inspect", path);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("not_found", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void Directory_Exit3()
    {
        using var tmp = new TempDir();
        CliResult r = Run("inspect", tmp.Root);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("not a regular file", r.StdErr);
    }

    /// <summary>
    /// POSIX FIFO 与指向它的符号链接必须在打开前退出 3。外部进程带时限，超时杀掉进程树。
    /// 非 POSIX 在发现阶段 Skip，不把直接 return 当成通过。
    /// </summary>
    [UnixOnlyFact]
    public void UnixFifoAndLinks_NotAFile_DoesNotBlock()
    {
        string root = Directory.CreateTempSubdirectory("kvx-fifo-").FullName;
        try
        {
            string fifo = Path.Combine(root, "pipe");
            string fifoLink = Path.Combine(root, "pipe-link");
            string regular = Path.Combine(root, "regular.env");
            string fileLink = Path.Combine(root, "file-link");
            File.WriteAllText(regular, "A=1\n");
            CreateFifo(fifo);
            File.CreateSymbolicLink(fifoLink, fifo);
            File.CreateSymbolicLink(fileLink, regular);

            string fifoKind = StatFileType(fifo);
            string linkKind = StatFileType(fifoLink);
            Assert.Contains("fifo", fifoKind, StringComparison.OrdinalIgnoreCase);
            Assert.True(
                linkKind.Contains("symbolic", StringComparison.OrdinalIgnoreCase)
                || linkKind.Contains("link", StringComparison.OrdinalIgnoreCase),
                $"FIFO 链接类型异常：{linkKind}");

            CliResult followedHuman = RunBounded(FifoBoundMs, "--no-color", "-q", "inspect", fileLink);
            Assert.Equal(ExitCodes.Ok, followedHuman.Exit);
            Assert.Equal("A\n", followedHuman.StdOut);

            CliResult followedJson = RunBounded(FifoBoundMs, "--json", "get", fileLink, "A");
            Assert.Equal(ExitCodes.Ok, followedJson.Exit);
            Assert.Equal("1", Envelope(followedJson.StdOut).GetProperty("result").GetProperty("value").GetString());

            CliResult fifoHuman = RunBounded(FifoBoundMs, "--no-color", "inspect", fifo);
            Assert.Equal(ExitCodes.InvalidInput, fifoHuman.Exit);
            Assert.Equal("", fifoHuman.StdOut);
            Assert.Contains("not a regular file", fifoHuman.StdErr);

            CliResult fifoJson = RunBounded(FifoBoundMs, "--json", "inspect", fifo);
            Assert.Equal(ExitCodes.InvalidInput, fifoJson.Exit);
            Assert.Equal("", fifoJson.StdErr);
            JsonElement fifoEnv = Envelope(fifoJson.StdOut);
            Assert.False(fifoEnv.GetProperty("ok").GetBoolean());
            Assert.Equal("not_a_file", fifoEnv.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(JsonValueKind.Null, fifoEnv.GetProperty("result").ValueKind);

            CliResult linkHuman = RunBounded(FifoBoundMs, "--no-color", "get", fifoLink, "A");
            Assert.Equal(ExitCodes.InvalidInput, linkHuman.Exit);
            Assert.Equal("", linkHuman.StdOut);
            Assert.Contains("not a regular file", linkHuman.StdErr);

            CliResult linkJson = RunBounded(FifoBoundMs, "--json", "get", fifoLink, "A");
            Assert.Equal(ExitCodes.InvalidInput, linkJson.Exit);
            Assert.Equal("", linkJson.StdErr);
            JsonElement linkEnv = Envelope(linkJson.StdOut);
            Assert.False(linkEnv.GetProperty("ok").GetBoolean());
            Assert.Equal("not_a_file", linkEnv.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(JsonValueKind.Null, linkEnv.GetProperty("result").ValueKind);

            CliResult diffLeft = RunBounded(FifoBoundMs, "--json", "diff", fifo, regular);
            Assert.Equal(ExitCodes.InvalidInput, diffLeft.Exit);
            Assert.Equal("not_a_file", Envelope(diffLeft.StdOut).GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(JsonValueKind.Null, Envelope(diffLeft.StdOut).GetProperty("result").ValueKind);

            CliResult diffRight = RunBounded(FifoBoundMs, "--json", "diff", regular, fifo);
            Assert.Equal(ExitCodes.InvalidInput, diffRight.Exit);
            Assert.Equal("not_a_file", Envelope(diffRight.StdOut).GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(JsonValueKind.Null, Envelope(diffRight.StdOut).GetProperty("result").ValueKind);
        }
        finally
        {
            DeleteOwnedFifoFixture(root);
        }
    }

    /// <summary>父目录拒绝列目录（RD），文件本身仍可读时 get 必须成功。FindFirstFile 会把这种情况记成退出码 5。</summary>
    [SupportedOSPlatform("windows")]
    [WindowsOnlyFact]
    public void ParentListDenied_GetStillReadsFile()
    {
        string root = Directory.CreateTempSubdirectory("kvx-acl-").FullName;
        string user = WindowsIdentity.GetCurrent().Name;
        bool denied = false;
        try
        {
            string file = Path.Combine(root, "app.env");
            File.WriteAllText(file, "A=1\n");
            RunOwnedIcacls(root, "/deny", $"{user}:(RD)");
            denied = true;

            CliResult result = Run("--json", "get", file, "A");
            Assert.Equal(ExitCodes.Ok, result.Exit);
            Assert.Equal("1", Envelope(result.StdOut).GetProperty("result").GetProperty("value").GetString());
        }
        finally
        {
            try
            {
                if (denied)
                {
                    RunOwnedIcacls(root, "/remove:d", user);
                }
            }
            finally
            {
                DeleteOwnedTempFixture(root, "kvx-acl-");
            }
        }
    }

    [Fact]
    public void SymlinkToRegularFile_IsFollowed()
    {
        using var tmp = new TempDir();
        string file = tmp.Write("app.env", "A=1\n");
        string link = Path.Combine(tmp.Root, "link.env");
        File.CreateSymbolicLink(link, file);

        CliResult human = Run("-q", "get", link, "A");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Equal("1\n", human.StdOut);

        CliResult json = Run("--json", "get", link, "A");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.Equal("1", Envelope(json.StdOut).GetProperty("result").GetProperty("value").GetString());
    }

    [SupportedOSPlatform("windows")]
    [WindowsOnlyFact]
    public void NulAndCon_NotAFile()
    {
        foreach (string device in new[] { "NUL", "CON" })
        {
            CliResult result = RunBounded(FifoBoundMs, "--json", "get", device, "A");
            Assert.Equal(ExitCodes.InvalidInput, result.Exit);
            Assert.Equal("", result.StdErr);
            JsonElement env = Envelope(result.StdOut);
            Assert.False(env.GetProperty("ok").GetBoolean());
            Assert.Equal("not_a_file", env.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        }
    }

    [SupportedOSPlatform("windows")]
    [WindowsOnlyFact]
    public void NamedPipe_NotAFile_DoesNotBlock()
    {
        string name = "kvx-pipe-" + Guid.NewGuid().ToString("N");
        using var server = new System.IO.Pipes.NamedPipeServerStream(
            name,
            System.IO.Pipes.PipeDirection.InOut,
            1,
            System.IO.Pipes.PipeTransmissionMode.Byte,
            System.IO.Pipes.PipeOptions.Asynchronous);
        string path = @"\\.\pipe\" + name;
        CliResult result = RunBounded(FifoBoundMs, "--json", "get", path, "A");
        Assert.Equal(ExitCodes.InvalidInput, result.Exit);
        Assert.Equal("", result.StdErr);
        JsonElement env = Envelope(result.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("not_a_file", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void InvalidLine_Exit3()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("bad.env", "NOSEP\nA=1\n");
        CliResult r = Run("--no-color", "inspect", path);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("invalid line", r.StdErr);
    }

    [Fact]
    public void MissingSubcommand_Exit2()
    {
        CliResult r = Run();
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("缺少子命令", r.StdErr);
    }

    [Fact]
    public void UnknownFlag_Exit2()
    {
        CliResult r = Run("inspect", "--no-such-flag");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("kvx:", r.StdErr);
    }

    [Fact]
    public void NoColor_ErrorHasNoAnsi()
    {
        string path = Path.Combine(Path.GetTempPath(), "kvx-missing-" + Guid.NewGuid().ToString("N") + ".env");
        CliResult r = Run("--no-color", "inspect", path);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.DoesNotContain("\e[", r.StdErr);
        Assert.StartsWith("kvx:", r.StdErr);
    }

    [Fact]
    public void WindowsSlashAndBackslash_SameFile()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", "A=1\n");
        string slash = path.Replace('\\', '/');
        CliResult backslash = Run("inspect", path);
        CliResult forward = Run("inspect", slash);
        Assert.Equal(ExitCodes.Ok, backslash.Exit);
        Assert.Equal(ExitCodes.Ok, forward.Exit);
    }

    [Fact]
    public void CrlfFile_Inspects()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", "A=1\nB=2\n", crlf: true);
        CliResult r = Run("-q", "inspect", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("A\nB\n", r.StdOut);
    }

    [Fact]
    public void BomFile_Inspects()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", "A=1\n", bom: true);
        CliResult r = Run("-q", "inspect", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("A\n", r.StdOut);
    }

    [Fact]
    public void InvalidUtf8_Exit3()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "bad.env");
        File.WriteAllBytes(path, [0x41, 0x3D, 0xFF, 0xFE, 0x0A]);
        CliResult r = Run("--json", "inspect", path);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("invalid_encoding", env.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void GetJson_SuccessShape()
    {
        using var tmp = new TempDir();
        tmp.Write("app.env", AppEnv);
        CliResult r = RunInCwd(tmp.Root, "--json", "get", "app.env", "DB_HOST");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("get", env.GetProperty("command").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        Assert.Equal("localhost", env.GetProperty("result").GetProperty("value").GetString());
        Assert.Equal("", env.GetProperty("result").GetProperty("section").GetString());
        Assert.Equal("DB_HOST", env.GetProperty("result").GetProperty("key").GetString());
    }

    [Fact]
    public void GetSectionQualified_Json()
    {
        using var tmp = new TempDir();
        tmp.Write("app.ini", AppIni);
        CliResult r = RunInCwd(tmp.Root, "--json", "get", "app.ini", "database.host");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("0.12.0", env.GetProperty("version").GetString());
        Assert.Equal("database.host", env.GetProperty("result").GetProperty("key").GetString());
        Assert.Equal("database", env.GetProperty("result").GetProperty("section").GetString());
        Assert.Equal("localhost", env.GetProperty("result").GetProperty("value").GetString());
    }

    [Fact]
    public void GetSectionFlag_SameAsQualified()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.ini", AppIni);
        CliResult byName = Run("--json", "get", path, "database.host");
        CliResult byFlag = Run("--json", "get", "--section", "database", path, "host");
        Assert.Equal(ExitCodes.Ok, byName.Exit);
        Assert.Equal(ExitCodes.Ok, byFlag.Exit);
        Assert.Equal(
            Envelope(byName.StdOut).GetProperty("result").GetProperty("value").GetString(),
            Envelope(byFlag.StdOut).GetProperty("result").GetProperty("value").GetString());
    }

    [Fact]
    public void InspectSection_ListsQualifiedKeys()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.ini", AppIni);
        CliResult quiet = Run("-q", "inspect", path);
        Assert.Equal(ExitCodes.Ok, quiet.Exit);
        Assert.Equal("database.host\ndatabase.port\n", quiet.StdOut);

        CliResult json = Run("--json", "inspect", path);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal("database.host", result.GetProperty("keys")[0].GetString());
        Assert.Equal("database", FindEntry(result, "database.host").GetProperty("section").GetString());
    }

    [Fact]
    public void DiffSection_ComparesQualifiedNames()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.ini", "[database]\nhost=localhost\nport=1433\n");
        string right = tmp.Write("right.ini", "[database]\nhost=db.prod\nuser=app\n");
        CliResult r = Run("--json", "diff", left, right);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal("database.port", result.GetProperty("only_left")[0].GetString());
        Assert.Equal("database.user", result.GetProperty("only_right")[0].GetString());
        Assert.Equal("database.host", result.GetProperty("different")[0].GetProperty("key").GetString());
    }

    [Fact]
    public void GetInvalidSection_Exit3()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.ini", AppIni);
        CliResult empty = Run("--json", "get", "--section", "  ", path, "host");
        Assert.Equal(ExitCodes.InvalidInput, empty.Exit);
        Assert.Equal("invalid_section", Envelope(empty.StdOut).GetProperty("error").GetProperty("code").GetString());

        CliResult bad = Run("--json", "get", "--section", "bad name", path, "host");
        Assert.Equal(ExitCodes.InvalidInput, bad.Exit);
        Assert.Equal("invalid_section", Envelope(bad.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void GetBareLocalKey_InSectionedFile_IsMissing()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.ini", AppIni);
        CliResult r = Run("--json", "get", path, "host");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.False(Envelope(r.StdOut).GetProperty("result").GetProperty("exists").GetBoolean());
    }

    [Fact]
    public void InvalidSectionHeader_Exit3()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("bad.ini", "[]\nA=1\n");
        CliResult r = Run("--json", "inspect", path);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("invalid_line", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void FormatToml_InspectMapsTableAndNormalizesScalars()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.toml", AppToml);
        CliResult json = Run("--reveal", "--json", "--format", "toml", "inspect", path);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.Equal("0.12.0", env.GetProperty("version").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.Equal("localhost", FindEntry(result, "database.host").GetProperty("value").GetString());
        Assert.Equal("1433", FindEntry(result, "database.port").GetProperty("value").GetString());
        Assert.Equal("true", FindEntry(result, "database.enabled").GetProperty("value").GetString());
        Assert.Equal("1.5", FindEntry(result, "database.ratio").GetProperty("value").GetString());
    }

    [Fact]
    public void DefaultDialect_StillAcceptsColon_WithoutFormat()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", "A:1\n");
        CliResult r = Run("-q", "inspect", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("A\n", r.StdOut);
    }

    [Fact]
    public void FormatToml_ColonIsInvalidLine()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.toml", "A: 1\n");
        CliResult r = Run("--json", "--format", "toml", "inspect", path);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("invalid_line", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void UnknownFormat_Exit2()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.toml", "A = 1\n");
        CliResult xml = Run("--no-color", "inspect", "--format", "xml", path);
        Assert.Equal(ExitCodes.Usage, xml.Exit);
        Assert.Contains("kvx:", xml.StdErr);

        CliResult xmlRoot = Run("--no-color", "--format", "xml", "inspect", path);
        Assert.Equal(ExitCodes.Usage, xmlRoot.Exit);
    }

    /// <summary>扩展名不是方言。.toml 不加 --format 仍走 env/INI（冒号、! 注释、不展开 \n）。</summary>
    [Fact]
    public void TomlExtension_WithoutFormat_StaysEnvDialect()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.toml", "! note\nA:1\nB=\"hi\\n\"\n");
        CliResult json = Run("--reveal", "--json", "inspect", path);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal("1", FindEntry(result, "A").GetProperty("value").GetString());
        Assert.Equal("hi\\n", FindEntry(result, "B").GetProperty("value").GetString());

        CliResult toml = Run("--json", "--format", "toml", "inspect", path);
        Assert.Equal(ExitCodes.InvalidInput, toml.Exit);
        Assert.Equal("invalid_line", Envelope(toml.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(toml.StdOut).GetProperty("result").ValueKind);
    }

    /// <summary>显式 --format toml 不看扩展名：.env 里的数组被拒绝，而不是当成 env 值。</summary>
    [Fact]
    public void ExplicitToml_OnEnvExtension_RejectsArray()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", "nums = [1, 2]\n");
        CliResult env = Run("--reveal", "--json", "inspect", path);
        Assert.Equal(ExitCodes.Ok, env.Exit);
        Assert.Equal("[1, 2]", FindEntry(Envelope(env.StdOut).GetProperty("result"), "nums").GetProperty("value").GetString());

        CliResult toml = Run("--json", "inspect", "--format", "toml", path);
        Assert.Equal(ExitCodes.InvalidInput, toml.Exit);
        Assert.Equal("invalid_line", Envelope(toml.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("nums = [1, 2]\n")]
    [InlineData("obj = { a = 1 }\n")]
    [InlineData("msg = \"\"\"hi\"\"\"\n")]
    [InlineData("msg = '''hi'''\n")]
    public void TomlRejectedScalars_Exit3_DoNotPartiallyParse(string body)
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.toml", "host = \"localhost\"\n" + body);
        CliResult json = Run("--json", "--format", "toml", "inspect", path);
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_line", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.Contains("line 2", env.GetProperty("error").GetProperty("message").GetString());

        CliResult human = Run("--no-color", "--format", "toml", "inspect", path);
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.Contains("invalid line 2", human.StdErr);
        Assert.DoesNotContain("localhost", human.StdOut);
    }

    [Theory]
    [InlineData("TOML")]
    [InlineData("Toml")]
    public void FormatToml_MustBeLowercase(string format)
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.toml", "A = 1\n");
        CliResult r = Run("--format", format, "inspect", path);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    [Fact]
    public void KeysStayCaseSensitive_OnWindowsToo()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", "Host=1\nhost=2\nHost=3\n");
        CliResult inspect = Run("--reveal", "--json", "inspect", path);
        Assert.Equal(ExitCodes.Ok, inspect.Exit);
        JsonElement result = Envelope(inspect.StdOut).GetProperty("result");
        Assert.Equal("Host", result.GetProperty("keys")[0].GetString());
        Assert.Equal("host", result.GetProperty("keys")[1].GetString());
        Assert.Equal("3", FindEntry(result, "Host").GetProperty("value").GetString());
        Assert.Equal(2, FindEntry(result, "Host").GetProperty("occurrences").GetInt32());

        CliResult upper = Run("--json", "get", path, "HOST");
        Assert.Equal(ExitCodes.ResultNo, upper.Exit);
        Assert.False(Envelope(upper.StdOut).GetProperty("result").GetProperty("exists").GetBoolean());
        Assert.Equal(JsonValueKind.Null, Envelope(upper.StdOut).GetProperty("result").GetProperty("value").ValueKind);

        CliResult exact = Run("-q", "get", path, "host");
        Assert.Equal(ExitCodes.Ok, exact.Exit);
        Assert.Equal("2\n", exact.StdOut);

        string other = tmp.Write("other.env", "host=1\n");
        CliResult diff = Run("--json", "diff", path, other);
        Assert.Equal(ExitCodes.ResultNo, diff.Exit);
        JsonElement compared = Envelope(diff.StdOut).GetProperty("result");
        Assert.Equal("Host", compared.GetProperty("only_left")[0].GetString());
        Assert.Equal("host", compared.GetProperty("different")[0].GetProperty("key").GetString());
    }

    [Fact]
    public void SectionNamesStayCaseSensitive()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.ini", "[Database]\nhost=localhost\n");
        CliResult hit = Run("--json", "get", path, "Database.host");
        Assert.Equal(ExitCodes.Ok, hit.Exit);
        Assert.Equal("localhost", Envelope(hit.StdOut).GetProperty("result").GetProperty("value").GetString());

        CliResult miss = Run("--json", "get", path, "database.host");
        Assert.Equal(ExitCodes.ResultNo, miss.Exit);
        Assert.False(Envelope(miss.StdOut).GetProperty("result").GetProperty("exists").GetBoolean());
    }

    [Fact]
    public void EmptyValue_DiffersFromMissingKey()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", "EMPTY=\nQUOTED=\"\"\n");
        CliResult present = Run("--json", "get", path, "EMPTY");
        Assert.Equal(ExitCodes.Ok, present.Exit);
        JsonElement hit = Envelope(present.StdOut).GetProperty("result");
        Assert.True(hit.GetProperty("exists").GetBoolean());
        Assert.Equal("", hit.GetProperty("value").GetString());

        CliResult quiet = Run("-q", "get", path, "QUOTED");
        Assert.Equal(ExitCodes.Ok, quiet.Exit);
        Assert.Equal("\n", quiet.StdOut);

        CliResult missing = Run("--json", "-q", "get", path, "MISSING");
        Assert.Equal(ExitCodes.ResultNo, missing.Exit);
        Assert.Equal(JsonValueKind.Null, Envelope(missing.StdOut).GetProperty("result").GetProperty("value").ValueKind);

        CliResult quietMiss = Run("-q", "get", path, "MISSING");
        Assert.Equal(ExitCodes.ResultNo, quietMiss.Exit);
        Assert.Equal("", quietMiss.StdOut);

        CliResult human = Run("--no-color", "get", path, "MISSING");
        Assert.Contains("exists   false", human.StdOut);
        Assert.DoesNotContain("value", human.StdOut);
    }

    [Fact]
    public void TomlEmptyString_DiffersFromMissingKey()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.toml", "name = \"\"\n");
        CliResult present = Run("--json", "--format", "toml", "get", path, "name");
        Assert.Equal(ExitCodes.Ok, present.Exit);
        Assert.Equal("", Envelope(present.StdOut).GetProperty("result").GetProperty("value").GetString());

        CliResult missing = Run("-q", "--format", "toml", "get", path, "other");
        Assert.Equal(ExitCodes.ResultNo, missing.Exit);
        Assert.Equal("", missing.StdOut);
    }

    [Fact]
    public void TomlSectionFlag_RejectsDottedName_IniAllowsIt()
    {
        using var tmp = new TempDir();
        string ini = tmp.Write("app.ini", "[a.b]\nhost=localhost\n");
        CliResult iniHit = Run("--json", "get", "--section", "a.b", ini, "host");
        Assert.Equal(ExitCodes.Ok, iniHit.Exit);
        Assert.Equal("a.b.host", Envelope(iniHit.StdOut).GetProperty("result").GetProperty("key").GetString());
        Assert.Equal("localhost", Envelope(iniHit.StdOut).GetProperty("result").GetProperty("value").GetString());

        string toml = tmp.Write("app.toml", "[database]\nhost = \"localhost\"\n");
        CliResult bad = Run("--json", "get", "--format", "toml", "--section", "a.b", toml, "host");
        Assert.Equal(ExitCodes.InvalidInput, bad.Exit);
        Assert.Equal("invalid_section", Envelope(bad.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(bad.StdOut).GetProperty("result").ValueKind);
    }

    [Fact]
    public void Stdin_IsOneWholeDocument()
    {
        const string doc = "[database]\nhost=localhost\n\n# comment\nport=1433\n";
        CliResult inspect = RunWithStdin(doc, "-q", "inspect", "-");
        Assert.Equal(ExitCodes.Ok, inspect.Exit);
        Assert.Equal("database.host\ndatabase.port\n", inspect.StdOut);

        CliResult get = RunWithStdin(doc, "-q", "get", "-", "database.port");
        Assert.Equal(ExitCodes.Ok, get.Exit);
        Assert.Equal("1433\n", get.StdOut);

        CliResult toml = RunWithStdin("[database]\nhost = \"localhost\"\n", "--json", "--format", "toml", "get", "-", "database.host");
        Assert.Equal(ExitCodes.Ok, toml.Exit);
        JsonElement result = Envelope(toml.StdOut).GetProperty("result");
        Assert.Equal("-", result.GetProperty("source").GetString());
        Assert.Equal("localhost", result.GetProperty("value").GetString());
        Assert.Equal("database", result.GetProperty("section").GetString());
    }

    [Fact]
    public void Quiet_BeatsVerboseAndReveal()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", "PASSWORD=s3cret\nNAME=localhost\n");
        CliResult inspect = Run("-q", "-v", "--reveal", "inspect", path);
        Assert.Equal(ExitCodes.Ok, inspect.Exit);
        Assert.Equal("PASSWORD\nNAME\n", inspect.StdOut);
        Assert.DoesNotContain("s3cret", inspect.StdOut);
        Assert.DoesNotContain("localhost", inspect.StdOut);

        string right = tmp.Write("other.env", "PASSWORD=other\nNAME=remote\n");
        CliResult diff = Run("-q", "-v", "--reveal", "diff", path, right);
        Assert.Equal(ExitCodes.ResultNo, diff.Exit);
        Assert.Equal("~PASSWORD\n~NAME\n", diff.StdOut);
        Assert.DoesNotContain("s3cret", diff.StdOut);
        Assert.DoesNotContain("→", diff.StdOut);
    }

    [Fact]
    public void DiffVerboseAndReveal_ProjectOnlyDifferentValues()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.env", "PASSWORD=super-secret-value\nNAME=abcdefghijklmnopqrstuvwxyz0123\nONLY_LEFT=1\nSAME=1\n");
        string right = tmp.Write("right.env", "PASSWORD=other-secret-value\nNAME=zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz\nONLY_RIGHT=1\nSAME=1\n");

        CliResult plain = Run("--no-color", "diff", left, right);
        Assert.Equal(ExitCodes.ResultNo, plain.Exit);
        Assert.Contains("ONLY_LEFT", plain.StdOut);
        Assert.Contains("PASSWORD", plain.StdOut);
        Assert.DoesNotContain("super-secret-value", plain.StdOut);
        Assert.DoesNotContain("abcdefghijklmnopqrstuvwxyz0123", plain.StdOut);
        Assert.DoesNotContain("→", plain.StdOut);

        CliResult verbose = Run("--no-color", "-v", "diff", left, right);
        Assert.Contains("值不同 2", verbose.StdOut);
        Assert.DoesNotContain("abcdefghijklmnopqrstuvwx…", verbose.StdOut);
        Assert.DoesNotContain("super-secret-value", verbose.StdOut);
        Assert.DoesNotContain("abcdefghijklmnopqrstuvwxyz0123", verbose.StdOut);
        Assert.Contains("ONLY_LEFT", verbose.StdOut);
        Assert.DoesNotContain("ONLY_LEFT  ", verbose.StdOut);

        CliResult reveal = Run("--no-color", "--reveal", "diff", left, right);
        Assert.Contains("super-secret-value", reveal.StdOut);
        Assert.Contains("other-secret-value", reveal.StdOut);
        Assert.Contains("abcdefghijklmnopqrstuvwxyz0123", reveal.StdOut);

        CliResult json = Run("--reveal", "--json", "diff", left, right);
        JsonElement different = Envelope(json.StdOut).GetProperty("result").GetProperty("different");
        Assert.Equal("super-secret-value", different[0].GetProperty("left").GetString());
        Assert.Equal("other-secret-value", different[0].GetProperty("right").GetString());
    }

    [Fact]
    public void Get_PrintsRequestedSecret_JsonIsRaw()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", "PASSWORD=s3cret\n");
        CliResult human = Run("--no-color", "-v", "get", path, "PASSWORD");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Contains("s3cret", human.StdOut);
        Assert.DoesNotContain("********", human.StdOut);

        CliResult json = Run("--json", "-q", "get", path, "PASSWORD");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.Equal("s3cret", Envelope(json.StdOut).GetProperty("result").GetProperty("value").GetString());
        Assert.DoesNotContain("********", json.StdOut);
    }

    [Fact]
    public void InspectVerbose_HidesLongValueUntilRevealed()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", "NAME=abcdefghijklmnopqrstuvwxyz0123\n");
        CliResult r = Run("--no-color", "-v", "inspect", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("NAME", r.StdOut);
        Assert.DoesNotContain("abcdef", r.StdOut);
        Assert.DoesNotContain("abcdef", r.StdErr);
        CliResult revealed = Run("--no-color", "-v", "inspect", "--reveal", path);
        Assert.Equal(ExitCodes.Ok, revealed.Exit);
        Assert.Contains("abcdefghijklmnopqrstuvwxyz0123", revealed.StdOut);
        Assert.DoesNotContain("abcdef", revealed.StdErr);
    }

    [Fact]
    public void EmptyAndWhitespacePath_Exit3()
    {
        CliResult empty = Run("--json", "inspect", "");
        Assert.Equal(ExitCodes.InvalidInput, empty.Exit);
        Assert.Equal("invalid_path", Envelope(empty.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(empty.StdOut).GetProperty("result").ValueKind);

        CliResult blank = Run("--json", "get", "   ", "KEY");
        Assert.Equal(ExitCodes.InvalidInput, blank.Exit);
        Assert.Equal("invalid_path", Envelope(blank.StdOut).GetProperty("error").GetProperty("code").GetString());

        CliResult emptyKey = Run("--json", "get", "app.env", "");
        Assert.Equal(ExitCodes.InvalidInput, emptyKey.Exit);
        Assert.Equal("invalid_key", Envelope(emptyKey.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void MissingFileArgument_AndUnknownSubcommand_Exit2()
    {
        CliResult missing = Run("inspect");
        Assert.Equal(ExitCodes.Usage, missing.Exit);

        CliResult extra = Run("inspect", "a.env", "b.env");
        Assert.Equal(ExitCodes.Usage, extra.Exit);

        CliResult unknown = Run("set");
        Assert.Equal(ExitCodes.Usage, unknown.Exit);

        CliResult format = Run("inspect", "--format");
        Assert.Equal(ExitCodes.Usage, format.Exit);
    }

    /// <summary>
    /// 非法键、节名、表名的诊断只有行号和原因。期望文本是手写字面量，秘密只用于断言它没有出现。
    /// </summary>
    [Fact]
    public void InvalidNames_DoNotEchoRawText_FileAndStdin()
    {
        const string secret = "synthetic-secret";
        const string sectionDoc = "[PASSWORD=synthetic-secret]\n";
        const string keyDoc = "x synthetic-secret=1\n";

        using var tmp = new TempDir();
        string ini = tmp.Write("bad.ini", sectionDoc);
        string iniKey = tmp.Write("bad-key.env", keyDoc);
        string toml = tmp.Write("bad.toml", sectionDoc);
        string tomlKey = tmp.Write("bad-key.toml", "x synthetic-secret = 1\n");

        AssertDiagnosticHidesSecret(Run("--no-color", "inspect", ini), secret, "invalid line 1: invalid section", json: false);
        AssertDiagnosticHidesSecret(Run("--json", "inspect", ini), secret, "invalid line 1: invalid section", json: true);
        AssertDiagnosticHidesSecret(RunWithStdin(sectionDoc, "--no-color", "inspect", "-"), secret, "invalid line 1: invalid section", json: false);
        AssertDiagnosticHidesSecret(RunWithStdin(sectionDoc, "--json", "inspect", "-"), secret, "invalid line 1: invalid section", json: true);
        AssertDiagnosticHidesSecret(RunWithStdin(sectionDoc, "--json", "--format", "toml", "inspect", "-"), secret, "invalid line 1: invalid table", json: true);
        AssertDiagnosticHidesSecret(Run("--no-color", "--format", "toml", "inspect", toml), secret, "invalid line 1: invalid table", json: false);
        AssertDiagnosticHidesSecret(Run("--json", "--format", "toml", "inspect", toml), secret, "invalid line 1: invalid table", json: true);
        AssertDiagnosticHidesSecret(Run("--json", "inspect", iniKey), secret, "invalid line 1: invalid key", json: true);
        AssertDiagnosticHidesSecret(Run("--json", "--format", "toml", "inspect", tomlKey), secret, "invalid line 1: invalid key", json: true);
        AssertDiagnosticHidesSecret(RunWithStdin(keyDoc, "--no-color", "inspect", "-"), secret, "invalid line 1: invalid key", json: false);

        CliResult sectionFlag = Run("--json", "get", "--section", "PASSWORD=synthetic-secret", ini, "host");
        Assert.Equal(ExitCodes.InvalidInput, sectionFlag.Exit);
        Assert.Equal("invalid_section", Envelope(sectionFlag.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("invalid section", Envelope(sectionFlag.StdOut).GetProperty("error").GetProperty("message").GetString());
        Assert.DoesNotContain(secret, sectionFlag.StdOut);
        Assert.DoesNotContain(secret, sectionFlag.StdErr);
    }

    private static void AssertDiagnosticHidesSecret(CliResult result, string secret, string reason, bool json)
    {
        Assert.Equal(ExitCodes.InvalidInput, result.Exit);
        Assert.DoesNotContain(secret, result.StdOut);
        Assert.DoesNotContain(secret, result.StdErr);
        if (json)
        {
            Assert.Equal("", result.StdErr);
            JsonElement env = Envelope(result.StdOut);
            Assert.False(env.GetProperty("ok").GetBoolean());
            Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
            Assert.Equal("invalid_line", env.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(reason, env.GetProperty("error").GetProperty("message").GetString());
            return;
        }

        Assert.Equal("", result.StdOut);
        Assert.Equal("kvx: " + reason + "\n", result.StdErr);
    }

    [Fact]
    public void InvalidLine_DoesNotEmitEarlierKeys()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("bad.env", "A=1\nNOSEP\nB=2\n");
        CliResult human = Run("--no-color", "inspect", path);
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.Contains("invalid line 2", human.StdErr);
        Assert.DoesNotContain("\nA\n", "\n" + human.StdOut);
    }

    [Fact]
    public void CommentsOnly_AndEmptyFile_Exit0()
    {
        using var tmp = new TempDir();
        string empty = tmp.Write("empty.env", "");
        CliResult none = Run("--no-color", "inspect", empty);
        Assert.Equal(ExitCodes.Ok, none.Exit);
        Assert.Contains("count        0", none.StdOut);

        string comments = tmp.Write("notes.env", "# only\n\n! skip\n");
        CliResult quiet = Run("-q", "inspect", comments);
        Assert.Equal(ExitCodes.Ok, quiet.Exit);
        Assert.Equal("", quiet.StdOut);
    }

    [Fact]
    public void BomAndCrlf_Together()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", "A=1\nB=你好\n", crlf: true, bom: true);
        CliResult r = Run("--reveal", "--json", "inspect", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("你好", FindEntry(Envelope(r.StdOut).GetProperty("result"), "B").GetProperty("value").GetString());
    }

    [Fact]
    public void DuplicateQualifiedNames_KeepFirstSeenOrder()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.ini", "[b]\nx=1\n[a]\nx=1\n[b]\nx=9\n");
        CliResult inspect = Run("--reveal", "--json", "inspect", left);
        JsonElement keys = Envelope(inspect.StdOut).GetProperty("result").GetProperty("keys");
        Assert.Equal("b.x", keys[0].GetString());
        Assert.Equal("a.x", keys[1].GetString());
        Assert.Equal("9", FindEntry(Envelope(inspect.StdOut).GetProperty("result"), "b.x").GetProperty("value").GetString());

        string right = tmp.Write("right.ini", "[a]\nx=1\n");
        CliResult diff = Run("-q", "diff", left, right);
        Assert.Equal(ExitCodes.ResultNo, diff.Exit);
        Assert.Equal("-b.x\n", diff.StdOut);
    }

    /// <summary>
    /// '|' 在 Windows 上是非法路径字符，必须是 invalid_path（3），不能记成权限或不存在。
    /// Unix 上它是普通文件名，应能读到键。
    /// </summary>
    [Fact]
    public void PipeCharacterInName_FollowsCurrentPlatform()
    {
        using var tmp = new TempDir();
        const string name = "kvx-pipe|name.env";
        if (OperatingSystem.IsWindows())
        {
            string path = tmp.Root + Path.DirectorySeparatorChar + name;
            CliResult r = Run("--json", "inspect", path);
            Assert.Equal(ExitCodes.InvalidInput, r.Exit);
            Assert.Equal("invalid_path", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(JsonValueKind.Null, Envelope(r.StdOut).GetProperty("result").ValueKind);
            return;
        }

        string unixPath = tmp.Write(name, "A=1\n");
        CliResult ok = Run("-q", "inspect", unixPath);
        Assert.Equal(ExitCodes.Ok, ok.Exit);
        Assert.Equal("A\n", ok.StdOut);
    }

    [Fact]
    public void PermissionDenied_Exit5_WhenReadIsBlocked()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("secret.env", "SECRET=1\n");
        Assert.True(TryDenyRead(path), "当前进程无法构造不可读文件，权限场景未实跑");
        try
        {
            CliResult human = Run("--no-color", "inspect", path);
            Assert.Equal(ExitCodes.PermissionDenied, human.Exit);
            Assert.Equal("", human.StdOut);
            Assert.Contains("permission denied", human.StdErr);
            Assert.DoesNotContain("SECRET", human.StdOut);

            CliResult json = Run("--json", "get", path, "SECRET");
            Assert.Equal(ExitCodes.PermissionDenied, json.Exit);
            JsonElement env = Envelope(json.StdOut);
            Assert.Equal("permission_denied", env.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        }
        finally
        {
            RestoreRead(path);
        }
    }

    [Fact]
    public void StdinPipe_InvalidUtf8_BomAndChinese()
    {
        CliResult bad = RunPipe([0x41, 0x3D, 0xFF, 0x0A], "--json", "inspect", "-");
        Assert.Equal(ExitCodes.InvalidInput, bad.Exit);
        JsonElement env = Envelope(bad.StdOut);
        Assert.Equal("invalid_encoding", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.Equal("", bad.StdErr);

        CliResult bom = RunPipe([0xEF, 0xBB, 0xBF, (byte)'A', (byte)'=', (byte)'1', (byte)'\n'], "-q", "inspect", "-");
        Assert.Equal(ExitCodes.Ok, bom.Exit);
        Assert.Equal("A\n", bom.StdOut);

        byte[] chinese = Encoding.UTF8.GetBytes("GREETING=你好\n");
        CliResult text = RunPipe(chinese, "--json", "get", "-", "GREETING");
        Assert.Equal(ExitCodes.Ok, text.Exit);
        Assert.Equal("你好", Envelope(text.StdOut).GetProperty("result").GetProperty("value").GetString());
    }

    /// <summary>管道上的 JSON 必须是 UTF-8 字节，不能随 Windows 控制台代码页变成 GBK。</summary>
    [Fact]
    public void RedirectedStdout_JsonAndHelp_AreUtf8()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", "GREETING=你好\n");
        byte[] json = RunPipeRaw("--json", "get", path, "GREETING");
        Assert.True(ContainsBytes(json, [0xE4, 0xBD, 0xA0, 0xE5, 0xA5, 0xBD]));
        Assert.False(ContainsBytes(json, [0xC4, 0xE3, 0xBA, 0xC3]));

        byte[] help = RunPipeRaw("--help");
        Assert.True(ContainsBytes(help, [0xE7, 0xA4, 0xBA, 0xE4, 0xBE, 0x8B]));
    }

    private static bool ContainsBytes(byte[] haystack, byte[] needle)
    {
        if (needle.Length == 0 || haystack.Length < needle.Length)
        {
            return false;
        }

        for (int i = 0; i <= haystack.Length - needle.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return true;
            }
        }

        return false;
    }

    private static byte[] RunPipeRaw(params string[] args)
    {
        (byte[] stdout, _, int _) = StartPipe(null, args);
        return stdout;
    }

    private static CliResult RunPipe(byte[] stdin, params string[] args)
    {
        (byte[] stdout, byte[] stderr, int exit) = StartPipe(stdin, args);
        return new CliResult(
            exit,
            Encoding.UTF8.GetString(stdout).ReplaceLineEndings("\n"),
            Encoding.UTF8.GetString(stderr).ReplaceLineEndings("\n"));
    }

    private static (byte[] Stdout, byte[] Stderr, int Exit) StartPipe(byte[]? stdin, string[] args)
    {
        string exe = KvxExe();
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 kvx");
        if (stdin is not null)
        {
            process.StandardInput.BaseStream.Write(stdin);
        }

        process.StandardInput.Close();
        using var stdout = new MemoryStream();
        using var stderr = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(stdout);
        process.StandardError.BaseStream.CopyTo(stderr);
        if (!process.WaitForExit(20_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("kvx 管道测试超时");
        }

        return (stdout.ToArray(), stderr.ToArray(), process.ExitCode);
    }

    private static string KvxExe()
    {
        var baseDir = new DirectoryInfo(AppContext.BaseDirectory);
        string config = baseDir.Parent!.Name;
        string file = OperatingSystem.IsWindows() ? "kvx.exe" : "kvx";
        string exe = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "Kvx", "bin", config, "net10.0", file));
        Assert.True(File.Exists(exe), $"找不到 kvx 可执行文件：{exe}");
        return exe;
    }

    /// <summary>构造当前平台上读会被拒绝的文件。失败时返回 false，调用方不得把该情况当成退出码 5。</summary>
    private static bool TryDenyRead(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var info = new FileInfo(path);
            FileSecurity security = info.GetAccessControl(AccessControlSections.Access);
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            security.AddAccessRule(new FileSystemAccessRule(
                identity.User!,
                FileSystemRights.ReadData,
                AccessControlType.Deny));
            info.SetAccessControl(security);
        }
        else
        {
            File.SetUnixFileMode(path, UnixFileMode.None);
        }

        try
        {
            _ = File.ReadAllBytes(path);
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static void RestoreRead(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var info = new FileInfo(path);
            FileSecurity security = info.GetAccessControl(AccessControlSections.Access);
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            security.RemoveAccessRule(new FileSystemAccessRule(
                identity.User!,
                FileSystemRights.ReadData,
                AccessControlType.Deny));
            info.SetAccessControl(security);
            return;
        }

        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static JsonElement FindEntry(JsonElement inspectResult, string key)
    {
        foreach (JsonElement e in inspectResult.GetProperty("entries").EnumerateArray())
        {
            if (e.GetProperty("key").GetString() == key)
            {
                return e;
            }
        }

        throw new InvalidOperationException($"missing entry {key}");
    }

    private const int FifoBoundMs = 5_000;

    private static void CreateFifo(string path)
    {
        var start = new ProcessStartInfo("mkfifo")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("-m");
        start.ArgumentList.Add("600");
        start.ArgumentList.Add(path);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 mkfifo");
        Task<string> error = process.StandardError.ReadToEndAsync();
        _ = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(FifoBoundMs))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(FifoBoundMs);
            throw new TimeoutException("mkfifo 超时，已终止");
        }

        if (!error.Wait(FifoBoundMs))
        {
            throw new TimeoutException("mkfifo 错误输出未排空");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"mkfifo 失败：{error.Result}");
        }
    }

    /// <summary>用系统 stat 确认夹具类型。默认不跟随符号链接，也不打开 FIFO。</summary>
    private static string StatFileType(string path)
    {
        var start = new ProcessStartInfo("stat")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (OperatingSystem.IsLinux())
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("%F");
        }
        else
        {
            start.ArgumentList.Add("-f");
            start.ArgumentList.Add("%HT");
        }

        start.ArgumentList.Add(path);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 stat");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(FifoBoundMs))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(FifoBoundMs);
            throw new TimeoutException("stat 超时，已终止");
        }

        if (!Task.WaitAll([output, error], FifoBoundMs))
        {
            throw new TimeoutException("stat 输出未排空");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"stat 失败：{error.Result}");
        }

        return output.Result.Trim();
    }

    /// <summary>外部 kvx。先等退出再读完输出；超时则杀掉整个进程树，避免卡在 FIFO 的 open 上。</summary>
    private static CliResult RunBounded(int timeoutMs, params string[] args)
    {
        var start = new ProcessStartInfo(KvxExe())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 kvx");
        process.StandardInput.Close();
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        bool exited = false;
        try
        {
            exited = process.WaitForExit(timeoutMs);
            if (!exited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(timeoutMs);
            }
            else
            {
                process.WaitForExit();
            }

            if (!Task.WaitAll([stdout, stderr], timeoutMs))
            {
                throw new TimeoutException("kvx 输出未在期限内排空");
            }

            if (!exited)
            {
                throw new TimeoutException("kvx 在期限内未退出，已终止进程树");
            }

            return new CliResult(
                process.ExitCode,
                stdout.Result.ReplaceLineEndings("\n"),
                stderr.Result.ReplaceLineEndings("\n"));
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }

                process.WaitForExit(timeoutMs);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void RunOwnedIcacls(string root, params string[] args)
    {
        string name = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (!name.StartsWith("kvx-acl-", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"拒绝操作非本用例目录：{root}");
        }

        string exe = Path.Combine(Environment.SystemDirectory, "icacls.exe");
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(root);
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 icacls");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(FifoBoundMs))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(FifoBoundMs);
            throw new TimeoutException("icacls 超时，已终止");
        }

        if (!Task.WaitAll([stdout, stderr], FifoBoundMs))
        {
            throw new TimeoutException("icacls 输出未排空");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"icacls 失败：{stdout.Result} {stderr.Result}");
        }
    }

    private static void DeleteOwnedFifoFixture(string root) => DeleteOwnedTempFixture(root, "kvx-fifo-");

    private static void DeleteOwnedTempFixture(string root, string prefix)
    {
        string name = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (!name.StartsWith(prefix, StringComparison.Ordinal) || !Directory.Exists(root))
        {
            return;
        }

        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Directory.Delete(root, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException) when (attempt < 4)
            {
                Thread.Sleep(50);
            }
        }
    }
}

/// <summary>非 POSIX 上 Skip，避免用例体直接 return 被记成通过。</summary>
internal sealed class UnixOnlyFactAttribute : FactAttribute
{
    public UnixOnlyFactAttribute()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            Skip = "需要 Linux 或 macOS 实跑 FIFO";
        }
    }
}

/// <summary>仅 Windows 执行；其他平台 Skip。</summary>
internal sealed class WindowsOnlyFactAttribute : FactAttribute
{
    public WindowsOnlyFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "仅 Windows";
        }
    }
}
