using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Runx;

namespace Runx.Tests;

/// <summary>
/// --tail-bytes 的命令级覆盖。与 <see cref="CliTests"/> 共用控制台锁。
/// 落盘只使用本测试创建的临时目录；--env 只断言白名单合成变量。
/// </summary>
public class TailCliTests
{
    private const string FixtureKey = "RUNX_TAIL_FIXTURE";
    private const string FixtureValue = "synthetic-tail-env";

    private sealed record CliResult(int Exit, string StdOut, string StdErr);

    private static CliResult Run(params string[] args)
    {
        lock (CliTests.Gate)
        {
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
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
            }
        }
    }

    private static JsonElement Envelope(string stdout)
    {
        using JsonDocument doc = JsonDocument.Parse(stdout);
        return doc.RootElement.Clone();
    }

    /// <summary>示例即契约：runx --tail-bytes 256 --json -- dotnet --version</summary>
    [Fact]
    public void Example_TailJson_DotnetVersion()
    {
        CliResult r = Run("--tail-bytes", "256", "--json", "--", "dotnet", "--version");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(256, result.GetProperty("tail_bytes").GetInt32());
        AssertTailObject(result.GetProperty("stdout_tail"), expectBytes: true);
        JsonElement stderrTail = result.GetProperty("stderr_tail");
        Assert.False(stderrTail.GetProperty("truncated").GetBoolean() && stderrTail.GetProperty("bytes").GetInt32() == 0);
        Assert.True(result.GetProperty("stdout_bytes").GetInt64() >= result.GetProperty("stdout_tail").GetProperty("bytes").GetInt32());
        Assert.False(result.TryGetProperty("env", out _));
        Assert.Empty(r.StdErr);
    }

    /// <summary>示例即契约：runx --tail-bytes 256 -- dotnet --version</summary>
    [Fact]
    public void Example_TailHuman_DotnetVersion()
    {
        CliResult r = Run("--no-color", "--tail-bytes", "256", "--", "dotnet", "--version");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("exit", r.StdOut);
        Assert.Contains("tail_bytes", r.StdOut);
        Assert.Contains("256", r.StdOut);
        Assert.Contains("stdout_tail", r.StdOut);
        Assert.Contains("stderr_tail", r.StdOut);
        Assert.DoesNotContain("\u001b", r.StdOut, StringComparison.Ordinal);
        Assert.Empty(r.StdErr);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1048577")]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("+1")]
    [InlineData("1.5")]
    [InlineData("-1")]
    public void InvalidValue_FailsBeforeSpawn(string token)
    {
        AssertRejected(ExitCodes.InvalidInput, "invalid_tail_bytes", ["--tail-bytes", token]);
    }

    [Fact]
    public void MissingValue_FailsBeforeSpawn()
    {
        string marker = NewMarker();
        string dir = NewDir();
        try
        {
            CliResult r = Run(["--out", dir, "--tail-bytes", "--", .. Fixtures.TouchMarker(marker).Tokens()]);
            Assert.Equal(ExitCodes.Usage, r.Exit);
            Assert.False(File.Exists(marker));
            Assert.False(Directory.Exists(dir));
        }
        finally
        {
            Cleanup(marker, dir);
        }
    }

    [Fact]
    public void Duplicate_FailsBeforeSpawn()
    {
        AssertRejected(ExitCodes.Usage, code: null, ["--tail-bytes", "4", "--tail-bytes", "8"]);
    }

    [Fact]
    public void DryRun_EchoesLimit_OmitsTails_DoesNotCreateFiles()
    {
        string marker = NewMarker();
        string dir = NewDir();
        try
        {
            CliResult r = Run(
                ["--json", "--dry-run", "--tail-bytes", "1048576", "--out", dir, "--", .. Fixtures.TouchMarker(marker).Tokens()]);
            Assert.Equal(ExitCodes.Ok, r.Exit);
            Assert.False(File.Exists(marker));
            Assert.False(Directory.Exists(dir));
            JsonElement result = Envelope(r.StdOut).GetProperty("result");
            Assert.True(result.GetProperty("dry_run").GetBoolean());
            Assert.Equal(1_048_576, result.GetProperty("tail_bytes").GetInt32());
            Assert.False(result.TryGetProperty("stdout_tail", out _));
            Assert.False(result.TryGetProperty("stderr_tail", out _));

            CliResult human = Run(["--no-color", "--dry-run", "--tail-bytes", "01", "--", .. Fixtures.Echo.Tokens()]);
            Assert.Equal(ExitCodes.Ok, human.Exit);
            Assert.Contains("tail_bytes", human.StdOut);
            Assert.Contains("1", human.StdOut);
            Assert.DoesNotContain("stdout_tail", human.StdOut);
            Assert.DoesNotContain("stderr_tail", human.StdOut);
        }
        finally
        {
            Cleanup(marker, dir);
        }
    }

    [Fact]
    public void Quiet_KeepsExitCodeLine()
    {
        CliResult r = Run(["-q", "--no-color", "--tail-bytes", "16", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("0\n", r.StdOut);
        Assert.DoesNotContain("tail_bytes", r.StdOut);
    }

    [Fact]
    public void OutAndJson_KeepFullCapture()
    {
        byte[] payload = Repeat((byte)'Q', 20);
        payload[0] = 0x1B;
        string dir = Directory.CreateTempSubdirectory("runx-cli-tail-").FullName;
        string source = Path.Combine(dir, "src");
        File.WriteAllBytes(source, payload);
        string outDir = Path.Combine(dir, "out");
        try
        {
            CliResult r = Run(
                ["--json", "--no-color", "--tail-bytes", "4", "--out", outDir.Replace('\\', '/'), "--", .. Fixtures.CopyFiles(source).Tokens()]);
            Assert.Equal(ExitCodes.Ok, r.Exit);
            byte[] stored = File.ReadAllBytes(Path.Combine(outDir, "stdout"));
            Assert.Equal(payload, stored);
            JsonElement result = Envelope(r.StdOut).GetProperty("result");
            Assert.Equal(payload.LongLength, result.GetProperty("stdout_bytes").GetInt64());
            JsonElement tail = result.GetProperty("stdout_tail");
            Assert.Equal(4, tail.GetProperty("bytes").GetInt32());
            Assert.True(tail.GetProperty("truncated").GetBoolean());
            Assert.Equal(Convert.ToBase64String(payload[^4..]), tail.GetProperty("base64").GetString());
            Assert.Equal(Encoding.UTF8.GetString(payload[^4..]), tail.GetProperty("text").GetString());
            Assert.Equal(0, new FileInfo(Path.Combine(outDir, "stderr")).Length);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void HumanPreview_EscapesControls_AndMarksTruncation()
    {
        string marked = "\n\u001b[31m";
        byte[] payload = Encoding.UTF8.GetBytes(new string('A', 12) + marked);
        int limit = Encoding.UTF8.GetByteCount(marked);
        string dir = Directory.CreateTempSubdirectory("runx-cli-esc-").FullName;
        string source = Path.Combine(dir, "src");
        File.WriteAllBytes(source, payload);
        try
        {
            CliResult r = Run(["--no-color", "--tail-bytes", limit.ToString(), "--", .. Fixtures.CopyFiles(source).Tokens()]);
            Assert.Equal(ExitCodes.Ok, r.Exit);
            Assert.Contains("stdout_tail", r.StdOut);
            Assert.Contains("\\n", r.StdOut);
            Assert.Contains("\\u001b", r.StdOut);
            Assert.Contains("[truncated]", r.StdOut);
            Assert.DoesNotContain("\u001b", r.StdOut, StringComparison.Ordinal);
            Assert.DoesNotContain("\n\u001b", r.StdOut, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Tee_ForwardsLiveBytes_WhileReportKeepsTail()
    {
        CliResult r = Run(["--no-color", "--tee", "--tail-bytes", "64", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("hello", r.StdErr);
        Assert.Contains("stdout_tail", r.StdOut);
        Assert.Contains("hello", r.StdOut);
        Assert.Contains("exit", r.StdOut);

        CliResult json = Run(["--json", "--tee", "--tail-bytes", "64", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Contains("hello", result.GetProperty("stdout_tail").GetProperty("text").GetString());
        Assert.Contains("hello", json.StdErr);
        Assert.Equal("runx", Envelope(json.StdOut).GetProperty("tool").GetString());
        Assert.False(result.TryGetProperty("tee", out _));
    }

    [Fact]
    public void JsonQuiet_StillEmitsTailInEnvelope()
    {
        CliResult r = Run(["--json", "-q", "--tail-bytes", "8", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(8, result.GetProperty("tail_bytes").GetInt32());
        Assert.True(result.GetProperty("stdout_tail").GetProperty("bytes").GetInt32() > 0);
    }

    [Fact]
    public void NonzeroAndTimeout_KeepChildMeaningAndTail()
    {
        CliResult nonzero = Run(["--json", "--tail-bytes", "32", "--", .. Fixtures.EchoThenExitSeven.Tokens()]);
        Assert.Equal(ExitCodes.ResultNo, nonzero.Exit);
        JsonElement nonzeroResult = Envelope(nonzero.StdOut).GetProperty("result");
        Assert.Equal(7, nonzeroResult.GetProperty("exit_code").GetInt32());
        Assert.Equal("nonzero_exit", Envelope(nonzero.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("hello", nonzeroResult.GetProperty("stdout_tail").GetProperty("text").GetString());

        CliResult timed = Run(["--json", "--timeout", "400ms", "--tail-bytes", "32", "--", .. Fixtures.EchoThenHang.Tokens()]);
        Assert.Equal(ExitCodes.Timeout, timed.Exit);
        JsonElement timedResult = Envelope(timed.StdOut).GetProperty("result");
        Assert.Equal(JsonValueKind.Null, timedResult.GetProperty("exit_code").ValueKind);
        Assert.True(timedResult.GetProperty("timed_out").GetBoolean());
        Assert.Contains("hello", timedResult.GetProperty("stdout_tail").GetProperty("text").GetString());
    }

    [Fact]
    public void StartupFailure_ResultStaysNull()
    {
        CliResult r = Run("--json", "--tail-bytes", "8", "--", Fixtures.Missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        JsonElement root = Envelope(r.StdOut);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("result").ValueKind);
        Assert.Equal("command_not_found", root.GetProperty("error").GetProperty("code").GetString());
        Assert.DoesNotContain("stdout_tail", r.StdOut);
        Assert.DoesNotContain("tail_bytes", r.StdOut);
    }

    [Fact]
    public void EnvCombo_AssertsOnlySyntheticKey()
    {
        lock (CliTests.Gate)
        {
            string? previous = Environment.GetEnvironmentVariable(FixtureKey);
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
                Environment.SetEnvironmentVariable(FixtureKey, FixtureValue);
                Console.SetOut(outWriter);
                Console.SetError(errWriter);
                int exit = Program.Main(["--env", "--json", "--tail-bytes", "32", "--", .. Fixtures.Echo.Tokens()]);
                string stdout = outWriter.ToString();
                Assert.Equal(ExitCodes.Ok, exit);
                JsonElement result = Envelope(stdout).GetProperty("result");
                Assert.Equal(FixtureValue, result.GetProperty("env").GetProperty(FixtureKey).GetString());
                Assert.Equal(32, result.GetProperty("tail_bytes").GetInt32());
                Assert.Contains("hello", result.GetProperty("stdout_tail").GetProperty("text").GetString());
            }
            finally
            {
                Environment.SetEnvironmentVariable(FixtureKey, previous);
                Console.SetOut(oldOut);
                Console.SetError(oldErr);
            }
        }

        CliResult human = RunWithFixture(["--no-color", "-v", "--env", "--tail-bytes", "32", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Contains("env", human.StdOut);
        Assert.Contains("keys", human.StdOut);
        Assert.Contains("stdout_tail", human.StdOut);
        Assert.DoesNotContain(FixtureValue, human.StdOut);
        Assert.DoesNotContain(FixtureKey, human.StdOut);
    }

    [Fact]
    public async Task Stdin_IsInherited()
    {
        string host = FindRunxHost();
        byte[] payload = "stdin-tail-ok"u8.ToArray();
        var psi = new ProcessStartInfo
        {
            FileName = host,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("--tail-bytes");
        psi.ArgumentList.Add("64");
        psi.ArgumentList.Add("--json");
        psi.ArgumentList.Add("--");
        foreach (string token in Fixtures.CopyStdin().Tokens())
        {
            psi.ArgumentList.Add(token);
        }

        using var process = Process.Start(psi);
        Assert.NotNull(process);
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        process.StandardInput.BaseStream.Write(payload);
        process.StandardInput.Close();
        Assert.True(process.WaitForExit(20_000));
        string stdout = await stdoutTask;
        string stderr = await stderrTask;
        Assert.True(process.ExitCode == 0, stderr);
        JsonElement result = Envelope(stdout).GetProperty("result");
        Assert.Equal(Encoding.UTF8.GetString(payload), result.GetProperty("stdout_tail").GetProperty("text").GetString());
        Assert.Equal(payload.Length, result.GetProperty("stdout_bytes").GetInt64());
    }

    private static void AssertTailObject(JsonElement tail, bool expectBytes)
    {
        Assert.True(tail.TryGetProperty("base64", out _));
        Assert.True(tail.TryGetProperty("bytes", out _));
        Assert.True(tail.TryGetProperty("truncated", out _));
        Assert.True(tail.TryGetProperty("text", out _));
        if (expectBytes)
        {
            Assert.True(tail.GetProperty("bytes").GetInt32() > 0);
            Assert.False(string.IsNullOrEmpty(tail.GetProperty("base64").GetString()));
            Assert.False(string.IsNullOrEmpty(tail.GetProperty("text").GetString()));
        }
    }

    private static void AssertRejected(int exit, string? code, string[] prefix)
    {
        string marker = NewMarker();
        string dir = NewDir();
        try
        {
            string[] args = ["--json", .. prefix, "--out", dir, "--", .. Fixtures.TouchMarker(marker).Tokens()];
            CliResult r = Run(args);
            Assert.Equal(exit, r.Exit);
            Assert.False(File.Exists(marker));
            Assert.False(Directory.Exists(dir));
            if (code is not null)
            {
                JsonElement root = Envelope(r.StdOut);
                Assert.Equal(code, root.GetProperty("error").GetProperty("code").GetString());
                Assert.Equal(JsonValueKind.Null, root.GetProperty("result").ValueKind);
            }
        }
        finally
        {
            Cleanup(marker, dir);
        }
    }

    private static CliResult RunWithFixture(string[] args)
    {
        lock (CliTests.Gate)
        {
            string? previous = Environment.GetEnvironmentVariable(FixtureKey);
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
                Environment.SetEnvironmentVariable(FixtureKey, FixtureValue);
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
                Environment.SetEnvironmentVariable(FixtureKey, previous);
                Console.SetOut(oldOut);
                Console.SetError(oldErr);
            }
        }
    }

    private static string NewMarker()
        => Path.Combine(Path.GetTempPath(), "runx-spawn-" + Guid.NewGuid().ToString("N"));

    private static string NewDir()
        => Path.Combine(Path.GetTempPath(), "runx-out-" + Guid.NewGuid().ToString("N"));

    private static void Cleanup(string marker, string dir)
    {
        if (File.Exists(marker))
        {
            File.Delete(marker);
        }

        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>定位本次构建的框架依赖宿主，用来验证 stdin 继承。不是 AOT 发布物。</summary>
    private static string FindRunxHost()
    {
        string location = typeof(Program).Assembly.Location;
        DirectoryInfo? dir = new FileInfo(location).Directory;
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "Runx", "Runx.csproj")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        DirectoryInfo asmDir = new FileInfo(location).Directory!;
        string hostName = OperatingSystem.IsWindows() ? "runx.exe" : "runx";
        string host = Path.Combine(dir.FullName, "src", "Runx", "bin", asmDir.Parent!.Name, asmDir.Name, hostName);
        Assert.True(File.Exists(host), host);
        return host;
    }

    private static byte[] Repeat(byte value, int count)
    {
        byte[] buffer = new byte[count];
        Array.Fill(buffer, value);
        return buffer;
    }
}
