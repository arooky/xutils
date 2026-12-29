using System.Text.Json;
using Runx;

namespace Runx.Tests;

/// <summary>
/// 命令级测试（conventions §6：覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// Console 重定向为进程级共享状态，全部用例经全局锁串行执行。
/// 子进程是 I/O：涉及执行的用例真 spawn。
/// </summary>
public class CliTests
{
    internal static readonly Lock Gate = new();

    private sealed record CliResult(int Exit, string StdOut, string StdErr);

    private static CliResult Run(params string[] args)
    {
        lock (Gate)
        {
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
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
            }
        }
    }

    private static CliResult RunWithCommand((string File, string[] Args) cmd, params string[] runxOptions)
        => Run([.. runxOptions, "--", .. cmd.Tokens()]);

    private static JsonElement Envelope(string stdout)
    {
        using JsonDocument doc = JsonDocument.Parse(stdout);
        return doc.RootElement.Clone();
    }

    [Theory]
    [InlineData(new[] { "--xutils-unknown-option" }, "runx --help")]
    [InlineData(new[] { "show", "runx-out", "--xutils-unknown-option" }, "runx show --help")]
    public void ParseErrors_ShowOneActionableHintOnlyForHumanOutput(string[] args, string help)
    {
        CliResult human = Run(args);
        CliResult machine = Run([.. args, "--json"]);
        Assert.Equal(2, human.Exit);
        Assert.Equal(2, machine.Exit);
        Assert.Empty(human.StdOut);
        Assert.Empty(machine.StdOut);
        Assert.Contains("--xutils-unknown-option", machine.StdErr);
        Assert.DoesNotContain("请运行", machine.StdErr);
        string hint = args.Length == 1 ? "把程序和它的参数放在 -- 后，例如 runx -- runx --version。" : "在 show 后指定记录目录，例如 runx show runx-out。";
        Assert.Equal($"runx: 参数有误。{hint}请运行 {help} 查看可用选项和示例。\n" + machine.StdErr, human.StdErr);
    }

    [Theory]
    [InlineData("-V")]
    [InlineData("--version")]
    public void Version_PrintsToolAndSemver(string flag)
    {
        CliResult r = Run(flag);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("runx 0.12.0\n", r.StdOut);
    }

    [Theory]
    [InlineData("runx -- dotnet --version")]
    [InlineData("runx --json -- dotnet --version")]
    [InlineData("runx --tee -- dotnet --version")]
    [InlineData("runx --env --json -- dotnet --version")]
    [InlineData("runx --tail-bytes 256 --json -- dotnet --version")]
    [InlineData("runx --tail-bytes 256 -- dotnet --version")]
    [InlineData("runx --out runx-out -- dotnet --version")]
    [InlineData("runx show runx-out --json")]
    public void Help_ContainsExamples(string expectedExample)
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("runx", r.StdOut);
        Assert.Contains("示例:", r.StdOut);
        string[] firstLines = r.StdOut.Split('\n').Take(15).Select(line => line.Trim()).ToArray();
        Assert.Contains("示例:", firstLines);
        Assert.Contains("runx -- runx --version", firstLines);
        Assert.Contains(expectedExample, r.StdOut);
    }

    [Fact]
    public void Help_ExplainsTaskResults_AndManualHasCompleteCodes()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("执行成功返回0", r.StdOut);
        Assert.Contains("超时返回124", r.StdOut);
        Assert.Contains("不透传", r.StdOut);
        Assert.Contains("--tail-bytes", r.StdOut);
        Assert.Contains("1 MiB", r.StdOut);
        Assert.Contains("命令已执行", r.StdOut);
        CliResult man = Run("--man");
        Assert.Contains("旧记录", man.StdOut);
        Assert.Equal(0, man.Exit);
        Assert.Contains("2用法", man.StdOut);
        Assert.Contains("5权限", man.StdOut);
    }

    [Fact]
    public void Example_RunxDotnetVersion_PrintsReport()
    {
        CliResult r = Run("--no-color", "--", "dotnet", "--version");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("exit", r.StdOut);
        Assert.Contains("duration", r.StdOut);
        Assert.Contains("stdout", r.StdOut);
        Assert.Contains("stderr", r.StdOut);
        Assert.DoesNotContain("dotnet --version", r.StdOut);
        Assert.DoesNotContain("tail_bytes", r.StdOut);
        Assert.DoesNotContain("stdout_tail", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    /// <summary>示例即契约：runx --json -- dotnet --version</summary>
    [Fact]
    public void Example_RunxJsonDotnetVersion_Envelope()
    {
        CliResult r = Run("--json", "--", "dotnet", "--version");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement o = Envelope(r.StdOut);
        Assert.True(o.GetProperty("ok").GetBoolean());
        Assert.Equal("runx", o.GetProperty("tool").GetString());
        Assert.Equal("0.12.0", o.GetProperty("version").GetString());
        Assert.Equal("runx", o.GetProperty("command").GetString());
        Assert.Equal(JsonValueKind.Null, o.GetProperty("error").ValueKind);
        JsonElement result = o.GetProperty("result");
        Assert.Equal(0, result.GetProperty("exit_code").GetInt32());
        Assert.True(result.GetProperty("stdout_bytes").GetInt64() > 0);
        Assert.False(result.GetProperty("dry_run").GetBoolean());
        Assert.False(result.TryGetProperty("env", out _));
        Assert.False(result.TryGetProperty("tail_bytes", out _));
        Assert.False(result.TryGetProperty("stdout_tail", out _));
        Assert.False(result.TryGetProperty("stderr_tail", out _));
        Assert.False(o.TryGetProperty("record_version", out _));
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void MissingSeparator_IsUsage()
    {
        CliResult r = Run("--no-color");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("缺少 -- 分隔符", r.StdErr);
    }

    [Fact]
    public void MissingCommand_IsUsage()
    {
        CliResult r = Run("--no-color", "--");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("缺少要执行的命令", r.StdErr);
    }

    [Fact]
    public void UnknownFlag_IsUsage()
    {
        CliResult r = Run("--no-such-flag");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Empty(r.StdOut);
        Assert.False(string.IsNullOrWhiteSpace(r.StdErr));
    }

    [Fact]
    public void InvalidTimeout_IsInvalidInput()
    {
        CliResult r = RunWithCommand(Fixtures.Echo, "--json", "--timeout", "abc");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement o = Envelope(r.StdOut);
        Assert.False(o.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_duration", o.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, o.GetProperty("result").ValueKind);
    }

    [Fact]
    public void TimeoutSingleSegmentOverflow_Exit3_JsonEnvelope()
    {
        CliResult r = RunWithCommand(Fixtures.Echo, "--json", "--timeout", new string('9', 300) + "s");
        AssertInvalidDurationEnvelope(r);
    }

    [Fact]
    public void TimeoutCumulativeOverflow_Exit3_JsonEnvelope()
    {
        CliResult r = RunWithCommand(Fixtures.Echo, "--json", "--timeout", "600000000000s600000000000s");
        AssertInvalidDurationEnvelope(r);
    }

    private static void AssertInvalidDurationEnvelope(CliResult r)
    {
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(3, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("runx", env.GetProperty("tool").GetString());
        Assert.Equal("0.12.0", env.GetProperty("version").GetString());
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_duration", env.GetProperty("error").GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(env.GetProperty("error").GetProperty("message").GetString()));
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.DoesNotContain("RUNX_ENV_FIXTURE", r.StdOut);
    }

    [Fact]
    public void OutPathIsFile_IsInvalidInput()
    {
        string file = Path.GetTempFileName();
        try
        {
            CliResult r = RunWithCommand(Fixtures.Echo, "--json", "--out", file);
            Assert.Equal(ExitCodes.InvalidInput, r.Exit);
            JsonElement o = Envelope(r.StdOut);
            Assert.Equal("invalid_out", o.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Echo_HumanAndOutDir_BytesMatchFiles()
    {
        string dir = Directory.CreateTempSubdirectory("runx-cli-out-").FullName;
        try
        {
            // Windows 上 --out 同时接受 /
            string outArg = dir.Replace('\\', '/');
            CliResult r = RunWithCommand(Fixtures.Echo, "--no-color", "--out", outArg);
            Assert.Equal(ExitCodes.Ok, r.Exit);
            string stdoutFile = Path.Combine(dir, "stdout");
            string stderrFile = Path.Combine(dir, "stderr");
            Assert.True(File.Exists(stdoutFile));
            Assert.True(File.Exists(stderrFile));
            long stdoutBytes = new FileInfo(stdoutFile).Length;
            Assert.Matches($@"stdout\s+{stdoutBytes}", r.StdOut);
            Assert.True(stdoutBytes > 0);
            Assert.DoesNotContain("hello", r.StdOut);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Nonzero_DoesNotPassthrough_KeepsChildCodeInResult()
    {
        CliResult r = RunWithCommand(Fixtures.ExitSeven, "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement o = Envelope(r.StdOut);
        Assert.False(o.GetProperty("ok").GetBoolean());
        Assert.Equal("nonzero_exit", o.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(7, o.GetProperty("result").GetProperty("exit_code").GetInt32());
    }

    [Fact]
    public void Quiet_PrintsChildExitCodeOnly()
    {
        CliResult r = RunWithCommand(Fixtures.Echo, "-q", "--no-color");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("0\n", r.StdOut);
    }

    [Fact]
    public void Verbose_AddsCommandLine()
    {
        CliResult r = RunWithCommand(Fixtures.Echo, "-v", "--no-color");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("command", r.StdOut);
        Assert.Contains(CommandRunner.FormatCommand(Fixtures.Echo.Tokens()), r.StdOut);
    }

    [Fact]
    public void DryRun_DoesNotSpawnOrWriteOut()
    {
        string dir = Path.Combine(Path.GetTempPath(), "runx-dry-run-" + Guid.NewGuid().ToString("N"));
        CliResult r = RunWithCommand(Fixtures.Echo, "--json", "--dry-run", "--out", dir);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.False(Directory.Exists(dir));
        JsonElement o = Envelope(r.StdOut);
        Assert.True(o.GetProperty("ok").GetBoolean());
        Assert.True(o.GetProperty("result").GetProperty("dry_run").GetBoolean());
        Assert.Equal(JsonValueKind.Null, o.GetProperty("result").GetProperty("exit_code").ValueKind);
        Assert.Equal(JsonValueKind.Null, o.GetProperty("result").GetProperty("duration_ms").ValueKind);
    }

    [Fact]
    public void MissingExecutable_IsNotFound()
    {
        CliResult r = Run("--json", "--", Fixtures.Missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        JsonElement o = Envelope(r.StdOut);
        Assert.Equal("command_not_found", o.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, o.GetProperty("result").ValueKind);
    }

    [Fact]
    public void Timeout_Returns124()
    {
        CliResult r = RunWithCommand(Fixtures.Sleep, "--json", "--timeout", "300ms");
        Assert.Equal(ExitCodes.Timeout, r.Exit);
        JsonElement o = Envelope(r.StdOut);
        Assert.False(o.GetProperty("ok").GetBoolean());
        Assert.Equal("timeout", o.GetProperty("error").GetProperty("code").GetString());
        Assert.True(o.GetProperty("result").GetProperty("timed_out").GetBoolean());
        Assert.Equal(JsonValueKind.Null, o.GetProperty("result").GetProperty("exit_code").ValueKind);
    }

    [Fact]
    public void JsonStdout_IsSingleEnvelope()
    {
        CliResult r = RunWithCommand(Fixtures.Echo, "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        using JsonDocument doc = JsonDocument.Parse(r.StdOut);
        Assert.Equal("runx", doc.RootElement.GetProperty("tool").GetString());
        Assert.DoesNotContain("\nhello", r.StdOut);
    }

    /// <summary>示例即契约：runx --tee -- dotnet --version</summary>
    [Fact]
    public void Example_RunxTeeDotnetVersion_ForwardsToStderr()
    {
        CliResult r = Run("--tee", "--no-color", "--", "dotnet", "--version");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("exit", r.StdOut);
        Assert.Contains("duration", r.StdOut);
        Assert.Contains("stdout", r.StdOut);
        Assert.Contains("stderr", r.StdOut);
        Assert.False(string.IsNullOrWhiteSpace(r.StdErr));
        Assert.DoesNotMatch(@"^[\s\d\.]+$", r.StdOut.Trim());
    }

    [Fact]
    public void JsonTee_EnvelopeOnStdout_ChildOnStderr()
    {
        CliResult r = Run("--json", "--tee", "--", "dotnet", "--version");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement o = Envelope(r.StdOut);
        Assert.True(o.GetProperty("ok").GetBoolean());
        Assert.Equal("0.12.0", o.GetProperty("version").GetString());
        Assert.True(o.GetProperty("result").GetProperty("stdout_bytes").GetInt64() > 0);
        Assert.False(o.GetProperty("result").TryGetProperty("tee", out _));
        Assert.False(string.IsNullOrWhiteSpace(r.StdErr));
    }

    [Fact]
    public void TeeAndOut_BytesMatchFiles_AndStderrHasOutput()
    {
        string dir = Directory.CreateTempSubdirectory("runx-cli-tee-out-").FullName;
        try
        {
            string outArg = dir.Replace('\\', '/');
            CliResult r = RunWithCommand(Fixtures.Echo, "--no-color", "--tee", "--out", outArg);
            Assert.Equal(ExitCodes.Ok, r.Exit);
            string stdoutFile = Path.Combine(dir, "stdout");
            long stdoutBytes = new FileInfo(stdoutFile).Length;
            Assert.Matches($@"stdout\s+{stdoutBytes}", r.StdOut);
            Assert.Contains("hello", r.StdErr);
            Assert.DoesNotContain("hello", r.StdOut);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private const string FixtureKeyA = "RUNX_ENV_FIXTURE_A";
    private const string FixtureKeyZ = "RUNX_ENV_FIXTURE_Z";
    private const string FixtureValue = "runx-env-fixture-value-not-a-secret";

    private static CliResult RunWithEnvFixture(params string[] args)
    {
        lock (Gate)
        {
            string? oldA = Environment.GetEnvironmentVariable(FixtureKeyA);
            string? oldZ = Environment.GetEnvironmentVariable(FixtureKeyZ);
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
                Environment.SetEnvironmentVariable(FixtureKeyZ, FixtureValue);
                Environment.SetEnvironmentVariable(FixtureKeyA, FixtureValue);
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
                Environment.SetEnvironmentVariable(FixtureKeyA, oldA);
                Environment.SetEnvironmentVariable(FixtureKeyZ, oldZ);
                Console.SetOut(oldOut);
                Console.SetError(oldErr);
            }
        }
    }

    private static bool HasPathLikeKey(JsonElement env)
    {
        foreach (JsonProperty property in env.EnumerateObject())
        {
            if (property.Name.Equals("PATH", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>示例即契约：runx --env --json -- dotnet --version</summary>
    [Fact]
    public void Example_RunxEnvJsonDotnetVersion_IncludesEnvObject()
    {
        CliResult r = Run("--env", "--json", "--", "dotnet", "--version");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement o = Envelope(r.StdOut);
        Assert.True(o.GetProperty("ok").GetBoolean());
        Assert.Equal("0.12.0", o.GetProperty("version").GetString());
        JsonElement env = o.GetProperty("result").GetProperty("env");
        Assert.Equal(JsonValueKind.Object, env.ValueKind);
        Assert.True(HasPathLikeKey(env));
    }

    [Fact]
    public void JsonWithoutEnv_OmitsEnvProperty()
    {
        CliResult r = RunWithCommand(Fixtures.Echo, "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.False(result.TryGetProperty("env", out _));
        Assert.False(result.TryGetProperty("tail_bytes", out _));
        Assert.False(result.TryGetProperty("stdout_tail", out _));
        Assert.False(result.TryGetProperty("stderr_tail", out _));
    }

    [Fact]
    public void EnvJson_IsObjectWithPathLikeKey_SortedOrdinal_IncludesFixture()
    {
        CliResult r = RunWithEnvFixture(["--env", "--json", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut).GetProperty("result").GetProperty("env");
        Assert.Equal(JsonValueKind.Object, env.ValueKind);
        Assert.True(HasPathLikeKey(env));
        Assert.Equal(FixtureValue, env.GetProperty(FixtureKeyA).GetString());
        Assert.Equal(FixtureValue, env.GetProperty(FixtureKeyZ).GetString());

        var names = new List<string>();
        foreach (JsonProperty property in env.EnumerateObject())
        {
            names.Add(property.Name);
        }

        Assert.Equal(names.OrderBy(n => n, StringComparer.Ordinal).ToList(), names);
        Assert.True(names.IndexOf(FixtureKeyA) < names.IndexOf(FixtureKeyZ));
    }

    [Fact]
    public void EnvHuman_DoesNotPrintValues()
    {
        CliResult r = RunWithEnvFixture(["--no-color", "--env", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.DoesNotContain(FixtureValue, r.StdOut);
        Assert.DoesNotContain(FixtureKeyA, r.StdOut);
        Assert.Contains("exit", r.StdOut);
    }

    [Fact]
    public void EnvVerbose_PrintsKeyCountOnly()
    {
        CliResult r = RunWithEnvFixture(["-v", "--no-color", "--env", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Matches(@"env\s+\d+ keys", r.StdOut);
        Assert.DoesNotContain(FixtureValue, r.StdOut);
        Assert.Contains("command", r.StdOut);
    }

    [Fact]
    public void EnvQuiet_StillPrintsChildExitCodeOnly()
    {
        CliResult r = RunWithEnvFixture(["-q", "--no-color", "--env", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("0\n", r.StdOut);
        Assert.DoesNotContain(FixtureValue, r.StdOut);
    }

    [Fact]
    public void DryRun_EnvJson_IncludesEnvWithoutSpawning()
    {
        string dir = Path.Combine(Path.GetTempPath(), "runx-dry-env-" + Guid.NewGuid().ToString("N"));
        CliResult r = RunWithEnvFixture(
            ["--json", "--env", "--dry-run", "--out", dir, "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.False(Directory.Exists(dir));
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.True(result.GetProperty("dry_run").GetBoolean());
        JsonElement env = result.GetProperty("env");
        Assert.Equal(JsonValueKind.Object, env.ValueKind);
        Assert.True(HasPathLikeKey(env));
        Assert.Equal(FixtureValue, env.GetProperty(FixtureKeyA).GetString());
    }
}
