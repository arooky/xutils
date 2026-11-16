using System.CommandLine;
using System.CommandLine.Completions;
using System.Text;
using System.Text.Json;

namespace Kvx.Tests;

/// <summary>--format auto 的纯函数决策（设计文档 §2.4.2）：只看 flag 与 token 字符串，不碰磁盘。</summary>
public class InputFormatTests
{
    [Theory]
    [InlineData("app.toml", true)]
    [InlineData("APP.TOML", true)]
    [InlineData("conf/App.Toml", true)]
    [InlineData("app.env", false)]
    [InlineData("app.ENV", false)]
    [InlineData("app.ini", false)]
    [InlineData("App.Ini", false)]
    [InlineData(".env", false)]
    [InlineData(".ENV", false)]
    [InlineData("conf/.env", false)]
    [InlineData("dir.toml/app.ini", false)]
    public void Auto_InfersFromWhitelistedSuffix(string token, bool expectToml)
        => Assert.Equal(expectToml, InputFormat.Resolve("auto", token) == KvDialect.Toml);

    [Theory]
    [InlineData(".env.local")]
    [InlineData("app.env.local")]
    [InlineData("config")]
    [InlineData("app.")]
    [InlineData("app.xml")]
    [InlineData("app.json")]
    [InlineData("app.properties")]
    [InlineData("app.toml.bak")]
    [InlineData("conf.toml/")]
    [InlineData("./-")]
    public void Auto_RejectsOtherSuffixes_WithoutFallback(string token)
    {
        KvxException e = Assert.Throws<KvxException>(() => InputFormat.Resolve("auto", token));
        Assert.Equal("unsupported_format", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    [Fact]
    public void Auto_ExactDash_IsUsage()
    {
        KvxException e = Assert.Throws<KvxException>(() => InputFormat.Resolve("auto", "-"));
        Assert.Equal("usage", e.Code);
        Assert.Equal(ExitCodes.Usage, e.ExitCode);
    }

    [Theory]
    [InlineData(null, "app.toml", false)]
    [InlineData(null, "-", false)]
    [InlineData(null, "config", false)]
    [InlineData("toml", "app.env", true)]
    [InlineData("toml", "app.ini", true)]
    [InlineData("toml", "-", true)]
    [InlineData("toml", "config", true)]
    public void DefaultAndExplicitToml_IgnoreFileName(string? flag, string token, bool expectToml)
        => Assert.Equal(expectToml, InputFormat.Resolve(flag, token) == KvDialect.Toml);

    [WindowsOnlyFact]
    public void Auto_WindowsBackslashPath_UsesFileName()
    {
        Assert.Equal(KvDialect.Toml, InputFormat.Resolve("auto", @"C:\conf\app.toml"));
        Assert.Equal(KvDialect.EnvIni, InputFormat.Resolve("auto", @"conf.toml\.env"));
    }
}

/// <summary>--format auto 的命令级行为（设计文档 v0.6）。</summary>
[Collection("KvxConsole")]
public class FormatAutoCliTests
{
    private const string SyntheticSecret = "synthetic-auto-secret-zzzz";

    [Fact]
    public void AutoToml_IsByteIdenticalToExplicitToml()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.toml", "[database]\nhost = \"localhost\"\nport = 1433\nssl = true\n");
        CliResult auto = KvxCli.Run("--json", "--format", "auto", "inspect", path);
        CliResult toml = KvxCli.Run("--json", "--format", "toml", "inspect", path);
        Assert.Equal(ExitCodes.Ok, auto.Exit);
        Assert.Equal(toml.StdOut, auto.StdOut);
        JsonElement result = Envelope(auto.StdOut).GetProperty("result");
        Assert.Equal("database.host", result.GetProperty("keys")[0].GetString());
        Assert.Equal("1433", result.GetProperty("entries")[1].GetProperty("value").GetString());

        CliResult human = KvxCli.Run("--no-color", "inspect", "--format", "auto", path);
        Assert.Equal(KvxCli.Run("--no-color", "inspect", "--format", "toml", path).StdOut, human.StdOut);
    }

