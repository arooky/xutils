using System.Text;
using System.Text.Json;
using Runx;

namespace Runx.Tests;

/// <summary>
/// show 与 --out 记录的命令级覆盖。与 <see cref="CliTests"/> 共用控制台锁。
/// 只 spawn 夹具命令；记录目录都是本测试创建的临时目录。
/// </summary>
public partial class ShowTests
{
    private sealed record CliResult(int Exit, string StdOut, string StdErr);

    private static CliResult Run(params string[] args)
    {
        lock (CliTests.Gate)
        {
            return RunUnlocked(args);
        }
    }

    private static CliResult RunUnlocked(string[] args)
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

    private static CliResult RunIn(string cwd, params string[] args)
    {
        lock (CliTests.Gate)
        {
            string previous = Directory.GetCurrentDirectory();
            try
            {
                Directory.SetCurrentDirectory(cwd);
                return RunUnlocked(args);
            }
            finally
            {
                Directory.SetCurrentDirectory(previous);
            }
        }
    }

    private static JsonElement Envelope(string stdout)
    {
        using JsonDocument doc = JsonDocument.Parse(stdout);
        return doc.RootElement.Clone();
    }

    private static void AssertSameResult(JsonElement executed, JsonElement shown)
    {
        Assert.Equal(executed.GetProperty("command").GetString(), shown.GetProperty("command").GetString());
        Assert.Equal(executed.GetProperty("exit_code").GetRawText(), shown.GetProperty("exit_code").GetRawText());
        Assert.Equal(executed.GetProperty("duration_ms").GetRawText(), shown.GetProperty("duration_ms").GetRawText());
        Assert.Equal(executed.GetProperty("stdout_bytes").GetInt64(), shown.GetProperty("stdout_bytes").GetInt64());
        Assert.Equal(executed.GetProperty("stderr_bytes").GetInt64(), shown.GetProperty("stderr_bytes").GetInt64());
        Assert.Equal(executed.GetProperty("out_dir").GetString(), shown.GetProperty("out_dir").GetString());
        Assert.Equal(executed.GetProperty("timed_out").GetBoolean(), shown.GetProperty("timed_out").GetBoolean());
        Assert.Equal(executed.GetProperty("cancelled").GetBoolean(), shown.GetProperty("cancelled").GetBoolean());
        Assert.Equal(executed.GetProperty("dry_run").GetBoolean(), shown.GetProperty("dry_run").GetBoolean());
        Assert.Equal(executed.GetProperty("argv").GetRawText(), shown.GetProperty("argv").GetRawText());
    }

    /// <summary>示例即契约：runx --out runx-out -- dotnet --version 然后 runx show runx-out --json。</summary>
    [Fact]
    public void HelpExamples_OutThenShow_RoundTrip()
    {
        string cwd = Directory.CreateTempSubdirectory("runx-show-example-").FullName;
        try
        {
            CliResult executed = RunIn(cwd, "--no-color", "--out", "runx-out", "--", "dotnet", "--version");
            Assert.Equal(ExitCodes.Ok, executed.Exit);
            Assert.Contains("exit", executed.StdOut);
            string recordDir = Path.Combine(cwd, "runx-out");
            Assert.True(File.Exists(Path.Combine(recordDir, "run.json")));
            Assert.True(File.Exists(Path.Combine(recordDir, "stdout")));
            Assert.True(File.Exists(Path.Combine(recordDir, "stderr")));

            CliResult shown = RunIn(cwd, "show", "runx-out", "--json");
            Assert.Equal(ExitCodes.Ok, shown.Exit);
            JsonElement o = Envelope(shown.StdOut);
            Assert.True(o.GetProperty("ok").GetBoolean());
            Assert.Equal("show", o.GetProperty("command").GetString());
            Assert.Equal("0.14.0", o.GetProperty("version").GetString());
            Assert.Equal(JsonValueKind.Null, o.GetProperty("error").ValueKind);
            Assert.False(o.TryGetProperty("record_version", out _));
            Assert.Equal(0, o.GetProperty("result").GetProperty("exit_code").GetInt32());
            Assert.True(o.GetProperty("result").GetProperty("stdout_bytes").GetInt64() > 0);
        }
        finally
        {
            DeleteDirectory(cwd);
        }
    }

