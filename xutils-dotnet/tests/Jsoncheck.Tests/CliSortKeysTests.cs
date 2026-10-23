using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Jsoncheck;

namespace Jsoncheck.Tests;

/// <summary>命令级 --pretty --sort-keys：双轨同源、优先级、读取前拒绝（含 stdin 保持打开的子进程）。</summary>
public partial class CliTests
{
    private const string UnsortedDoc = """{"b":{"d":1,"c":[{"z":1,"y":2},2,1]},"a":"中文","b":0}""";

    private const string SortedPretty =
        "{\n  \"a\": \"中文\",\n  \"b\": {\n    \"c\": [\n      {\n        \"y\": 2,\n        \"z\": 1\n      },\n      2,\n      1\n    ],\n    \"d\": 1\n  },\n  \"b\": 0\n}\n";

    /// <summary>示例即契约：jsoncheck --pretty --sort-keys config.json</summary>
    [Fact]
    public void Example_PrettySortKeys_PrintsSortedJson()
    {
        using var tmp = new TempDir();
        tmp.Write("config.json", """{"ok":true,"name":"xutils"}""", crlf: true);
        CliResult r = RunInCwd(tmp.Root, "--pretty", "--sort-keys", "config.json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("{\n  \"name\": \"xutils\",\n  \"ok\": true\n}\n", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void SortKeys_HumanAndJsonTracksShareSameText()
    {
        CliResult human = RunWithStdin(UnsortedDoc, "--pretty", "--sort-keys");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Equal(SortedPretty, human.StdOut);
        Assert.Empty(human.StdErr);

        CliResult json = RunWithStdin(UnsortedDoc, "--json", "--pretty", "--sort-keys", "-");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.Equal("0.6.0", env.GetProperty("version").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        JsonElement result = env.GetProperty("result");
        Assert.Equal(SortedPretty, result.GetProperty("pretty").GetString());
        Assert.Equal(2, result.GetProperty("property_count").GetInt32());
        Assert.False(result.TryGetProperty("sort_keys", out _));
        Assert.False(result.TryGetProperty("sorted", out _));
        Assert.Empty(json.StdErr);
    }

    [Fact]
    public void SortKeys_OrderOfFlagsIrrelevant_AndPlainPrettyUnchanged()
    {
        CliResult reversed = RunWithStdin(UnsortedDoc, "--sort-keys", "--pretty", "-");
        Assert.Equal(SortedPretty, reversed.StdOut);

        CliResult plain = RunWithStdin("""{"b":1,"a":2}""", "--pretty");
        Assert.Equal("{\n  \"b\": 1,\n  \"a\": 2\n}\n", plain.StdOut);
        JsonElement env = Envelope(RunWithStdin("""{"b":1,"a":2}""", "--json", "--pretty").StdOut);
        Assert.Equal("{\n  \"b\": 1,\n  \"a\": 2\n}\n", env.GetProperty("result").GetProperty("pretty").GetString());
    }

    [Fact]
    public void SortKeys_QuietWinsAndJsonWinsOverQuiet()
    {
        CliResult quiet = RunWithStdin(UnsortedDoc, "-q", "--pretty", "--sort-keys");
        Assert.Equal(ExitCodes.Ok, quiet.Exit);
        Assert.Equal("valid\n", quiet.StdOut);

        CliResult both = RunWithStdin(UnsortedDoc, "-q", "--json", "--pretty", "--sort-keys");
        Assert.Equal(ExitCodes.Ok, both.Exit);
        Assert.Equal(SortedPretty, Envelope(both.StdOut).GetProperty("result").GetProperty("pretty").GetString());
    }

    [Fact]
    public void SortKeys_IdempotentThroughCli()
    {
        CliResult once = RunWithStdin(UnsortedDoc, "--pretty", "--sort-keys");
        CliResult twice = RunWithStdin(once.StdOut, "--pretty", "--sort-keys");
        Assert.Equal(once.StdOut, twice.StdOut);
    }

    [Theory]
    [InlineData("\"x\"", "\"x\"\n")]
    [InlineData("1.50", "1.50\n")]
    [InlineData("null", "null\n")]
    [InlineData("[2,1]", "[\n  2,\n  1\n]\n")]
    public void SortKeys_ScalarAndArrayRoots(string json, string expected)
    {
        CliResult r = RunWithStdin(json, "--pretty", "--sort-keys");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(expected, r.StdOut);
    }

    [Fact]
    public void SortKeys_SyntaxFailureBeforeEverything()
    {
        CliResult r = RunWithStdin("""{"b":1,"b":2,"a":}""", "--json", "--pretty", "--sort-keys", "--duplicate-keys", "--expect-type", "array");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("invalid_json", env.GetProperty("error").GetProperty("code").GetString());
        Assert.False(env.GetProperty("result").TryGetProperty("pretty", out JsonElement p) && p.ValueKind == JsonValueKind.String);
    }

    [Fact]
    public void SortKeys_DuplicateBeforeType_JsonKeepsSortedPretty()
    {
        const string doc = """{"b":1,"a":2,"b":3}""";
        CliResult human = RunWithStdin(doc, "--pretty", "--sort-keys", "--duplicate-keys", "--expect-type", "array");
        Assert.Equal(ExitCodes.ResultNo, human.Exit);
        Assert.StartsWith("invalid\n", human.StdOut);
        Assert.DoesNotContain("\"a\": 2", human.StdOut);

        CliResult json = RunWithStdin(doc, "--json", "--pretty", "--sort-keys", "--duplicate-keys", "--expect-type", "array");
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.Equal("duplicate_keys", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(
            "{\n  \"a\": 2,\n  \"b\": 1,\n  \"b\": 3\n}\n",
            env.GetProperty("result").GetProperty("pretty").GetString());
    }

    [Fact]
    public void SortKeys_TypeMismatch_HumanNoPretty_JsonKeepsSortedPretty()
    {
        const string doc = """{"b":1,"a":2}""";
        CliResult human = RunWithStdin(doc, "--pretty", "--sort-keys", "--expect-type", "array");
        Assert.Equal(ExitCodes.ResultNo, human.Exit);
        Assert.StartsWith("invalid\n", human.StdOut);
        Assert.DoesNotContain("\"a\": 2", human.StdOut);

        CliResult json = RunWithStdin(doc, "--json", "--pretty", "--sort-keys", "--expect-type", "array");
        JsonElement env = Envelope(json.StdOut);
        Assert.Equal("type_mismatch", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("{\n  \"a\": 2,\n  \"b\": 1\n}\n", env.GetProperty("result").GetProperty("pretty").GetString());

        CliResult match = RunWithStdin(doc, "--pretty", "--sort-keys", "--expect-type", "object");
        Assert.Equal(ExitCodes.Ok, match.Exit);
        Assert.Equal("{\n  \"a\": 2,\n  \"b\": 1\n}\n", match.StdOut);
    }

    [Theory]
    [InlineData("--sort-keys")]
    [InlineData("--json", "--sort-keys")]
    [InlineData("--sort-keys", "--get", "/a")]
    [InlineData("--pretty", "--sort-keys", "--get", "/a")]
    [InlineData("--sort-keys", "--duplicate-keys")]
    public void SortKeys_UsageRejectedBeforeReadingFile(params string[] args)
    {
        CliResult r = Run([.. args, "no-such-sort-keys-read.json"]);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        string combined = r.StdOut + r.StdErr;
        Assert.DoesNotContain("not_found", combined);
        Assert.DoesNotContain("does not exist", combined);
        Assert.DoesNotContain("root_kind", r.StdOut);
    }

    [Theory]
    [InlineData("--sort-keys")]
    [InlineData("--pretty", "--sort-keys")]
    public void SortKeys_MultipleFilesRejectedBeforeReading(params string[] args)
    {
        CliResult r = Run([.. args, "missing-a.json", "missing-b.json"]);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.DoesNotContain("not_found", r.StdOut + r.StdErr);
        Assert.Empty(r.StdOut);
    }

    [Fact]
    public void SortKeys_WithoutPretty_MessageAndJsonEnvelope()
    {
        CliResult human = RunWithStdin("{\"marker\":1}", "--sort-keys");
        Assert.Equal(ExitCodes.Usage, human.Exit);
        Assert.Contains("--sort-keys requires --pretty", human.StdErr);
        Assert.Empty(human.StdOut);

        CliResult json = RunWithStdin("{\"marker\":1}", "--json", "--sort-keys", "-");
        Assert.Equal(ExitCodes.Usage, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.Equal("usage", env.GetProperty("error").GetProperty("code").GetString());
        Assert.DoesNotContain("marker", json.StdOut);
    }

    [Fact]
    public void SortKeys_HelpListsFlag()
    {
        CliResult r = Run("--help");
        Assert.Contains("--sort-keys", r.StdOut);
        Assert.Contains("--sort-keys 缺 --pretty", r.StdOut);
    }

    /// <summary>真实子进程：stdin 原始字节、双轨同文。输出只含 ASCII，人类轨不受控制台代码页影响。</summary>
    [Fact]
    public void ProcessStdin_SortKeys_DualTrack()
    {
        byte[] input = Encoding.UTF8.GetBytes("{\"\\u0062\":1,\"c\":[{\"y\":1,\"x\":2}],\"a\":true,\"a\":false}");
        const string expected =
            "{\n  \"a\": true,\n  \"a\": false,\n  \"b\": 1,\n  \"c\": [\n    {\n      \"x\": 2,\n      \"y\": 1\n    }\n  ]\n}\n";

        CliResult human = RunProcess(input, "--pretty", "--sort-keys", "-");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Equal(expected, human.StdOut);
        Assert.Empty(human.StdErr);

        CliResult json = RunProcess(input, "--json", "--pretty", "--sort-keys");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.Equal(expected, Envelope(json.StdOut).GetProperty("result").GetProperty("pretty").GetString());
    }

    [Theory]
    [InlineData("--sort-keys")]
    [InlineData("--sort-keys", "-")]
    [InlineData("--json", "--sort-keys")]
    [InlineData("--sort-keys", "--get", "/a")]
    [InlineData("--pretty", "--sort-keys", "--get", "/a")]
    public void ProcessStdinOpen_IllegalSortKeysCombos_ExitImmediately(params string[] args)
    {
        CliResult r = RunWithOpenStdin(5000, args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.DoesNotContain("root_kind", r.StdOut);
    }

    /// <summary>启动子进程但不关闭 stdin：只有在读取前就拒绝的调用才能在时限内退出。</summary>
    private static CliResult RunWithOpenStdin(int timeoutMs, params string[] args)
    {
        string dir = Path.GetDirectoryName(typeof(Program).Assembly.Location)!;
        string exe = Path.Combine(dir, OperatingSystem.IsWindows() ? "jsoncheck.exe" : "jsoncheck");
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using Process proc = Process.Start(psi)!;
        try
        {
            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMs))
            {
                KillProcess(proc);
                Assert.Fail($"jsoncheck 在 stdin 保持打开时未于 {timeoutMs}ms 内退出");
            }

            proc.WaitForExit();
            return new CliResult(
                proc.ExitCode,
                stdoutTask.GetAwaiter().GetResult().ReplaceLineEndings("\n"),
                stderrTask.GetAwaiter().GetResult().ReplaceLineEndings("\n"));
        }
        finally
        {
            if (!proc.HasExited)
            {
                KillProcess(proc);
            }

            proc.StandardInput.Close();
        }
    }
}
