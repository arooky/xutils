using System.Text.Json;

namespace Pathx.Tests;

/// <summary>0.8.1 的已复现兼容缺陷与用户批准的 cmd 拒绝边界。</summary>
public class PathV801Tests
{
    [Theory]
    [InlineData("a\tb", true, "a`\tb")]
    [InlineData("x\u00a0y", false, "'x\u00a0y'")]
    [InlineData("a\u2019b", false, "'a\u2019\u2019b'")]
    [InlineData("a\u2018b", false, "'a\u2018\u2018b'")]
    [InlineData("a\u201cb", true, "a`\u201cb")]
    [InlineData("a\u201db", true, "a`\u201db")]
    public void PowerShell_PreservesParserSpecialCharacters(string input, bool raw, string expected)
        => Assert.Equal(expected, PathQuote.Quote(input, PathQuote.PowerShell, raw).Quoted);

    [Theory]
    [InlineData("%PX_TOKEN%")]
    [InlineData("!PX_BANG!")]
    [InlineData("a\"b")]
    [InlineData("a\0b")]
    public void Cmd_RejectsApprovedUnsupportedInputs(string input)
    {
        PathxException error = Assert.Throws<PathxException>(() => PathQuote.Quote(input, PathQuote.Cmd, false));
        Assert.Equal("unquotable", error.Code);
        Assert.Equal(3, error.ExitCode);
        CliResult human = CliRunner.Run(null, "quote", input, "--shell", "cmd");
        Assert.Equal(3, human.Exit);
        Assert.Empty(human.StdOut);
        Assert.NotEmpty(human.StdErr);
        CliResult machine = CliRunner.Run(null, "quote", input, "--shell", "cmd", "--json");
        Assert.Equal(3, machine.Exit);
        Assert.Empty(machine.StdErr);
        using JsonDocument doc = JsonDocument.Parse(machine.StdOut);
        Assert.Equal("unquotable", doc.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("result").ValueKind);
    }

    [Fact]
    public void Cmd_QuotedTrailingBackslash_PreservesNativeArgv()
        => Assert.Equal("\"a b\\\\\"", PathQuote.Quote("a b\\", PathQuote.Cmd, false).Quoted);

    [Fact]
    public void Posix_BackslashAtDirectoryEnd_IsLiteral()
    {
        if (OperatingSystem.IsWindows()) return; // Windows 文件名不允许反斜杠，Linux 实际执行本回归。
        using var tree = new TempTree();
        string child = tree.NewFile("目录\\/child.txt");
        Assert.Equal(child, PathPhysical.Resolve(child, false).Resolved);
        Assert.True(PathPhysical.SamePhysical(child, child).Same);
    }
    [Theory]
    [InlineData("--as")]
    [InlineData("--as=unix")]
    public void DoubleDashLiteral_IsNotAnExplicitGlobalOption(string input)
    {
        CliResult result = CliRunner.Run(null, "quote", "--shell", "bash", "--", input);
        Assert.Equal(0, result.Exit);
        Assert.Equal(input + "\n", result.StdOut);
        Assert.Empty(result.StdErr);
        CliResult invalid = CliRunner.Run(null, "quote", "x", "--shell", "bash", "--as", "unix");
        Assert.Equal(2, invalid.Exit);
        Assert.Empty(invalid.StdOut);
    }
    [Fact]
    public void BashRaw_PreservesUnicodeScalar()
        => Assert.Equal("\\😀", PathQuote.Quote("😀", PathQuote.Bash, true).Quoted);
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PhysicalNul_IsInvalidPathBeforeFilesystemAccess(bool logical)
    {
        PathxException error = Assert.Throws<PathxException>(() => PathPhysical.Resolve("a\0b", logical));
        Assert.Equal(3, error.ExitCode);
        Assert.Equal("invalid_path", error.Code);
        Assert.Equal("invalid_path", Assert.Throws<PathxException>(() => PathPhysical.SamePhysical("a\0b", ".")).Code);
        CliResult batch = CliRunner.Run("a\0b\n.\n", "resolve", "-", "--json");
        Assert.Equal(3, batch.Exit);
        Assert.Contains("path contains NUL", batch.StdErr);
        using JsonDocument value = JsonDocument.Parse(batch.StdOut);
        Assert.Equal(".", value.RootElement.GetProperty("input").GetString());
    }
}