    [Fact]
    public void Show_HumanAndJson_MatchExecutionReport()
    {
        string dir = Directory.CreateTempSubdirectory("runx-show-round-").FullName;
        try
        {
            CliResult human = Run(["--no-color", "--out", dir, "--", .. Fixtures.Echo.Tokens()]);
            CliResult shownHuman = Run("show", "--no-color", dir);
            Assert.Equal(ExitCodes.Ok, human.Exit);
            Assert.Equal(ExitCodes.Ok, shownHuman.Exit);
            Assert.Equal(human.StdOut, shownHuman.StdOut);
            Assert.Empty(shownHuman.StdErr);
            Assert.DoesNotContain("hello", shownHuman.StdOut);

            string jsonDir = Path.Combine(dir, "json");
            CliResult json = Run(["--json", "--out", jsonDir, "--", .. Fixtures.Echo.Tokens()]);
            CliResult shown = Run("show", "--json", jsonDir);
            JsonElement executed = Envelope(json.StdOut);
            JsonElement viewed = Envelope(shown.StdOut);
            Assert.Equal("runx", executed.GetProperty("command").GetString());
            Assert.Equal("show", viewed.GetProperty("command").GetString());
            Assert.False(executed.TryGetProperty("record_version", out _));
            Assert.True(viewed.GetProperty("ok").GetBoolean());
            Assert.Equal(JsonValueKind.Null, viewed.GetProperty("error").ValueKind);
            AssertSameResult(executed.GetProperty("result"), viewed.GetProperty("result"));

            string record = File.ReadAllText(Path.Combine(jsonDir, "run.json"));
            Assert.Contains("\"record_version\":2", record, StringComparison.Ordinal);
            Assert.DoesNotContain(".tmp", string.Join('\n', Directory.GetFiles(jsonDir)), StringComparison.Ordinal);
            JsonElement file = Envelope(record);
            Assert.Equal("runx", file.GetProperty("command").GetString());
            Assert.Equal(2, file.GetProperty("record_version").GetInt32());
            AssertSameResult(executed.GetProperty("result"), file.GetProperty("result"));
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    [Fact]
    public void Show_TimeoutRecord_ExitsZero()
    {
        string dir = Directory.CreateTempSubdirectory("runx-show-timeout-").FullName;
        try
        {
            CliResult executed = Run(["--no-color", "--json", "--timeout", "300ms", "--out", dir, "--", .. Fixtures.Sleep.Tokens()]);
            Assert.Equal(ExitCodes.Timeout, executed.Exit);
            JsonElement executedResult = Envelope(executed.StdOut).GetProperty("result");
            Assert.True(executedResult.GetProperty("timed_out").GetBoolean());

            CliResult shown = Run("show", "--json", "--no-color", dir);
            Assert.Equal(ExitCodes.Ok, shown.Exit);
            Assert.Empty(shown.StdErr);
            JsonElement viewed = Envelope(shown.StdOut);
            Assert.True(viewed.GetProperty("ok").GetBoolean());
            Assert.Equal(JsonValueKind.Null, viewed.GetProperty("error").ValueKind);
            Assert.Equal("show", viewed.GetProperty("command").GetString());
            AssertSameResult(executedResult, viewed.GetProperty("result"));
            Assert.Equal(JsonValueKind.Null, viewed.GetProperty("result").GetProperty("exit_code").ValueKind);
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    [Fact]
    public void Show_NonZeroChild_DoesNotPassthrough()
    {
        string dir = Directory.CreateTempSubdirectory("runx-show-nz-").FullName;
        try
        {
            CliResult executed = Run(["--json", "--out", dir, "--", .. Fixtures.ExitSeven.Tokens()]);
            Assert.Equal(ExitCodes.ResultNo, executed.Exit);
            CliResult shown = Run("--json", "show", dir);
            Assert.Equal(ExitCodes.Ok, shown.Exit);
            Assert.Equal(7, Envelope(shown.StdOut).GetProperty("result").GetProperty("exit_code").GetInt32());
            CliResult quiet = Run("-q", "--no-color", "show", dir);
            Assert.Equal(ExitCodes.Ok, quiet.Exit);
            Assert.Equal("7\n", quiet.StdOut);
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    [Fact]
    public void Out_WithEnv_RecordOmitsValues()
    {
        string dir = Directory.CreateTempSubdirectory("runx-show-env-").FullName;
        const string key = "RUNX_SHOW_ENV_FIXTURE";
        const string value = "runx-env-fixture-value-not-a-secret";
        lock (CliTests.Gate)
        {
            string? previous = Environment.GetEnvironmentVariable(key);
            try
            {
                Environment.SetEnvironmentVariable(key, value);
                CliResult executed = RunUnlocked(["--env", "--json", "--out", dir, "--", .. Fixtures.Echo.Tokens()]);
                Assert.Equal(ExitCodes.Ok, executed.Exit);
                Assert.Equal(value, Envelope(executed.StdOut).GetProperty("result").GetProperty("env").GetProperty(key).GetString());
                string record = File.ReadAllText(Path.Combine(dir, "run.json"));
                Assert.DoesNotContain(value, record, StringComparison.Ordinal);
                Assert.DoesNotContain(key, record, StringComparison.Ordinal);
                Assert.False(Envelope(record).GetProperty("result").TryGetProperty("env", out _));
                CliResult shown = RunUnlocked(["show", "--json", dir]);
                Assert.False(Envelope(shown.StdOut).GetProperty("result").TryGetProperty("env", out _));
                Assert.DoesNotContain(value, shown.StdOut, StringComparison.Ordinal);
            }
            finally
            {
                Environment.SetEnvironmentVariable(key, previous);
                DeleteDirectory(dir);
            }
        }
    }

    [Fact]
    public void Show_TailMatchesExecutionTail()
    {
        string dir = Directory.CreateTempSubdirectory("runx-show-tail-").FullName;
        string source = Path.Combine(dir, "source.bin");
        try
        {
            byte[] payload = new byte[64];
            for (int i = 0; i < payload.Length; i++)
            {
                payload[i] = (byte)(i + 1);
            }

            payload[10] = (byte)'\r';
            payload[11] = (byte)'\n';
            payload[12] = (byte)'\n';
            File.WriteAllBytes(source, payload);
            CliResult executed = Run(
                ["--json", "--out", dir, "--tail-bytes", "8", "--", .. Fixtures.CopyFiles(source).Tokens()]);
            Assert.Equal(ExitCodes.Ok, executed.Exit);
            JsonElement execTail = Envelope(executed.StdOut).GetProperty("result").GetProperty("stdout_tail");
            CliResult shown = Run("show", dir, "--tail-bytes", "8", "--json");
            Assert.Equal(ExitCodes.Ok, shown.Exit);
            JsonElement showTail = Envelope(shown.StdOut).GetProperty("result").GetProperty("stdout_tail");
            Assert.Equal(execTail.GetProperty("base64").GetString(), showTail.GetProperty("base64").GetString());
            Assert.Equal(execTail.GetProperty("bytes").GetInt32(), showTail.GetProperty("bytes").GetInt32());
            Assert.Equal(execTail.GetProperty("truncated").GetBoolean(), showTail.GetProperty("truncated").GetBoolean());
            Assert.Equal(execTail.GetProperty("text").GetString(), showTail.GetProperty("text").GetString());
            byte[] stored = File.ReadAllBytes(Path.Combine(dir, "stdout"));
            Assert.Equal(payload, stored);
            Assert.Equal(payload.Length, Envelope(shown.StdOut).GetProperty("result").GetProperty("stdout_bytes").GetInt64());
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    [Fact]
    public void Capture_KeepsCrLfAndLfBytes()
    {
        string dir = Directory.CreateTempSubdirectory("runx-show-nl-").FullName;
        string source = Path.Combine(dir, "lines.bin");
        try
        {
            byte[] payload = "a\r\nb\n"u8.ToArray();
            File.WriteAllBytes(source, payload);
            string outArg = dir.Replace('\\', '/');
            CliResult executed = Run(["--json", "--out", outArg, "--", .. Fixtures.CopyFiles(source).Tokens()]);
            Assert.Equal(ExitCodes.Ok, executed.Exit);
            Assert.Equal(payload.Length, Envelope(executed.StdOut).GetProperty("result").GetProperty("stdout_bytes").GetInt64());
            Assert.Equal(payload, File.ReadAllBytes(Path.Combine(dir, "stdout")));
            CliResult shown = Run("show", "--json", dir);
            Assert.Equal(payload.Length, Envelope(shown.StdOut).GetProperty("result").GetProperty("stdout_bytes").GetInt64());
            Assert.False(Envelope(shown.StdOut).GetProperty("result").TryGetProperty("stdout_tail", out _));
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    [Fact]
    public void Show_AcceptsEitherPathSeparator()
    {
        string dir = Directory.CreateTempSubdirectory("runx-show-sep-").FullName;
        try
        {
            string forward = dir.Replace('\\', '/');
            CliResult executed = Run(["--no-color", "--out", forward, "--", .. Fixtures.Echo.Tokens()]);
            Assert.Equal(ExitCodes.Ok, executed.Exit);
            CliResult shown = Run("show", "--no-color", forward);
            Assert.Equal(ExitCodes.Ok, shown.Exit);
            Assert.Equal(executed.StdOut, shown.StdOut);
            if (OperatingSystem.IsWindows())
            {
                CliResult backslash = Run("show", "--json", dir);
                Assert.Equal(ExitCodes.Ok, backslash.Exit);
                Assert.Equal("show", Envelope(backslash.StdOut).GetProperty("command").GetString());
            }
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    [Fact]
    public void Show_DoesNotExecuteRecordedArgv()
    {
        string dir = Directory.CreateTempSubdirectory("runx-show-nospawn-").FullName;
        try
        {
            Assert.Equal(ExitCodes.Ok, Run(["--out", dir, "--", .. Fixtures.Echo.Tokens()]).Exit);
            string path = Path.Combine(dir, "run.json");
            string text = File.ReadAllText(path);
            string original = OperatingSystem.IsWindows() ? "\"argv\":[\"cmd\"" : "\"argv\":[\"/bin/sh\"";
            string replaced = text.Replace(original, "\"argv\":[\"no-such-runx-show-spawn\"", StringComparison.Ordinal);
            Assert.NotEqual(text, replaced);
            File.WriteAllText(path, replaced);
            CliResult shown = Run("show", "--json", dir);
            Assert.Equal(ExitCodes.Ok, shown.Exit);
            Assert.Equal("no-such-runx-show-spawn", Envelope(shown.StdOut).GetProperty("result").GetProperty("argv")[0].GetString());
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    [Fact]
    public void Show_RejectsBadRecords()
    {
        string dir = Directory.CreateTempSubdirectory("runx-show-bad-").FullName;
        try
        {
            Assert.Equal(ExitCodes.Ok, Run(["--out", dir, "--", .. Fixtures.Echo.Tokens()]).Exit);
            string recordPath = Path.Combine(dir, "run.json");
            string original = File.ReadAllText(recordPath);

            File.AppendAllText(Path.Combine(dir, "stdout"), "x");
            AssertInvalid(Run("show", "--json", dir));
            File.WriteAllBytes(Path.Combine(dir, "stdout"), File.ReadAllBytes(Path.Combine(dir, "stdout"))[..^1]);

            File.Delete(Path.Combine(dir, "stderr"));
            AssertInvalid(Run("show", "--json", dir));
            File.WriteAllBytes(Path.Combine(dir, "stderr"), []);

            File.WriteAllText(recordPath, "{");
            AssertInvalid(Run("show", "--json", dir));

            File.WriteAllText(recordPath, original.Replace("\"tool\":\"runx\"", "\"tool\":\"nope\"", StringComparison.Ordinal));
            AssertInvalid(Run("show", "--json", dir));

            File.WriteAllText(recordPath, original.Replace("\"record_version\":2", "\"record_version\":3", StringComparison.Ordinal));
            AssertInvalid(Run("show", "--json", dir));
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    [Fact]
    public void Show_MissingDirectoryOrRecord_IsNotFound()
    {
        string missing = Path.Combine(Path.GetTempPath(), "runx-show-missing-" + Guid.NewGuid().ToString("N"));
        CliResult absent = Run("show", "--json", missing);
        Assert.Equal(ExitCodes.NotFound, absent.Exit);
        Assert.Equal("record_not_found", Envelope(absent.StdOut).GetProperty("error").GetProperty("code").GetString());

        string dir = Directory.CreateTempSubdirectory("runx-show-norecord-").FullName;
        try
        {
            CliResult noRecord = Run("show", "--json", dir);
            Assert.Equal(ExitCodes.NotFound, noRecord.Exit);
            Assert.Equal("record_not_found", Envelope(noRecord.StdOut).GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    [Fact]
    public void Show_RejectsExecutionOptions()
    {
        string dir = Directory.CreateTempSubdirectory("runx-show-usage-").FullName;
        string side = Path.Combine(Path.GetTempPath(), "runx-show-side-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Equal(ExitCodes.Ok, Run(["--out", dir, "--", .. Fixtures.Echo.Tokens()]).Exit);
            AssertUsage(Run("--timeout", "1s", "show", dir));
            AssertUsage(Run("--tee", "show", dir));
            AssertUsage(Run("--env", "show", dir));
            AssertUsage(Run("--dry-run", "show", dir));
            AssertUsage(Run("--out", side, "show", dir));
            Assert.False(Directory.Exists(side));
            AssertUsage(Run("show", dir, "--"));
            AssertUsage(Run("show", dir, "--timeout", "1s"));
            CliResult badTail = Run("--json", "show", "--tail-bytes", "0", dir);
            Assert.Equal(ExitCodes.InvalidInput, badTail.Exit);
            Assert.Equal("invalid_tail_bytes", Envelope(badTail.StdOut).GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            DeleteDirectory(dir);
            if (Directory.Exists(side))
            {
                DeleteDirectory(side);
            }
        }
    }

    [Fact]
    public void DoubleDashShow_StillExecutesProgramNamedShow()
    {
        CliResult r = Run("--json", "--", "show");
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal("command_not_found", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("runx", Envelope(r.StdOut).GetProperty("command").GetString());
    }

    [Fact]
    public void CommandNotFound_DoesNotWriteRecord()
    {
        string dir = Directory.CreateTempSubdirectory("runx-show-missing-cmd-").FullName;
        try
        {
            CliResult r = Run("--out", dir, "--", Fixtures.Missing);
            Assert.Equal(ExitCodes.NotFound, r.Exit);
            Assert.False(File.Exists(Path.Combine(dir, "run.json")));
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    [Fact]
    public void RecordWrite_WhenRunJsonIsDirectory_LeavesNoTemp()
    {
        string dir = Directory.CreateTempSubdirectory("runx-show-atom-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "run.json"));
            CliResult r = Run(["--json", "--out", dir, "--", .. Fixtures.Echo.Tokens()]);
            Assert.Equal(ExitCodes.InvalidInput, r.Exit);
            Assert.Equal("invalid_out", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(JsonValueKind.Null, Envelope(r.StdOut).GetProperty("result").ValueKind);
            Assert.DoesNotContain(Directory.GetFiles(dir, "*", SearchOption.AllDirectories), path => path.EndsWith(".tmp", StringComparison.Ordinal));
        }
        finally
        {
            DeleteDirectory(dir);
        }
    }

    private static void AssertInvalid(CliResult result)
    {
        Assert.Equal(ExitCodes.InvalidInput, result.Exit);
        JsonElement error = Envelope(result.StdOut).GetProperty("error");
        Assert.Equal("invalid_record", error.GetProperty("code").GetString());
        Assert.DoesNotContain("hello", error.GetProperty("message").GetString());
    }

    private static void AssertUsage(CliResult result)
    {
        Assert.Equal(ExitCodes.Usage, result.Exit);
        Assert.Empty(result.StdOut);
    }

    private static void DeleteDirectory(string path)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }

                return;
            }
            catch (Exception e) when (e is (IOException or UnauthorizedAccessException) && attempt < 4)
            {
                Thread.Sleep(50);
            }
        }
    }
}
