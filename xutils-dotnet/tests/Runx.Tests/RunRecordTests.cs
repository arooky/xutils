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
            Digests = new(CaptureDigests.Compute(new MemoryStream(new byte[14])),
                CaptureDigests.Compute(new MemoryStream())),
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
            """{"tool":"runx","version":"0.14.0","command":"show","ok":true,"result":{"command":"dotnet --version","argv":["dotnet","--version"],"exit_code":0,"duration_ms":45.125,"stdout_bytes":14,"stderr_bytes":0,"out_dir":"runx-out","timeout_ms":null,"timed_out":false,"cancelled":false,"dry_run":false},"error":null}""",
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
            Assert.Contains("\"record_version\":2", text, StringComparison.Ordinal);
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
    public void Write_CountsFinalUtf8BytesIncludingLf_AndPreservesOldRecordOnOverflow()
    {
        string dir = Directory.CreateTempSubdirectory("runx-limit-").FullName;
        try
        {
            string path = Path.Combine(dir, "run.json");
            File.WriteAllBytes(Path.Combine(dir, "stdout"), new byte[14]);
            File.WriteAllBytes(Path.Combine(dir, "stderr"), []);

            const int limit = 1_048_576;
            const string token = "中文😀\u0001";
            RunReport report = Sample() with { Command = token, Argv = [token] };
            int padding = limit - Encoding.UTF8.GetByteCount(JsonOut.Record(report, null) + "\n");
            string command = token + new string('x', padding / 2);
            report = report with { Command = command, Argv = [command], OutDir = report.OutDir + new string('y', padding % 2) };

            // 仅终端报告包含的字段不计入记录大小。
            RunRecordStore.Write(dir, report with { Env = new() { ["FIXTURE"] = "value" } }, null);
            byte[] stored = File.ReadAllBytes(path);
            Assert.Equal(limit, stored.Length);
            Assert.Equal((byte)'\n', stored[^1]);
            RunReport loaded = RunRecordStore.Load(dir, null);
            Assert.Equal(command, loaded.Command);
            Assert.Equal(report.Argv, loaded.Argv);

            RunReport oversized = report with { OutDir = report.OutDir + "z" };
            RunxException error = Assert.Throws<RunxException>(() => RunRecordStore.Write(dir, oversized, null));
            Assert.Equal("invalid_out", error.Code);
            Assert.Equal(3, error.ExitCode);
            Assert.Contains("命令已执行", error.Message);
            Assert.DoesNotContain(token, error.Message);
            Assert.Equal(stored, File.ReadAllBytes(path));
            Assert.Equal(3, Directory.GetFiles(dir).Length);

            // 同样的超限字节由外部写入时，读端保持 invalid_record。
            File.AppendAllText(path, "\n");
            Assert.Equal("invalid_record", Assert.Throws<RunxException>(() => RunRecordStore.Load(dir, null)).Code);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Write_ConcurrentRecord_IsNotReplaced()
    {
        string dir = Directory.CreateTempSubdirectory("runx-report-race-").FullName;
        try
        {
            using var output = OutputDirectory.Open(dir);
            output.BeginPublication();
            string path = Path.Combine(dir, "run.json");
            File.WriteAllText(path, "original");
            var error = Assert.Throws<RunxException>(() => RunRecordStore.Write(output, Sample(), null));
            Assert.Equal("invalid_out", error.Code);
            Assert.Equal("original", File.ReadAllText(path));
            Assert.True(File.Exists(Path.Combine(dir, OutputDirectory.Incomplete)));
            Assert.Empty(Directory.GetFiles(dir, ".runx-*.tmp"));
        }
        finally { Directory.Delete(dir, recursive: true); }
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
