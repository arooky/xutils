using System.Text;
using System.Text.Json;
using Kvx;

namespace Kvx.Tests;

/// <summary>
/// 命令级测试（conventions §6：覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// Console 重定向为进程级共享状态，全部用例经全局锁串行执行。读文件是 I/O。
/// </summary>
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

    [Theory]
    [InlineData("-V")]
    [InlineData("--version")]
    public void Version_PrintsToolAndSemver(string flag)
    {
        CliResult r = Run(flag);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("kvx 0.1.0\n", r.StdOut);
    }

    [Theory]
    [InlineData("kvx inspect app.env")]
    [InlineData("kvx get app.env DB_HOST")]
    public void Help_ContainsRootExamples(string expectedExample)
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("kvx", r.StdOut);
        Assert.Contains("示例:", r.StdOut);
        Assert.Contains(expectedExample, r.StdOut);
    }

    [Fact]
    public void Help_ContainsExitCodeTable()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("退出码:", r.StdOut);
        Assert.Contains("2    用法错误", r.StdOut);
        Assert.Contains("4    资源不存在", r.StdOut);
    }

    [Fact]
    public void InspectHelp_ContainsExamples()
    {
        CliResult r = Run("inspect", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("kvx inspect app.env", r.StdOut);
        Assert.Contains("kvx inspect --json app.env", r.StdOut);
    }

    [Fact]
    public void GetHelp_ContainsExamples()
    {
        CliResult r = Run("get", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("kvx get app.env DB_HOST", r.StdOut);
        Assert.Contains("kvx get --json app.env DB_HOST", r.StdOut);
    }

    [Fact]
    public void DiffHelp_ContainsExamples()
    {
        CliResult r = Run("diff", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("kvx diff dev.env prod.env", r.StdOut);
        Assert.Contains("kvx --json diff dev.env prod.env", r.StdOut);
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
    }

    [Fact]
    public void InspectJson_HasFullValuesAndEnvelope()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", AppEnv);
        CliResult r = Run("--json", "inspect", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("kvx", env.GetProperty("tool").GetString());
        Assert.Equal("0.1.0", env.GetProperty("version").GetString());
        Assert.Equal("inspect", env.GetProperty("command").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
        JsonElement result = env.GetProperty("result");
        Assert.Equal(5, result.GetProperty("count").GetInt32());
        Assert.Equal(1, result.GetProperty("duplicate_count").GetInt32());
        Assert.Equal("s3cret", FindEntry(result, "PASSWORD").GetProperty("value").GetString());
        Assert.Equal("2", FindEntry(result, "RETRY").GetProperty("value").GetString());
        Assert.Equal(2, FindEntry(result, "RETRY").GetProperty("occurrences").GetInt32());
        Assert.Equal("你好", FindEntry(result, "GREETING").GetProperty("value").GetString());
    }

    [Fact]
    public void InspectVerbose_MasksPassword_DoesNotPrintFullSecret()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", AppEnv);
        CliResult r = Run("--no-color", "-v", "inspect", path);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("localhost", r.StdOut);
        Assert.Contains("********", r.StdOut);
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
    public void DiffStdin_Exit3()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("a.env", "A=1\n");
        CliResult r = Run("diff", "-", path);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("stdin", r.StdErr);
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

    [Fact]
    public void InvalidLine_Exit3()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("bad.env", "[section]\nA=1\n");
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
}
