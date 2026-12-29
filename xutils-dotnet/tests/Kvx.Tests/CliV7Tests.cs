using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

namespace Kvx.Tests;

[Collection("KvxConsole")]
public class YamlCliTests
{
    private const string Secret = "synthetic-yaml-secret-zzzz";
    private const string LongValue = "abcdefghijklmnopqrstuvwxyz0123456789";

    [Theory]
    [InlineData("app.yaml")]
    [InlineData("APP.YML")]
    [InlineData("App.YaMl")]
    public void AutoYaml_IsIdenticalToExplicitYaml_InBothTracks(string name)
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        string file = tmp.Write(name, "database:\n  connection:\n    host: localhost\n    port: 01433\n");
        foreach (string[] tail in new[] { new[] { "inspect", file }, new[] { "get", "--section", "database.connection", file, "host" }, new[] { "diff", file, file } })
        {
            foreach (string track in new[] { "--json", "--no-color" })
            {
                CliResult expected = KvxCli.Run([track, "--format", "yaml", .. tail]);
                CliResult actual = KvxCli.Run([track, "--format", "auto", .. tail]);
                Assert.Equal(ExitCodes.Ok, actual.Exit);
                Assert.Equal(expected, actual);
            }
        }
    }

    [Fact]
    public void Inspect_BothTracksShareTheFlattenedModelAndDuplicateMetadata()
    {
        const string yaml = "top: one\ndb:\n  nested:\n    host: old\n    port: 001\n    host: 本地\n";
        CliResult json = KvxCli.RunWithStdin(yaml, "--reveal", "--json", "--format", "yaml", "inspect", "-");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.Equal("", json.StdErr);
        JsonElement env = Envelope(json);
        Assert.Equal("kvx", env.GetProperty("tool").GetString());
        Assert.Equal("0.12.0", env.GetProperty("version").GetString());
        Assert.Equal("inspect", env.GetProperty("command").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
        JsonElement result = env.GetProperty("result");
        Assert.Equal(["count", "duplicate_count", "entries", "keys", "source"], result.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(3, result.GetProperty("count").GetInt32());
        Assert.Equal(1, result.GetProperty("duplicate_count").GetInt32());
        JsonElement host = result.GetProperty("entries")[1];
        Assert.Equal("db.nested.host", host.GetProperty("key").GetString());
        Assert.Equal("db.nested", host.GetProperty("section").GetString());
        Assert.Equal("本地", host.GetProperty("value").GetString());
        Assert.Equal(6, host.GetProperty("line").GetInt32());
        Assert.Equal(2, host.GetProperty("occurrences").GetInt32());
        CliResult human = KvxCli.RunWithStdin(yaml, "--no-color", "--format", "yaml", "inspect", "-");
        Assert.Equal("source       -\ncount        3\nduplicates   1\ntop\ndb.nested.host\ndb.nested.port\n", human.StdOut);
        Assert.Equal("", human.StdErr);
    }

    [Fact]
    public void Get_QualifiedKeySectionEmptyValueAndMissingKey()
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        string file = tmp.Write("app.yaml", "db:\n  connection:\n    host: localhost\n    password: \"\"\n");
        CliResult full = KvxCli.Run("--json", "get", "--format", "yaml", file, "db.connection.host");
        CliResult section = KvxCli.Run("--json", "--format", "yaml", "get", "--section", "db.connection", file, "host");
        Assert.Equal(full, section);
        JsonElement result = Envelope(full).GetProperty("result");
        Assert.Equal("db.connection", result.GetProperty("section").GetString());
        Assert.Equal("localhost", result.GetProperty("value").GetString());
        Assert.Equal(3, result.GetProperty("line").GetInt32());
        Assert.Equal("\n", KvxCli.Run("-q", "--format", "yaml", "get", file, "db.connection.password").StdOut);
        CliResult missing = KvxCli.Run("--json", "--format", "yaml", "get", file, "db.connection.absent");
        Assert.Equal(ExitCodes.ResultNo, missing.Exit);
        Assert.Equal("missing_key", Envelope(missing).GetProperty("error").GetProperty("code").GetString());
        Assert.False(Envelope(missing).GetProperty("result").GetProperty("exists").GetBoolean());
        Assert.Equal(JsonValueKind.Null, Envelope(missing).GetProperty("result").GetProperty("value").ValueKind);
    }

    [Theory]
    [InlineData("a..b")]
    [InlineData(".a")]
    [InlineData("a.")]
    [InlineData("a.1b")]
    [InlineData("synthetic secret")]
    public void InvalidYamlSection_IsRejectedBeforeReading_WithoutEcho(string section)
    {
        CliResult r = KvxCli.Run("--json", "--format", "yaml", "get", "--section", section, "missing.yaml", "key");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("invalid_section", Envelope(r).GetProperty("error").GetProperty("code").GetString());
        Assert.DoesNotContain(section, Envelope(r).GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public void DefaultAndExplicitFormats_DoNotSniffOrFallBack()
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        string file = tmp.Write("app.yaml", "a=1\n");
        Assert.Equal(ExitCodes.Ok, KvxCli.Run("inspect", file).Exit);
        Assert.Equal(ExitCodes.InvalidInput, KvxCli.Run("--format", "yaml", "inspect", file).Exit);
        Assert.Equal(ExitCodes.InvalidInput, KvxCli.Run("--format", "auto", "inspect", file).Exit);
        string ini = tmp.Write("app.ini", "a: 01\n");
        Assert.Equal("01\n", KvxCli.Run("-q", "--format", "yaml", "get", ini, "a").StdOut);
        Assert.Equal(KvDialect.Yaml, InputFormat.Resolve("yaml", "-"));
        Assert.Equal(KvDialect.Yaml, InputFormat.Resolve("yaml", "no-extension"));
        Assert.Equal(KvDialect.EnvIni, InputFormat.Resolve(null, "app.yaml"));
        Assert.Equal(KvDialect.Yaml, InputFormat.Resolve("auto", "app.yml"));
        Assert.Equal(KvDialect.Yaml, InputFormat.Resolve("auto", "dir.env/app.YAML"));
    }

    [Fact]
    public void Diff_MappingNotSourceText_StableOrderAndRawJsonValues()
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        string left = tmp.Write("left.yaml", "db: {password: old, only_left: one, host: same}\n");
        string right = tmp.Write("right.yml", "db:\n  host: same\n  password: new\n  only_right: two\n");
        CliResult json = KvxCli.Run("--reveal", "--json", "--format", "auto", "diff", left, right);
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        Assert.Equal("", json.StdErr);
        JsonElement env = Envelope(json), result = env.GetProperty("result");
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("not_identical", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("db.only_left", result.GetProperty("only_left")[0].GetString());
        Assert.Equal("db.only_right", result.GetProperty("only_right")[0].GetString());
        Assert.Equal("old", result.GetProperty("different")[0].GetProperty("left").GetString());
        Assert.Equal("new", result.GetProperty("different")[0].GetProperty("right").GetString());
        CliResult human = KvxCli.Run("--no-color", "-q", "--format", "yaml", "diff", left, right);
        Assert.Equal("-db.only_left\n+db.only_right\n~db.password\n", human.StdOut);
        string reordered = tmp.Write("same.yml", "db:\n  host: same\n  only_left: one\n  password: old\n");
        Assert.Equal(ExitCodes.Ok, KvxCli.Run("--format", "auto", "diff", left, reordered).Exit);
        Assert.Equal("", KvxCli.Run("-q", "--format", "yaml", "diff", left, reordered).StdOut);
    }

    [Fact]
    public void Projection_OnlyRevealIncludesValues()
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        string left = tmp.Write("left.yaml", $"db:\n  password: {Secret}\n  note: {LongValue}\n");
        string right = tmp.Write("right.yml", "db: {password: other-synthetic-secret, note: changed}\n");
        foreach (string[] tail in new[] { new[] { "inspect", left }, new[] { "diff", left, right } })
        {
            CliResult plain = KvxCli.Run(["--no-color", "--format", "yaml", .. tail]);
            Assert.DoesNotContain(Secret, plain.StdOut);
            Assert.DoesNotContain(LongValue, plain.StdOut);
            CliResult verbose = KvxCli.Run(["--no-color", "-v", "--format", "yaml", .. tail]);
            Assert.DoesNotContain("********", verbose.StdOut);
            Assert.DoesNotContain("…", verbose.StdOut);
            Assert.DoesNotContain(Secret, verbose.StdOut);
            Assert.DoesNotContain(LongValue, verbose.StdOut);
            CliResult reveal = KvxCli.Run(["--no-color", "--reveal", "--format", "yaml", .. tail]);
            Assert.Contains(Secret, reveal.StdOut);
            Assert.Contains(LongValue, reveal.StdOut);
            CliResult quiet = KvxCli.Run(["-q", "-v", "--reveal", "--format", "yaml", .. tail]);
            Assert.DoesNotContain(Secret, quiet.StdOut);
            Assert.DoesNotContain(LongValue, quiet.StdOut);
            CliResult json = KvxCli.Run(["--json", "-q", "--format", "yaml", .. tail]);
            Assert.DoesNotContain(Secret, json.StdOut);
            Assert.DoesNotContain(LongValue, json.StdOut);
            Assert.DoesNotContain("\u001b", json.StdOut);
        }
        Assert.Equal(Secret + "\n", KvxCli.Run("-q", "--format", "yaml", "get", left, "db.password").StdOut);
    }

    [Theory]
    [InlineData("inspect")]
    [InlineData("get")]
    [InlineData("diff")]
    public void InvalidYaml_AllActionsAllTracks_NoPartialResultOrValueLeak(string action)
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        string bad = tmp.Write("bad.yaml", $"a: {Secret}\nb: \"{Secret}\n");
        string good = tmp.Write("good.yml", "a: value\n");
        string[] tail = action switch { "get" => ["get", bad, "a"], "diff" => ["diff", bad, good], _ => ["inspect", bad] };
        CliResult json = KvxCli.Run(["--json", "--format", "yaml", .. tail]);
        AssertFailure(json, ExitCodes.InvalidInput, "invalid_line");
        Assert.DoesNotContain(Secret, json.StdOut + json.StdErr);
        CliResult human = KvxCli.Run(["--no-color", "--reveal", "--format", "yaml", .. tail]);
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.DoesNotContain(Secret, human.StdErr);
    }

    [Theory]
    [InlineData("inspect", "a: !<> synthetic-yaml-secret-zzzz\n")]
    [InlineData("get", "a: !<> synthetic-yaml-secret-zzzz\n")]
    [InlineData("diff", "a: !<> synthetic-yaml-secret-zzzz\n")]
    [InlineData("inspect", "...\n{}\n")]
    [InlineData("get", "...\n{}\n")]
    [InlineData("diff", "...\n{}\n")]
    public void ThirdPartyParserExceptions_AreAtomicInvalidInput(string action, string text)
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        string file = tmp.Write("bad.yaml", text);
        string[] tail = action switch { "get" => ["get", file, "a"], "diff" => ["diff", file, "missing.yml"], _ => ["inspect", file] };
        CliResult json = KvxCli.Run(["--json", "--format", "yaml", .. tail]);
        AssertFailure(json, ExitCodes.InvalidInput, "invalid_line");
        Assert.DoesNotContain(Secret, json.StdOut + json.StdErr);
        CliResult human = KvxCli.Run(["--no-color", "--format", "yaml", .. tail]);
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.Contains("invalid line", human.StdErr);
        Assert.DoesNotContain(Secret, human.StdErr);
    }

    [Theory]
    [InlineData("inspect", true)]
    [InlineData("get", true)]
    [InlineData("diff", true)]
    [InlineData("inspect", false)]
    [InlineData("get", false)]
    [InlineData("diff", false)]
    public void ResourceLimitErrors_AreAtomicAcrossActions(string action, bool depth)
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        string file = tmp.Write("bad.yaml", depth ? YamlParserTests.AtDepth(65) : YamlParserTests.Leaves(100_001));
        string[] tail = action switch { "get" => ["get", file, "key0"], "diff" => ["diff", file, "missing.yml"], _ => ["inspect", file] };
        AssertFailure(KvxCli.Run(["--json", "--format", "yaml", .. tail]), ExitCodes.InvalidInput, "invalid_line");
        CliResult human = KvxCli.Run(["--no-color", "--format", "yaml", .. tail]);
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Equal("", human.StdOut);
    }

    [Theory]
    [InlineData("YAML")]
    [InlineData("Yaml")]
    public void FormatValue_IsExactLowercase(string value)
        => Assert.Equal(ExitCodes.Usage, KvxCli.Run("--format", value, "inspect", "missing.yaml").Exit);

    [Theory]
    [InlineData("--format", "yaml", "completion", "bash")]
    [InlineData("completion", "bash", "--format", "yaml")]
    [InlineData("--format", "yaml", "man")]
    [InlineData("man", "--format", "yaml")]
    public void ArtifactCommands_RejectYaml(params string[] args)
    {
        CliResult r = KvxCli.Run(args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    [Fact]
    public void AllHelpTexts_ContainYamlExamples()
    {
        Assert.Contains("kvx inspect --format yaml app.yaml", KvxCli.Run("--help").StdOut);
        Assert.Contains("kvx inspect --format yaml app.yaml", KvxCli.Run("inspect", "--help").StdOut);
        Assert.Contains("kvx get --format yaml --section database.connection app.yaml host", KvxCli.Run("get", "--help").StdOut);
        Assert.Contains("kvx diff --format yaml left.yaml right.yml", KvxCli.Run("diff", "--help").StdOut);
    }

    internal static JsonElement Envelope(CliResult result)
    {
        using JsonDocument doc = JsonDocument.Parse(result.StdOut);
        return doc.RootElement.Clone();
    }

    internal static void AssertFailure(CliResult result, int exit, string code)
    {
        Assert.Equal(exit, result.Exit);
        Assert.Equal("", result.StdErr);
        JsonElement env = Envelope(result);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.Equal(code, env.GetProperty("error").GetProperty("code").GetString());
    }
}

public class YamlProcessTests
{
    [Fact]
    public void DiffAtLeafBudget_CompletesAsARealProcess_InBothTracks()
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        string text = YamlParserTests.Leaves(100_000);
        string left = tmp.Write("left.yaml", text);
        string right = tmp.Write("right.yml", text);
        CliResult json = Run([], tmp.Root, "--json", "--format", "yaml", "diff", left, right);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.Equal("", json.StdErr);
        Assert.True(YamlCliTests.Envelope(json).GetProperty("result").GetProperty("identical").GetBoolean());
        CliResult human = Run([], tmp.Root, "-q", "--format", "yaml", "diff", left, right);
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.Equal("", human.StdErr);
    }

    [Fact]
    public void HelpExamples_AreRealProcessesWithRelativeFixturePaths()
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        tmp.Write("app.yaml", "database:\n  connection:\n    host: localhost\n");
        tmp.Write("left.yaml", "db: {host: old}\n");
        tmp.Write("right.yml", "db: {host: new}\n");
        CliResult inspect = Run([], tmp.Root, "inspect", "--format", "yaml", "app.yaml");
        Assert.Equal(ExitCodes.Ok, inspect.Exit);
        Assert.Contains("database.connection.host", inspect.StdOut);
        Assert.DoesNotContain("localhost", inspect.StdOut);
        CliResult get = Run([], tmp.Root, "get", "--format", "yaml", "--section", "database.connection", "app.yaml", "host");
        Assert.Equal(ExitCodes.Ok, get.Exit);
        Assert.Contains("localhost", get.StdOut);
        CliResult diff = Run([], tmp.Root, "diff", "--format", "yaml", "left.yaml", "right.yml");
        Assert.Equal(ExitCodes.ResultNo, diff.Exit);
        Assert.Contains("db.host", diff.StdOut);
        Assert.DoesNotContain("old", diff.StdOut);
    }

    [Theory]
    [InlineData("inspect")]
    [InlineData("get")]
    [InlineData("diff-left")]
    [InlineData("diff-right")]
    public void RealStdin_Utf8BomCrlfUnicodeAndDecodedBlockScalar(string action)
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        const string yaml = "db:\r\n  note: |-\r\n    第一行\r\n    second\r\n";
        string file = tmp.Write("right.yaml", yaml);
        byte[] bytes = [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes(yaml)];
        string[] tail = action switch { "get" => ["get", "-", "db.note"], "diff-left" => ["diff", "-", file], "diff-right" => ["diff", file, "-"], _ => ["inspect", "-"] };
        CliResult r = Run(bytes, tmp.Root, ["--reveal", "--json", "--format", "yaml", .. tail]);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("", r.StdErr);
        JsonElement result = YamlCliTests.Envelope(r).GetProperty("result");
        if (action == "inspect") Assert.Equal("第一行\nsecond", result.GetProperty("entries")[0].GetProperty("value").GetString());
        else if (action == "get") Assert.Equal("第一行\nsecond", result.GetProperty("value").GetString());
        else Assert.True(result.GetProperty("identical").GetBoolean());
    }

    [Fact]
    public void FileBomAndInvalidUtf8_AreHandledBeforeYamlParsing()
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        string file = Path.Combine(tmp.Root, "bytes.yaml");
        File.WriteAllBytes(file, [0xef, 0xbb, 0xbf, .. "key: 雪\r\n"u8.ToArray()]);
        CliResult good = Run([], tmp.Root, "--json", "--format", "yaml", "get", file, "key");
        Assert.Equal(ExitCodes.Ok, good.Exit);
        Assert.Equal("雪", YamlCliTests.Envelope(good).GetProperty("result").GetProperty("value").GetString());
        File.WriteAllBytes(file, [0xff, 0xfe]);
        YamlCliTests.AssertFailure(Run([], tmp.Root, "--json", "--format", "yaml", "inspect", file), ExitCodes.InvalidInput, "invalid_encoding");
        YamlCliTests.AssertFailure(Run([0xc3, 0x28], tmp.Root, "--json", "--format", "yaml", "inspect", "-"), ExitCodes.InvalidInput, "invalid_encoding");
    }

    [Theory]
    [InlineData("diff", "-", "-")]
    [InlineData("get", "--section", "bad..section", "-", "key")]
    [InlineData("diff", "missing.yaml", "-")]
    public void ParameterAndLeftErrors_DoNotWaitForRightStdin(params string[] tail)
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        CliResult r = DiffStdinProcessTests.RunExternal(null, tmp.Root, true, 5_000, ["--json", "--format", "yaml", .. tail]);
        string code = tail.Length == 3 && tail[1] == "-" ? "usage" : tail[0] == "get" ? "invalid_section" : "not_found";
        YamlCliTests.AssertFailure(r, code == "usage" ? ExitCodes.Usage : code == "not_found" ? ExitCodes.NotFound : ExitCodes.InvalidInput, code);
    }

    [Fact]
    public void LeftParsingFailure_DoesNotReadRightStdin_AndWinsOverMissingRight()
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        string bad = tmp.Write("bad.yaml", "a: [unsupported]\n");
        CliResult held = DiffStdinProcessTests.RunExternal(null, tmp.Root, true, 5_000, ["--json", "--format", "yaml", "diff", bad, "-"]);
        YamlCliTests.AssertFailure(held, ExitCodes.InvalidInput, "invalid_line");
        YamlCliTests.AssertFailure(Run([], tmp.Root, "--json", "--format", "yaml", "diff", bad, "missing.yml"), ExitCodes.InvalidInput, "invalid_line");
        string good = tmp.Write("good.yml", "a: text\n");
        YamlCliTests.AssertFailure(Run("a: [bad]\n"u8.ToArray(), tmp.Root, "--json", "--format", "yaml", "diff", "-", good), ExitCodes.InvalidInput, "invalid_line");
        YamlCliTests.AssertFailure(Run("a: [bad]\n"u8.ToArray(), tmp.Root, "--json", "--format", "yaml", "diff", good, "-"), ExitCodes.InvalidInput, "invalid_line");
    }

    [Fact]
    public void AutoMixedDialectsAndAutoStdin_AreUsageBeforeIo()
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        YamlCliTests.AssertFailure(Run([], tmp.Root, "--json", "--format", "auto", "diff", "missing.yaml", "missing.env"), ExitCodes.Usage, "usage");
        CliResult held = DiffStdinProcessTests.RunExternal(null, tmp.Root, true, 5_000, ["--json", "--format", "auto", "diff", "missing.yaml", "-"]);
        YamlCliTests.AssertFailure(held, ExitCodes.Usage, "usage");
    }

    [Fact]
    public void RegularFileSymlink_IsFollowed_DirectoryAndMissingAreClassified()
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        string file = tmp.Write("file.yaml", "a: text\n");
        string link = Path.Combine(tmp.Root, "link.yaml");
        File.CreateSymbolicLink(link, file);
        try
        {
            CliResult r = Run([], tmp.Root, "--json", "--format", "auto", "get", link, "a");
            Assert.Equal(ExitCodes.Ok, r.Exit);
            Assert.Equal("text", YamlCliTests.Envelope(r).GetProperty("result").GetProperty("value").GetString());
            YamlCliTests.AssertFailure(Run([], tmp.Root, "--json", "--format", "yaml", "inspect", tmp.Root), ExitCodes.InvalidInput, "not_a_file");
            YamlCliTests.AssertFailure(Run([], tmp.Root, "--json", "--format", "yaml", "inspect", "missing.yaml"), ExitCodes.NotFound, "not_found");
        }
        finally { File.Delete(link); }
    }

    [SupportedOSPlatform("linux")]
    [LinuxOnlyFact]
    public void UnixFifoSocketAndTheirLinks_AreRejectedBeforeOpen_AllActionsBothTracks()
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        string good = tmp.Write("good.yaml", "a: text\n");
        string fifo = Path.Combine(tmp.Root, "pipe.yaml"), socketPath = Path.Combine(tmp.Root, "socket.yaml");
        using (Process p = Process.Start(new ProcessStartInfo("mkfifo") { ArgumentList = { fifo }, UseShellExecute = false })!)
        {
            Assert.True(p.WaitForExit(5_000));
            Assert.Equal(0, p.ExitCode);
        }
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Bind(new UnixDomainSocketEndPoint(socketPath));
        string fifoLink = Path.Combine(tmp.Root, "pipe-link.yaml"), socketLink = Path.Combine(tmp.Root, "socket-link.yaml");
        File.CreateSymbolicLink(fifoLink, fifo);
        File.CreateSymbolicLink(socketLink, socketPath);
        try
        {
            foreach (string path in new[] { fifo, fifoLink, socketPath, socketLink })
            foreach (string[] tail in new[] { new[] { "inspect", path }, new[] { "get", path, "a" }, new[] { "diff", path, good }, new[] { "diff", good, path } })
            {
                YamlCliTests.AssertFailure(Run([], tmp.Root, ["--json", "--format", "yaml", .. tail]), ExitCodes.InvalidInput, "not_a_file");
                CliResult human = Run([], tmp.Root, ["--format", "yaml", .. tail]);
                Assert.Equal(ExitCodes.InvalidInput, human.Exit);
                Assert.Equal("", human.StdOut);
                Assert.Contains("not a regular file", human.StdErr);
            }
        }
        finally
        {
            File.Delete(fifoLink);
            File.Delete(socketLink);
            File.Delete(fifo);
            File.Delete(socketPath);
        }
    }

    [SupportedOSPlatform("linux")]
    [LinuxOnlyFact]
    public void UnixPermissionDenied_IsExit5_InBothTracks()
    {
        using var tmp = new FormatAutoCliTests.TempDir();
        string file = tmp.Write("denied.yaml", "a: synthetic\n");
        UnixFileMode before = File.GetUnixFileMode(file);
        File.SetUnixFileMode(file, UnixFileMode.None);
        try
        {
            YamlCliTests.AssertFailure(Run([], tmp.Root, "--json", "--format", "yaml", "get", file, "a"), ExitCodes.PermissionDenied, "permission_denied");
            CliResult human = Run([], tmp.Root, "--format", "yaml", "inspect", file);
            Assert.Equal(ExitCodes.PermissionDenied, human.Exit);
            Assert.Equal("", human.StdOut);
        }
        finally { File.SetUnixFileMode(file, before); }
    }

    private static CliResult Run(byte[] stdin, string cwd, params string[] args)
        => DiffStdinProcessTests.RunExternal(stdin, cwd, false, 20_000, ["--no-color", .. args]);
}

internal sealed class LinuxOnlyFactAttribute : FactAttribute
{
    public LinuxOnlyFactAttribute()
    {
        if (!OperatingSystem.IsLinux()) Skip = "requires Linux";
    }
}
