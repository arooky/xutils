using Runx;
namespace Runx.Tests;

public class DocumentationTests
{
    private static (int Exit, string Out, string Err) Run(params string[] args)
    {
        lock (CliTests.Gate)
        {
            var oldOut = Console.Out; var oldErr = Console.Error;
            using var output = new StringWriter(); using var error = new StringWriter();
            try
            {
                Console.SetOut(output); Console.SetError(error);
                return (Program.Run(args), output.ToString(), error.ToString());
            }
            finally { Console.SetOut(oldOut); Console.SetError(oldErr); }
        }
    }

    [Theory]
    [InlineData("bash", "complete -F _runx_complete runx")]
    [InlineData("zsh", "compdef _runx_complete runx")]
    [InlineData("pwsh", "Register-ArgumentCompleter -Native")]
    public void Completion_IsStandalone(string shell, string marker)
    {
        var result = Run("--completion", shell);
        Assert.Contains("--context", result.Out);
        Assert.Contains("compare", result.Out); Assert.Contains("--text-diff", result.Out);
        Assert.Contains("--byte-diff", result.Out);
        Assert.Contains("--drift-report", result.Out);
        Assert.Contains("--which-before", result.Out);
        Assert.Contains("--which-after", result.Out);
        Assert.Equal(0, result.Exit); Assert.Contains(marker, result.Out); Assert.Empty(result.Err);
    }

    [Fact]
    public void Man_FieldsAndErrorsHaveBreakableSeparators()
    {
        var result = Run("--man");
        Assert.Equal(0, result.Exit);
        Assert.Empty(result.Err);
        Assert.Contains("compare BEFORE AFTER", result.Out); Assert.Contains("--text-diff", result.Out);
        Assert.Contains("--byte-diff", result.Out);
        Assert.Contains("--drift-report", result.Out);
        Assert.Contains("--which-before", result.Out);
        Assert.Contains("--which-after", result.Out);
        Assert.Contains("stdout_bytes、 stderr_bytes、 out_dir", result.Out);
        Assert.Contains("record_dir、 stream、 total_bytes", result.Out);
        Assert.Contains("invalid_tail_bytes、 invalid_stream、 invalid_range", result.Out);
        Assert.Contains("record_not_found、 permission_denied、 output_io", result.Out);
    }

    [Theory]
    [InlineData("--man", "--dry-run")]
    [InlineData("--man", "--json")]
    [InlineData("--man", "--")]
    [InlineData("--man", "show", "not-read")]
    [InlineData("--man=false")]
    [InlineData("--completion", "bash", "--man")]
    [InlineData("runx", "--dry-run", "--", "not-executed")]
    public void InvalidComposition_DoesNotRun(params string[] args)
    {
        var result = Run(args); Assert.Equal(2, result.Exit); Assert.Empty(result.Out);
    }

    [Theory]
    [InlineData("compare")]
    [InlineData("show")]
    [InlineData("output")]
    public void SubcommandHelp_IsTaskSpecific(string command)
    {
        var result = Run(command, "-h"); Assert.Equal(0, result.Exit);
        Assert.Contains("runx " + command, result.Out); Assert.Contains("示例", result.Out);
        Assert.DoesNotContain("--env", result.Out);
        if (command == "compare")
        {
            Assert.Contains("默认分别给出首差字节偏移", result.Out);
            Assert.Contains("未采集的上下文", result.Out);
            Assert.Contains("不重跑", result.Out);
        }
    }

    [Fact]
    public void CyclicResponse_IsUsage()
    {
        string path = Path.Combine(Path.GetTempPath(), "runx-response-" + Guid.NewGuid() + ".rsp");
        try
        {
            File.WriteAllText(path, "@\"" + path + "\"");
            var result = Run("@" + path); Assert.Equal(2, result.Exit); Assert.Contains("循环", result.Err);
        }
        finally { File.Delete(path); }
    }
    [Theory]
    [InlineData("--raw --unknown")]
    [InlineData("--raw --limit")]
    public void RawResponseParseError_KeepsStdoutEmpty(string response)
    {
        string path = Path.Combine(Path.GetTempPath(), "runx-raw-" + Guid.NewGuid() + ".rsp");
        try
        {
            File.WriteAllText(path, response);
            var result = Run("output", "absent", "--json", "@" + path);
            Assert.Equal(2, result.Exit); Assert.Empty(result.Out); Assert.NotEmpty(result.Err);
        }
        finally { File.Delete(path); }
    }}
