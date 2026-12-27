using System.Text.Json;

namespace Timex.Tests;

public partial class CliTests
{
    [Theory]
    [InlineData("--discard-child-output", "--child-output-dir", ".", "--", "missing")]
    [InlineData("--discard-child-output", "--discard-child-output", "--", "missing")]
    [InlineData("--discard-child-output=false", "--", "missing")]
    [InlineData("--child-output-dir", ".", "--child-output-dir", ".", "--", "missing")]
    [InlineData("--child-output-dir", "--", "missing")]
    [InlineData("--discard-child-output", "missing")]
    [InlineData("--child-output-dir", ".", "missing")]
    public void ChildOutput_InvalidOptionsAreRejectedBeforeExecution(params string[] args)
    {
        var result = Run(["--json", .. args]);
        Assert.Equal(2, result.Exit);
        Assert.Equal("usage_error", Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("stdout.bin")]
    [InlineData("stderr.bin")]
    public void ChildOutput_ProtectsExistingFiles(string name)
    {
        using WorkDir work = WorkDir.Create();
        string path = Path.Combine(work.Root, name);
        File.WriteAllText(path, "已存在");
        var result = Run("--json", "--child-output-dir", work.Root, "--", "missing");
        Assert.Equal(1, result.Exit);
        Assert.Equal("child_output_error", Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("已存在", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(work.Root));
    }
}

public class ChildOutputTests(SamplingHelperFixture helper) : IClassFixture<SamplingHelperFixture>
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LargeBinaryStreams_IncludeWarmupAndFailingRuns(bool discard)
    {
        using WorkDir work = WorkDir.Create();
        string source = Path.Combine(work.Root, "raw");
        string error = Path.Combine(work.Root, "err");
        byte[] data = new byte[1024 * 1024 + 1];
        new Random(173).NextBytes(data);
        File.WriteAllBytes(source, data);
        File.WriteAllBytes(error, data[..^1]);
        string[] options = discard ? ["--discard-child-output"] : ["--child-output-dir", work.Root];
        var result = TimexProcess.Run(["--json", "--resources", "--runs", "2", "--warmup", "1", .. options,
            "--", helper.ExePath, "--journal", work.Journal, "--raw-stdout", source, "--raw-stderr", error,
            "--exit-code", "7", "--child-output-dir", "literal"]);
        Assert.Equal(0, result.Exit);
        Assert.Empty(result.StdErr);
        using var doc = JsonDocument.Parse(result.StdOut);
        var body = doc.RootElement.GetProperty("result");
        Assert.Equal(discard ? "discard" : "files", body.GetProperty("child_output").GetString());
        Assert.Equal(2, body.GetProperty("statistics").GetProperty("nonzero_runs").GetInt32());
        Assert.Equal(3, work.ParentStarts);
        Assert.Contains("literal", File.ReadAllText(work.Journal));
        foreach (string name in new[] { "stdout.bin", "stderr.bin" })
        {
            string file = Path.Combine(work.Root, name);
            if (discard) Assert.False(File.Exists(file));
            else
            {
                byte[] expected = name == "stdout.bin" ? data : data[..^1];
                byte[] actual = File.ReadAllBytes(file);
                Assert.Equal(3 * expected.Length, actual.Length);
                for (int i = 0; i < 3; i++)
                    Assert.True(expected.AsSpan().SequenceEqual(actual.AsSpan(i * expected.Length, expected.Length)));
            }
        }
    }

    [Fact]
    public void Json_DefaultKeepsReportSeparateThroughWarmupsAndFailedRuns()
    {
        using WorkDir work = WorkDir.Create();
        string source = Path.Combine(work.Root, "out");
        string error = Path.Combine(work.Root, "err");
        const int size = 1024 * 1024 + 1;
        File.WriteAllText(source, new string('{', size));
        File.WriteAllText(error, new string('!', size));
        var result = TimexProcess.Run("--json", "--runs", "2", "--warmup", "1", "--",
            helper.ExePath, "--journal", work.Journal, "--raw-stdout", source, "--raw-stderr", error, "--exit-code", "7");
        Assert.Equal(0, result.Exit);
        var body = TimexProcess.Envelope(result.StdOut).GetProperty("result");
        Assert.Equal("stderr", body.GetProperty("child_output").GetString());
        Assert.Equal(2, body.GetProperty("statistics").GetProperty("nonzero_runs").GetInt32());
        Assert.Equal(3, work.ParentStarts);
        Assert.Equal(6 * size, result.StdErr.Length);
        Assert.Equal(3 * size, result.StdErr.AsSpan().Count('{'));
        Assert.Equal(3 * size, result.StdErr.AsSpan().Count('!'));
    }

    [Fact]
    public void ExistingDirectoryEntryPreventsAnyLaunch()
    {
        using WorkDir work = WorkDir.Create();
        Directory.CreateDirectory(Path.Combine(work.Root, "stderr.bin"));
        var result = TimexProcess.Run("--json", "--child-output-dir", work.Root, "--", helper.ExePath,
            "--journal", work.Journal);
        Assert.Equal(1, result.Exit);
        Assert.Equal(0, work.ParentStarts);
        Assert.False(File.Exists(Path.Combine(work.Root, "stdout.bin")));
    }
}