    [Theory]
    [InlineData("app.env")]
    [InlineData("app.ini")]
    [InlineData("APP.INI")]
    [InlineData(".env")]
    [InlineData(".ENV")]
    public void AutoEnvIni_IsByteIdenticalToDefault(string name)
    {
        using var tmp = new TempDir();
        string path = tmp.Write(name, "A:1\n! note\n[database]\nhost=\"localhost\"\n");
        CliResult auto = KvxCli.Run("--json", "inspect", "--format", "auto", path);
        CliResult plain = KvxCli.Run("--json", "inspect", path);
        Assert.Equal(ExitCodes.Ok, auto.Exit);
        Assert.Equal(plain.StdOut, auto.StdOut);
        Assert.Equal("database.host", Envelope(auto.StdOut).GetProperty("result").GetProperty("keys")[1].GetString());
    }

    [Theory]
    [InlineData("APP.TOML")]
    [InlineData("App.Toml")]
    public void AutoToml_SuffixIsCaseInsensitive(string name)
    {
        using var tmp = new TempDir();
        string path = tmp.Write(name, "A:1\n");
        CliResult r = KvxCli.Run("--json", "--format", "auto", "inspect", path);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("invalid_line", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData(".env.local")]
    [InlineData("config")]
    [InlineData("app.xml")]
    [InlineData("app.properties")]
    public void AutoUnsupported_Exit3_NoFallback(string name)
    {
        using var tmp = new TempDir();
        string path = tmp.Write(name, "A=1\n");
        CliResult json = KvxCli.Run("--json", "--format", "auto", "inspect", path);
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.Equal("inspect", env.GetProperty("command").GetString());
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.Equal("unsupported_format", env.GetProperty("error").GetProperty("code").GetString());

        CliResult human = KvxCli.Run("--no-color", "--format", "auto", "get", path, "A");
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.Equal($"kvx: --format auto cannot infer a dialect from file name: '{path}'\n", human.StdErr);

        CliResult plain = KvxCli.Run("--json", "inspect", path);
        Assert.Equal(ExitCodes.Ok, plain.Exit);
    }

    /// <summary>后缀在读取前裁决：不存在的 .xml 也是 unsupported_format，不是 not_found。</summary>
    [Fact]
    public void AutoUnsupported_DecidedBeforeRead()
    {
        using var tmp = new TempDir();
        string missing = Path.Combine(tmp.Root, "missing.xml");
        CliResult r = KvxCli.Run("--json", "--format", "auto", "inspect", missing);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("unsupported_format", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());

        string missingToml = Path.Combine(tmp.Root, "missing.toml");
        CliResult notFound = KvxCli.Run("--json", "--format", "auto", "inspect", missingToml);
        Assert.Equal(ExitCodes.NotFound, notFound.Exit);
        Assert.Equal("not_found", Envelope(notFound.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    /// <summary>显式 toml 无视误导后缀；同一文件 auto 按 .env 走 env/INI。</summary>
    [Fact]
    public void MisleadingSuffix_ExplicitTomlWins()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.env", "[t]\nflag = true\nnum = 1.50\n");
        CliResult toml = KvxCli.Run("--json", "--format", "toml", "get", path, "t.num");
        Assert.Equal(ExitCodes.Ok, toml.Exit);
        Assert.Equal("1.50", Envelope(toml.StdOut).GetProperty("result").GetProperty("value").GetString());

        string arrays = tmp.Write("arr.env", "nums = [1, 2]\n");
        CliResult autoEnv = KvxCli.Run("--json", "--format", "auto", "inspect", arrays);
        Assert.Equal(ExitCodes.Ok, autoEnv.Exit);
        CliResult explicitToml = KvxCli.Run("--json", "--format", "toml", "inspect", arrays);
        Assert.Equal(ExitCodes.InvalidInput, explicitToml.Exit);
        Assert.Equal("invalid_line", Envelope(explicitToml.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    /// <summary>不传 --format 时不因文件名改变行为：.toml 仍按 env/INI。</summary>
    [Fact]
    public void Default_StillIgnoresTomlSuffix()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.toml", "A:1\n");
        CliResult plain = KvxCli.Run("--json", "inspect", path);
        Assert.Equal(ExitCodes.Ok, plain.Exit);
        CliResult auto = KvxCli.Run("--json", "--format", "auto", "inspect", path);
        Assert.Equal(ExitCodes.InvalidInput, auto.Exit);
    }

    [Theory]
    [InlineData("app.toml", "[db]\r\nname = \"数据库-主\"\r\n")]
    [InlineData("app.ini", "[db]\r\nname=数据库-主\r\n")]
    [InlineData("app.env", "db.name=数据库-主\r\n")]
    public void Auto_BomCrlfChinese(string name, string body)
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, name);
        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(body)]);
        CliResult r = KvxCli.Run("--json", "--format", "auto", "get", path, "db.name");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("数据库-主", Envelope(r.StdOut).GetProperty("result").GetProperty("value").GetString());
    }

    [Fact]
    public void Auto_InvalidUtf8_StillInvalidEncoding()
    {
        using var tmp = new TempDir();
        string path = Path.Combine(tmp.Root, "bad.toml");
        File.WriteAllBytes(path, [0xFF, 0xFE]);
        CliResult r = KvxCli.Run("--json", "--format", "auto", "inspect", path);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("invalid_encoding", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    /// <summary>--section 按推断后的真实方言校验：.toml 拒绝点分节名，.ini 允许。</summary>
    [Fact]
    public void AutoSection_ValidatesAgainstResolvedDialect()
    {
        using var tmp = new TempDir();
        string toml = tmp.Write("app.toml", "[database]\nhost = \"localhost\"\n");
        CliResult bad = KvxCli.Run("--json", "get", "--format", "auto", "--section", "a.b", toml, "host");
        Assert.Equal(ExitCodes.InvalidInput, bad.Exit);
        Assert.Equal("invalid_section", Envelope(bad.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(bad.StdOut).GetProperty("result").ValueKind);

        CliResult hit = KvxCli.Run("--json", "get", "--format", "auto", "--section", "database", toml, "host");
        Assert.Equal(ExitCodes.Ok, hit.Exit);
        Assert.Equal("localhost", Envelope(hit.StdOut).GetProperty("result").GetProperty("value").GetString());

        string ini = tmp.Write("app.ini", "[a.b]\nhost=localhost\n");
        CliResult iniHit = KvxCli.Run("--json", "get", "--format", "auto", "--section", "a.b", ini, "host");
        Assert.Equal(ExitCodes.Ok, iniHit.Exit);
        Assert.Equal("a.b.host", Envelope(iniHit.StdOut).GetProperty("result").GetProperty("key").GetString());

        string env = tmp.Write("APP.ENV", "[a.b]\nhost=localhost\n");
        CliResult envHit = KvxCli.Run("--json", "--format", "auto", "get", "--section", "a.b", env, "host");
        Assert.Equal(ExitCodes.Ok, envHit.Exit);
    }

    [Fact]
    public void AutoDiff_SameDialect_Compares()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.toml", "[db]\nhost = \"a\"\nonly_l = 1\n");
        string right = tmp.Write("RIGHT.TOML", "[db]\nhost = \"b\"\nonly_r = true\n");
        CliResult json = KvxCli.Run("--json", "diff", "--format", "auto", left, right);
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal("db.only_l", result.GetProperty("only_left")[0].GetString());
        Assert.Equal("db.only_r", result.GetProperty("only_right")[0].GetString());
        Assert.Equal("db.host", result.GetProperty("different")[0].GetProperty("key").GetString());
        Assert.Equal(KvxCli.Run("--json", "diff", "--format", "toml", left, right).StdOut, json.StdOut);

        string env = tmp.Write("dev.env", "[db]\nhost=a\n");
        string ini = tmp.Write("prod.ini", "[db]\nhost=a\n");
        CliResult same = KvxCli.Run("--no-color", "-q", "--format", "auto", "diff", env, ini);
        Assert.Equal(ExitCodes.Ok, same.Exit);
        Assert.Equal("", same.StdOut);
    }

    [Theory]
    [InlineData("left.toml", "right.env")]
    [InlineData("left.ini", "right.toml")]
    public void AutoDiff_MixedDialect_UsageBeforeRead(string leftName, string rightName)
    {
        using var tmp = new TempDir();
        string left = Path.Combine(tmp.Root, leftName);
        string right = Path.Combine(tmp.Root, rightName);
        CliResult json = KvxCli.Run("--json", "--format", "auto", "diff", left, right);
        Assert.Equal(ExitCodes.Usage, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.Equal("diff", env.GetProperty("command").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.Equal("usage", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("--format auto resolved different dialects for left and right",
            env.GetProperty("error").GetProperty("message").GetString());

        CliResult human = KvxCli.Run("--no-color", "diff", "--format", "auto", left, right);
        Assert.Equal(ExitCodes.Usage, human.Exit);
        Assert.Equal("kvx: --format auto resolved different dialects for left and right\n", human.StdErr);
    }

    [Fact]
    public void AutoDiff_SuffixesResolvedLeftToRight_BeforeRead()
    {
        using var tmp = new TempDir();
        string yamlLeft = Path.Combine(tmp.Root, "left.xml");
        string yamlRight = Path.Combine(tmp.Root, "right.xml");
        string missingEnv = Path.Combine(tmp.Root, "missing.env");

        CliResult leftBad = KvxCli.Run("--json", "--format", "auto", "diff", yamlLeft, yamlRight);
        Assert.Equal(ExitCodes.InvalidInput, leftBad.Exit);
        JsonElement leftErr = Envelope(leftBad.StdOut).GetProperty("error");
        Assert.Equal("unsupported_format", leftErr.GetProperty("code").GetString());
        Assert.Contains(yamlLeft, leftErr.GetProperty("message").GetString());

        CliResult rightBad = KvxCli.Run("--json", "--format", "auto", "diff", missingEnv, yamlRight);
        Assert.Equal(ExitCodes.InvalidInput, rightBad.Exit);
        JsonElement rightErr = Envelope(rightBad.StdOut).GetProperty("error");
        Assert.Equal("unsupported_format", rightErr.GetProperty("code").GetString());
        Assert.Contains(yamlRight, rightErr.GetProperty("message").GetString());
    }

    /// <summary>同方言时仍严格左→右：左侧解析错误优先于右侧缺失，左侧缺失优先于右侧解析错误。</summary>
    [Fact]
    public void AutoDiff_LeftErrorWins()
    {
        using var tmp = new TempDir();
        string badLeft = tmp.Write("bad.toml", "A:1\n");
        string missingRight = Path.Combine(tmp.Root, "missing.toml");
        CliResult leftLine = KvxCli.Run("--json", "--format", "auto", "diff", badLeft, missingRight);
        Assert.Equal(ExitCodes.InvalidInput, leftLine.Exit);
        Assert.Equal("invalid_line", Envelope(leftLine.StdOut).GetProperty("error").GetProperty("code").GetString());

        CliResult leftMissing = KvxCli.Run("--json", "--format", "auto", "diff", missingRight, badLeft);
        Assert.Equal(ExitCodes.NotFound, leftMissing.Exit);
        Assert.Equal("not_found", Envelope(leftMissing.StdOut).GetProperty("error").GetProperty("code").GetString());

        string badRight = tmp.Write("bad2.toml", "[[x]]\n");
        string good = tmp.Write("good.toml", "A = 1\n");
        CliResult rightLine = KvxCli.Run("--json", "--format", "auto", "diff", good, badRight);
        Assert.Equal(ExitCodes.InvalidInput, rightLine.Exit);
        Assert.Equal("invalid_line", Envelope(rightLine.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void AutoStdin_InProcess_IsUsageWithEnvelope()
    {
        CliResult inspect = KvxCli.RunWithStdin("A=1\n", "--json", "--format", "auto", "inspect", "-");
        Assert.Equal(ExitCodes.Usage, inspect.Exit);
        JsonElement env = Envelope(inspect.StdOut);
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.Equal("usage", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("--format auto cannot infer a dialect from stdin '-'", env.GetProperty("error").GetProperty("message").GetString());

        CliResult get = KvxCli.RunWithStdin("A=1\n", "--no-color", "get", "--format", "auto", "-", "A");
        Assert.Equal(ExitCodes.Usage, get.Exit);
        Assert.Equal("", get.StdOut);
        Assert.Equal("kvx: --format auto cannot infer a dialect from stdin '-'\n", get.StdErr);

        CliResult explicitToml = KvxCli.RunWithStdin("A = 1\n", "-q", "--format", "toml", "get", "-", "A");
        Assert.Equal(ExitCodes.Ok, explicitToml.Exit);
        Assert.Equal("1\n", explicitToml.StdOut);

        CliResult plain = KvxCli.RunWithStdin("A:1\n", "-q", "get", "-", "A");
        Assert.Equal(ExitCodes.Ok, plain.Exit);
        Assert.Equal("1\n", plain.StdOut);
    }

    [Fact]
    public void AutoDashFile_IsPathWithoutSuffix()
    {
        using var tmp = new TempDir();
        tmp.Write("-", "A=1\n");
        string other = tmp.Write("other.env", "A=1\n");
        string dotDash = Path.Combine(tmp.Root, "-");
        CliResult r = KvxCli.Run("--json", "--format", "auto", "diff", dotDash, other);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("unsupported_format", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void AutoToml_HumanProjection_QuietVerboseReveal()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.toml", $"[db]\npassword = \"{SyntheticSecret}\"\nhost = \"localhost\"\n");

        CliResult plain = KvxCli.Run("--no-color", "--format", "auto", "inspect", path);
        Assert.Equal(ExitCodes.Ok, plain.Exit);
        Assert.Contains("db.password", plain.StdOut);
        Assert.DoesNotContain(SyntheticSecret, plain.StdOut);
        Assert.DoesNotContain("localhost", plain.StdOut);

        CliResult quiet = KvxCli.Run("--no-color", "-q", "-v", "--reveal", "--format", "auto", "inspect", path);
        Assert.Equal("db.password\ndb.host\n", quiet.StdOut);

        CliResult verbose = KvxCli.Run("--no-color", "-v", "--format", "auto", "inspect", path);
        Assert.Contains("********", verbose.StdOut);
        Assert.Contains("localhost", verbose.StdOut);
        Assert.DoesNotContain(SyntheticSecret, verbose.StdOut);

        CliResult reveal = KvxCli.Run("--no-color", "--reveal", "--format", "auto", "inspect", path);
        Assert.Contains(SyntheticSecret, reveal.StdOut);

        CliResult json = KvxCli.Run("--json", "-q", "--format", "auto", "inspect", path);
        Assert.Contains(SyntheticSecret, json.StdOut);
        Assert.DoesNotContain("********", json.StdOut);

        CliResult getQuiet = KvxCli.Run("-q", "--format", "auto", "get", path, "db.password");
        Assert.Equal($"{SyntheticSecret}\n", getQuiet.StdOut);

        string right = tmp.Write("right.toml", "[db]\npassword = \"other-synthetic\"\nhost = \"localhost\"\n");
        CliResult diffPlain = KvxCli.Run("--no-color", "--format", "auto", "diff", path, right);
        Assert.Equal(ExitCodes.ResultNo, diffPlain.Exit);
        Assert.DoesNotContain(SyntheticSecret, diffPlain.StdOut);
        CliResult diffQuiet = KvxCli.Run("--no-color", "-q", "--format", "auto", "diff", path, right);
        Assert.Equal("~db.password\n", diffQuiet.StdOut);
        CliResult diffReveal = KvxCli.Run("--no-color", "--reveal", "--format", "auto", "diff", path, right);
        Assert.Contains(SyntheticSecret, diffReveal.StdOut);
    }

    [Theory]
    [InlineData("AUTO")]
    [InlineData("Auto")]
    [InlineData("detect")]
    public void FormatValue_MustBeExactLowercase(string value)
    {
        using var tmp = new TempDir();
        string path = tmp.Write("app.toml", "A = 1\n");
        CliResult r = KvxCli.Run("--format", value, "inspect", path);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    [Theory]
    [InlineData("--format", "auto", "completion", "bash")]
    [InlineData("completion", "zsh", "--format", "auto")]
    [InlineData("--format", "auto", "man")]
    [InlineData("man", "--format", "auto")]
    public void Auto_NotAcceptedByArtifactCommands(params string[] args)
    {
        CliResult r = KvxCli.Run(args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    [Fact]
    public void HelpTexts_ListAutoExamples()
    {
        Assert.Contains("kvx inspect --format auto app.toml", KvxCli.Run("--help").StdOut);
        Assert.Contains("kvx inspect --format auto app.toml", KvxCli.Run("inspect", "--help").StdOut);
        Assert.Contains("kvx get --format auto --section database app.ini host", KvxCli.Run("get", "--help").StdOut);
        Assert.Contains("kvx diff --format auto left.toml right.toml", KvxCli.Run("diff", "--help").StdOut);
        Assert.Contains("toml|auto", KvxCli.Run("inspect", "--help").StdOut);
    }

    private static JsonElement Envelope(string stdout)
    {
        using JsonDocument doc = JsonDocument.Parse(stdout);
        return doc.RootElement.Clone();
    }

    internal sealed class TempDir : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("kvx-v6-").FullName;

        public string Write(string name, string content)
        {
            string path = Path.Combine(Root, name);
            File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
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
}

/// <summary>真实进程：auto 遇到 stdin 时在读取前拒绝（stdin 保持打开），以及 --help 示例的相对路径实跑。</summary>
public class FormatAutoProcessTests
{
    [Theory]
    [InlineData("inspect", "-")]
    [InlineData("get", "-", "A")]
    [InlineData("diff", "-", "right.env")]
    [InlineData("diff", "left.env", "-")]
    [InlineData("diff", "-", "-")]
    [InlineData("diff", "left.xml", "-")]
    public void AutoStdin_RejectedWhileStdinStaysOpen(params string[] tail)
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        tmp.Write("left.env", "A=1\n");
        tmp.Write("right.env", "A=1\n");
        string[] args = ["--json", "--format", "auto", .. tail];
        CliResult r = DiffStdinProcessTests.RunExternal(null, tmp.Root, holdStdin: true, timeoutMs: 5_000, args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdErr);
        using JsonDocument doc = JsonDocument.Parse(r.StdOut);
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("result").ValueKind);
        Assert.Equal("usage", doc.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void ExplicitToml_DiffStdin_StillReads()
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        tmp.Write("right.toml", "A = 1\n");
        CliResult r = DiffStdinProcessTests.RunExternal(
            "A = 1\n"u8.ToArray(), tmp.Root, holdStdin: false, timeoutMs: 20_000,
            ["--no-color", "-q", "--format", "toml", "diff", "-", "right.toml"]);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    /// <summary>示例即契约：kvx inspect --format auto app.toml</summary>
    [Fact]
    public void Example_InspectAuto()
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        tmp.Write("app.toml", "[database]\nhost = \"localhost\"\nport = 1433\n");
        CliResult r = Run(tmp.Root, "inspect", "--format", "auto", "app.toml");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("database.host", r.StdOut);
        Assert.Contains("database.port", r.StdOut);
        Assert.DoesNotContain("localhost", r.StdOut);
    }

    /// <summary>示例即契约：kvx get --format auto --section database app.ini host</summary>
    [Fact]
    public void Example_GetAutoSection()
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        tmp.Write("app.ini", "[database]\nhost=localhost\n");
        CliResult r = Run(tmp.Root, "get", "--format", "auto", "--section", "database", "app.ini", "host");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("database.host", r.StdOut);
        Assert.Contains("localhost", r.StdOut);
    }

    /// <summary>示例即契约：kvx diff --format auto left.toml right.toml</summary>
    [Fact]
    public void Example_DiffAuto()
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        tmp.Write("left.toml", "[db]\nhost = \"a\"\n");
        tmp.Write("right.toml", "[db]\nhost = \"b\"\n");
        CliResult r = Run(tmp.Root, "diff", "--format", "auto", "left.toml", "right.toml");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Contains("db.host", r.StdOut);
        Assert.DoesNotContain("\"a\"", r.StdOut);
    }

    private static CliResult Run(string cwd, params string[] args)
        => DiffStdinProcessTests.RunExternal([], cwd, holdStdin: false, timeoutMs: 20_000, ["--no-color", .. args]);
}

/// <summary>--format 取值只在数据命令边界内出现在补全 / man 中。</summary>
public class FormatAutoGuardTests
{
    [Fact]
    public void FormatCompletions_AreTomlAndAuto_InEveryTemplateAndMan()
    {
        RootCommand root = Program.BuildRootCommand();
        Option format = root.Options.Single(o => o.Name == "--format");
        string[] labels = [.. format.GetCompletions(CompletionContext.Empty).Select(item => item.Label)];
        Assert.Equal(["auto", "toml", "yaml"], labels.Order());

        Assert.Contains("compgen -W \"toml auto yaml\"", CompletionScripts.Bash, StringComparison.Ordinal);
        Assert.Contains("'--format[输入方言]:dialect:(toml auto yaml)'", CompletionScripts.Zsh, StringComparison.Ordinal);
        Assert.Contains("@('toml', 'auto', 'yaml')", CompletionScripts.Pwsh, StringComparison.Ordinal);
        Assert.Contains(@"\fItoml|auto|yaml\fR", ManPage.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void ArtifactBranches_DoNotOfferFormatValues()
    {
        Assert.Contains("completion|man) ;;", CompletionScripts.Bash, StringComparison.Ordinal);
        Assert.Contains(
            "if ($subcommand -eq 'completion' -or $subcommand -eq 'man') { @() } else { @('toml', 'auto', 'yaml') }",
            CompletionScripts.Pwsh,
            StringComparison.Ordinal);
        int manBranch = CompletionScripts.Zsh.IndexOf("man_opts=(", StringComparison.Ordinal);
        int manEnd = CompletionScripts.Zsh.IndexOf("_arguments $man_opts", StringComparison.Ordinal);
        Assert.DoesNotContain("auto", CompletionScripts.Zsh[manBranch..manEnd], StringComparison.Ordinal);
    }
}
