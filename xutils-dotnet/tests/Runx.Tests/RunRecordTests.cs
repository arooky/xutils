using System.Text;
using System.Text.Json;
using Runx;

namespace Runx.Tests;

/// <summary>记录格式、golden 与原子写。文件系统是 I/O，使用临时目录。</summary>
public class RunRecordTests
{
    private static RunReport Sample(Dictionary<string, string>? env = null, TailSegment? tail = null)
        => new(
            "dotnet --version",
            ["dotnet", "--version"],
            0,
            45.125,
            14,
            0,
            "runx-out",
            null,
            false,
            false,
            false)
        {
            Env = env,
            TailBytes = tail is null ? null : 8,
            StdoutTail = tail,
        };

    [Fact]
    public void HumanAndShowJson_MatchGolden()
    {
        RunReport report = Sample();
        Assert.Equal(
            "exit       0\nduration   45.125 ms\nstdout     14\nstderr     0\n",
            report.ToHumanBlock(color: false, verbose: false));
        Assert.Equal(
            """{"tool":"runx","version":"0.6.0","command":"show","ok":true,"result":{"command":"dotnet --version","argv":["dotnet","--version"],"exit_code":0,"duration_ms":45.125,"stdout_bytes":14,"stderr_bytes":0,"out_dir":"runx-out","timeout_ms":null,"timed_out":false,"cancelled":false,"dry_run":false},"error":null}""",
            JsonOut.Envelope(report, command: JsonOut.ShowCommandName));
    }

    [Fact]
    public void RecordJson_OmitsEnvAndTail_AndRoundTrips()
    {
        string dir = Directory.CreateTempSubdirectory("runx-record-").FullName;
        try
        {
            RunReport report = Sample(
                new Dictionary<string, string> { ["RUNX_ENV_FIXTURE"] = "runx-env-fixture-value-not-a-secret" },
                TailSegment.From("secret-tail"u8, 20, 8));
            RunRecordStore.Write(dir, report, error: null);
            string path = Path.Combine(dir, "run.json");
            string text = File.ReadAllText(path);
            Assert.Contains("\"record_version\":1", text, StringComparison.Ordinal);
            Assert.DoesNotContain("runx-env-fixture-value-not-a-secret", text, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-tail", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\"env\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("stdout_tail", text, StringComparison.Ordinal);
            Assert.DoesNotContain(".tmp", string.Join('\n', Directory.GetFiles(dir)), StringComparison.Ordinal);

            RunReport loaded = RunRecord.Parse(text);
            Assert.Equal(report.Command, loaded.Command);
            Assert.Equal(report.Argv, loaded.Argv);
            Assert.Equal(report.ExitCode, loaded.ExitCode);
            Assert.Equal(report.DurationMs, loaded.DurationMs);
            Assert.Equal(report.StdoutBytes, loaded.StdoutBytes);
            Assert.Null(loaded.Env);
            Assert.Null(loaded.StdoutTail);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Write_WhenTargetIsDirectory_DeletesTempFile()
    {
        string dir = Directory.CreateTempSubdirectory("runx-record-fail-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "run.json"));
            RunxException ex = Assert.Throws<RunxException>(() => RunRecordStore.Write(dir, Sample(), error: null));
            Assert.Equal("invalid_out", ex.Code);
            Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
            Assert.DoesNotContain(
                Directory.GetFiles(dir),
                path => path.EndsWith(".tmp", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("""{"tool":"other","version":"0.5.0","command":"runx","record_version":1,"ok":true,"result":{},"error":null}""")]
    [InlineData("""{"tool":"runx","version":"0.5.0","command":"runx","record_version":2,"ok":true,"result":{},"error":null}""")]
    [InlineData("""{"tool":"runx","version":"0.5.0","command":"show","record_version":1,"ok":true,"result":{},"error":null}""")]
    public void Parse_RejectsCorruptWrongToolOrVersion(string json)
    {
        RunxException ex = Assert.Throws<RunxException>(() => RunRecord.Parse(json));
        Assert.Equal("invalid_record", ex.Code);
        Assert.DoesNotContain("secret", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Parse_RejectsEnvWithoutEchoingValue()
    {
        const string json = """
            {"tool":"runx","version":"0.5.0","command":"runx","record_version":1,"ok":true,"result":{"command":"dotnet --version","argv":["dotnet","--version"],"exit_code":0,"duration_ms":1,"stdout_bytes":0,"stderr_bytes":0,"out_dir":"d","timeout_ms":null,"timed_out":false,"cancelled":false,"dry_run":false,"env":{"SECRET":"runx-env-fixture-value-not-a-secret"}},"error":null}
            """;
        RunxException ex = Assert.Throws<RunxException>(() => RunRecord.Parse(json));
        Assert.Equal("invalid_record", ex.Code);
        Assert.DoesNotContain("runx-env-fixture-value-not-a-secret", ex.Message, StringComparison.Ordinal);
    }
}
