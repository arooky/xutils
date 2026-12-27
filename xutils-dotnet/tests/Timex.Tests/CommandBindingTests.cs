namespace Timex.Tests;

public partial class CliTests
{
    [Theory]
    [InlineData("git", "--version")]
    [InlineData("git", "--help")]
    [InlineData("git", "--runs", "5")]
    [InlineData("timex", "--version")]
    [InlineData("--runs", "1", "timex")]
    public void MissingSeparator_DoesNotTreatChildOptionsAsTimingActions(params string[] args)
    {
        var result = Run(["--json", .. args]);
        Assert.Equal(2, result.Exit);
        Assert.Empty(result.StdErr);
        var error = Envelope(result.StdOut).GetProperty("error");
        Assert.Equal("usage_error", error.GetProperty("code").GetString());
        Assert.Contains(" -- ", error.GetProperty("message").GetString());
    }

    [Fact]
    public void ResponseFile_CanSetOptionsButCannotSupplyTheCommand()
    {
        using WorkDir work = WorkDir.Create();
        string file = Path.Combine(work.Root, "timex.rsp");
        File.WriteAllText(file, "--runs 2");
        var result = Run(["--json", "@" + file, "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(0, result.Exit);
        Assert.Equal(2, Envelope(result.StdOut).GetProperty("result").GetProperty("runs").GetInt32());

        File.WriteAllText(file, "--runs 2 git --version");
        result = Run("--json", "@" + file);
        Assert.Equal(2, result.Exit);
        Assert.Equal("usage_error", Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
    }
}
