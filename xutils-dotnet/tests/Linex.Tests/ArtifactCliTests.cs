using System.Diagnostics;
using System.Text;
using Linex;

namespace Linex.Tests;

public partial class CliTests
{
    [Fact]
    public void DefaultDirectory_CountsFilesInCwd()
    {
        using var tmp = new TempDir();
        tmp.Write("a.txt", "one\n");
        CliResult r = RunInCwd(tmp.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("files      1", r.StdOut);
        Assert.Contains("lines      1", r.StdOut);
    }

    [Fact]
    public void CompletionAndMan_WriteStaticArtifacts()
    {
        CliResult bash = Run("completion", "bash");
        Assert.Equal(ExitCodes.Ok, bash.Exit);
        Assert.Equal("", bash.StdErr);
        Assert.Equal(CompletionScripts.For("bash"), bash.StdOut);
        Assert.DoesNotContain("\r", bash.StdOut);
        Assert.Equal(CompletionScripts.For("zsh"), Run("completion", "zsh").StdOut);
        Assert.Equal(CompletionScripts.For("pwsh"), Run("completion", "pwsh").StdOut);

        CliResult man = Run("man");
        Assert.Equal(ExitCodes.Ok, man.Exit);
        Assert.Equal(ManPage.Text, man.StdOut);
        Assert.Contains(".SH USAGE", man.StdOut);
        Assert.DoesNotContain("\r", man.StdOut);
    }

    [Fact]
    public void ArtifactQuietFlags_DoNotChangeBytes()
    {
        string bash = Run("completion", "bash").StdOut;
        Assert.Equal(bash, Run("-q", "completion", "bash").StdOut);
        Assert.Equal(bash, Run("completion", "-q", "bash").StdOut);
        Assert.Equal(bash, Run("completion", "bash", "-v").StdOut);
        Assert.Equal(bash, Run("--no-color", "completion", "bash").StdOut);
        Assert.Equal(bash, Run("-q", "-v", "--no-color", "completion", "bash").StdOut);

        string man = Run("man").StdOut;
        Assert.Equal(man, Run("man", "-q").StdOut);
        Assert.Equal(man, Run("-v", "man").StdOut);
        Assert.Equal(man, Run("man", "--no-color").StdOut);
    }

    [Theory]
    [InlineData("--json", "man")]
    [InlineData("man", "--json")]
    [InlineData("--json", "completion", "bash")]
    [InlineData("completion", "--json", "bash")]
    [InlineData("completion", "bash", "--json")]
    public void ArtifactJson_RejectedWithEmptyStdout(params string[] args)
    {
        CliResult r = Run(args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("json", r.StdErr, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("--histogram", "man")]
    [InlineData("man", "--histogram")]
    [InlineData("--text-metrics", "man")]
    [InlineData("man", "--text-metrics")]
    [InlineData("--text-metrics", "completion", "bash")]
    [InlineData("completion", "bash", "--text-metrics")]
    [InlineData("--extensions", "cs", "completion", "bash")]
    [InlineData("completion", "--extensions", "cs", "bash")]
    [InlineData("-e", "cs", "man")]
    [InlineData("man", "-e", "cs")]
    [InlineData("--longer-than", "10", "completion", "bash")]
    [InlineData("completion", "bash", "--longer-than", "10")]
    [InlineData("completion", "--longer-than", "1", "zsh")]
    public void ArtifactScanFlags_RejectedBeforeAndAfter(params string[] args)
    {
        CliResult r = Run(args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.False(string.IsNullOrWhiteSpace(r.StdErr));
    }

    [Theory]
    [InlineData("completion")]
    [InlineData("completion", "fish")]
    [InlineData("completion", "powershell")]
    [InlineData("completion", "BASH")]
    [InlineData("completion", "bash", "extra")]
    [InlineData("man", "extra")]
    public void ArtifactUsage_Exit2EmptyStdout(params string[] args)
    {
        CliResult r = Run(args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    [Fact]
    public void HelpAndVersion_ShortCircuitArtifacts()
    {
        CliResult help = Run("completion", "--help");
        Assert.Equal(ExitCodes.Ok, help.Exit);
        Assert.Contains("示例:", help.StdOut);
        Assert.Contains("linex completion bash", help.StdOut);
        Assert.DoesNotContain("_linex_complete", help.StdOut);

        CliResult version = Run("man", "-V");
        Assert.Equal(ExitCodes.Ok, version.Exit);
        Assert.Equal("linex 0.5.0\n", version.StdOut);

        CliResult rootVersion = Run("--version", "completion", "bash");
        Assert.Equal(ExitCodes.Ok, rootVersion.Exit);
        Assert.Equal("linex 0.5.0\n", rootVersion.StdOut);
    }

    [Fact]
    public void SameNamePaths_StayScans()
    {
        using var tmp = new TempDir();
        tmp.Write("man", "hello\n");
        tmp.Write("completion", "abc\n");
        tmp.Write("note.txt", "hi\n");

        CliResult page = RunInCwd(tmp.Root, "man");
        Assert.Equal(ExitCodes.Ok, page.Exit);
        Assert.Contains(".SH USAGE", page.StdOut);

        CliResult dotted = RunInCwd(tmp.Root, "./man");
        Assert.Equal(ExitCodes.Ok, dotted.Exit);
        Assert.Contains("lines      1", dotted.StdOut);
        Assert.DoesNotContain(".SH USAGE", dotted.StdOut);

        CliResult dashed = RunInCwd(tmp.Root, "--", "man");
        Assert.Equal(ExitCodes.Ok, dashed.Exit);
        Assert.Contains("lines      1", dashed.StdOut);

        CliResult dotCompletion = RunInCwd(tmp.Root, "./completion");
        Assert.Contains("lines      1", dotCompletion.StdOut);
        Assert.DoesNotContain("_linex_complete", dotCompletion.StdOut);

        CliResult dashCompletion = RunInCwd(tmp.Root, "--", "completion");
        Assert.Contains("lines      1", dashCompletion.StdOut);

        CliResult extensionValue = RunInCwd(tmp.Root, "-e", "man", "note.txt");
        Assert.Equal(ExitCodes.Ok, extensionValue.Exit);
        Assert.Contains("lines      1", extensionValue.StdOut);
        Assert.DoesNotContain(".SH USAGE", extensionValue.StdOut);

        CliResult glued = RunInCwd(tmp.Root, "--extensions=completion", "note.txt");
        Assert.Equal(ExitCodes.Ok, glued.Exit);
        Assert.Contains("lines      1", glued.StdOut);

        CliResult longerValue = Run("--longer-than", "man");
        Assert.Equal(ExitCodes.Usage, longerValue.Exit);
        Assert.DoesNotContain(".SH USAGE", longerValue.StdOut);

        CliResult histogramFile = RunInCwd(tmp.Root, "--histogram", "./man");
        Assert.Equal(ExitCodes.Ok, histogramFile.Exit);
        Assert.Contains("0-40", histogramFile.StdOut);
    }

    [Fact]
    public async Task ArtifactProcess_Utf8LfNoBom_AndDeterministic()
    {
        byte[] first = await RunProcessBytes("completion", "bash");
        byte[] second = await RunProcessBytes("completion", "bash");
        Assert.Equal(first, second);
        AssertNoBomAndNoCr(first);
        string text = new UTF8Encoding(false, true).GetString(first);
        Assert.Equal(CompletionScripts.For("bash"), text);

        byte[] man = await RunProcessBytes("man");
        Assert.Equal(man, await RunProcessBytes("man"));
        AssertNoBomAndNoCr(man);
        string page = new UTF8Encoding(false, true).GetString(man);
        Assert.Equal(ManPage.Text, page);
        Assert.Contains("统计", page);
    }

    [Fact]
    public async Task ArtifactProcess_OpenStdin_CompletesImmediately()
    {
        foreach (string[] args in new[] { new[] { "completion", "pwsh" }, new[] { "man" } })
        {
            var start = new ProcessStartInfo(LinexExe())
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string arg in args)
            {
                start.ArgumentList.Add(arg);
            }

            using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 linex");
            Task<byte[]> stdout = ReadBytesAsync(process.StandardOutput.BaseStream);
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail($"stdin 保持打开时工件命令没有结束：{string.Join(' ', args)}");
            }

            Assert.Equal(ExitCodes.Ok, process.ExitCode);
            Assert.NotEmpty(await stdout);
            Assert.Equal("", await stderr);
            process.StandardInput.Dispose();
        }
    }

    private static async Task<byte[]> RunProcessBytes(params string[] args)
    {
        var start = new ProcessStartInfo(LinexExe())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 linex");
        process.StandardInput.Close();
        Task<byte[]> stdout = ReadBytesAsync(process.StandardOutput.BaseStream);
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await process.WaitForExitAsync(timeout.Token);
        Assert.Equal(ExitCodes.Ok, process.ExitCode);
        Assert.Equal("", await stderr);
        return await stdout;
    }

    private static async Task<byte[]> ReadBytesAsync(Stream stream)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    private static void AssertNoBomAndNoCr(byte[] bytes)
    {
        Assert.NotEmpty(bytes);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.DoesNotContain((byte)0x0D, bytes);
        Assert.Equal((byte)'\n', bytes[^1]);
    }
}
