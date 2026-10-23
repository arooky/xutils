using Pathx;

namespace Pathx.Tests;

/// <summary>
/// change-extension 的命令级测试（设计文档 §2.10，v0.8）。
/// --help 每条示例都有对应测试；人类轨与 --json 同源；批处理失败继续。
/// </summary>
public class ChangeExtensionCliTests
{
    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    private const string Version = JsonOut.ToolVersion;

    private static string OkEnvelope(string resultJson)
        => $$$"""{"tool":"pathx","version":"{{{Version}}}","command":"change-extension","ok":true,"result":{{{resultJson}}},"error":null}""" + "\n";

    private static string ErrEnvelope(string code, string message)
        => $$$"""{"tool":"pathx","version":"{{{Version}}}","command":"change-extension","ok":false,"result":null,"error":{"code":"{{{code}}}","message":"{{{message}}}"}}""" + "\n";

    [Fact]
    public void Example1_ReplaceLastExtension()
    {
        CliResult r = Run(null, "change-extension", "a.tar.gz", "--to", "txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("a.tar.txt\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void Example1_Json()
    {
        CliResult r = Run(null, "change-extension", "a.tar.gz", "--to", "txt", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(OkEnvelope("""{"input":"a.tar.gz","path":"a.tar.txt"}"""), r.StdOut);
    }

    [Fact]
    public void Example2_HiddenFileAddsExtension()
    {
        CliResult r = Run(null, "change-extension", ".gitignore", "--to", "bak");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(".gitignore.bak\n", r.StdOut);
    }

    [Fact]
    public void Example2_Json()
    {
        CliResult r = Run(null, "change-extension", ".gitignore", "--to", "bak", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(OkEnvelope("""{"input":".gitignore","path":".gitignore.bak"}"""), r.StdOut);
    }

    /// <summary>示例 3：真实 argv 的空 --to，删除扩展名，不把空值当成缺失。</summary>
    [Fact]
    public void Example3_EmptyToDeletesExtension()
    {
        CliResult r = Run(null, "change-extension", "a.txt", "--to", "");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("a\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void Example3_Json()
    {
        CliResult r = Run(null, "change-extension", "a.txt", "--to", "", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(OkEnvelope("""{"input":"a.txt","path":"a"}"""), r.StdOut);
    }

    [Fact]
    public void Example4_StdinBatch()
    {
        CliResult r = Run("src/a.tar.gz\nMakefile\n", "change-extension", "-", "--to", "txt");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("src/a.tar.txt\nMakefile.txt\n", r.StdOut);
    }

    [Fact]
    public void Example4_Jsonl()
    {
        CliResult r = Run("src/a.tar.gz\nMakefile\n", "change-extension", "-", "--to", "txt", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            """{"input":"src/a.tar.gz","path":"src/a.tar.txt"}""" + "\n" +
            """{"input":"Makefile","path":"Makefile.txt"}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void Help_ContainsEveryExample()
    {
        CliResult r = Run(null, "change-extension", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("pathx change-extension a.tar.gz --to txt", r.StdOut);
        Assert.Contains("pathx change-extension .gitignore --to bak", r.StdOut);
        Assert.Contains("pathx change-extension a.txt --to \"\"", r.StdOut);
        Assert.Contains("pathx change-extension - --to txt", r.StdOut);
        Assert.Contains("change-extension 替换或删除扩展名成功", r.StdOut);
        Assert.Contains("非法扩展名", r.StdOut);
    }

    [Fact]
    public void MissingTo_IsUsageError()
    {
        CliResult r = Run(null, "change-extension", "a.txt");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.NotEqual("", r.StdErr);
    }

    [Theory]
    [InlineData(".txt")]
    [InlineData("tar.gz")]
    [InlineData("a/b")]
    [InlineData(@"a\b")]
    public void IllegalTo_IsInvalidExtension(string extension)
    {
        CliResult human = Run(null, "change-extension", "a.txt", "--to", extension);
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.Contains("invalid extension:", human.StdErr);

        CliResult json = Run(null, "change-extension", "a.txt", "--to", extension, "--json");
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        Assert.Contains("\"code\":\"invalid_extension\"", json.StdOut);
        Assert.Contains("\"ok\":false", json.StdOut);
        Assert.Equal("", json.StdErr);
    }

    [Fact]
    public void EmptyPath_IsInvalidPath()
    {
        CliResult r = Run(null, "change-extension", "", "--to", "txt", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(ErrEnvelope("invalid_path", "path is empty"), r.StdOut);
    }

    [Fact]
    public void StdinEmptyRecord_Continues()
    {
        CliResult r = Run("a.tar.gz\n\nb.txt\n", "change-extension", "-", "--to", "md");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("a.tar.md\nb.md\n", r.StdOut);
        Assert.Contains(": path is empty", r.StdErr);
    }

    [Fact]
    public void Read0_AndZero_AndJsonCombinations()
    {
        CliResult read0 = Run("a.tar.gz\0b.txt\0", "change-extension", "-", "--read0", "--to", "md");
        Assert.Equal(ExitCodes.Ok, read0.Exit);
        Assert.Equal("a.tar.md\nb.md\n", read0.StdOut);

        CliResult zero = Run(null, "change-extension", "a.txt", "--to", "md", "-0");
        Assert.Equal(ExitCodes.Ok, zero.Exit);
        Assert.Equal("a.md\0", zero.StdOut);

        CliResult read0Zero = Run("a.txt\0b.tar.gz\0", "change-extension", "-", "--read0", "-0", "--to", "md");
        Assert.Equal(ExitCodes.Ok, read0Zero.Exit);
        Assert.Equal("a.md\0b.tar.md\0", read0Zero.StdOut);

        CliResult read0Json = Run("a.txt\0", "change-extension", "-", "--read0", "--json", "--to", "md");
        Assert.Equal(ExitCodes.Ok, read0Json.Exit);
        Assert.Equal("""{"input":"a.txt","path":"a.md"}""" + "\n", read0Json.StdOut);

        CliResult mutex = Run(null, "change-extension", "a.txt", "--to", "md", "--json", "-0");
        Assert.Equal(ExitCodes.Usage, mutex.Exit);
        Assert.Equal("", mutex.StdOut);
        Assert.Contains("互斥", mutex.StdErr);

        CliResult read0Bare = Run(null, "change-extension", "a.txt", "--to", "md", "--read0");
        Assert.Equal(ExitCodes.Usage, read0Bare.Exit);
        Assert.Contains("--read0", read0Bare.StdErr);
    }

    [Fact]
    public void Read0_EmptyRecord_Continues()
    {
        CliResult r = Run("a.txt\0\0b.tar.gz\0", "change-extension", "-", "--read0", "--to", "md");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("a.md\nb.tar.md\n", r.StdOut);
        Assert.Contains(": path is empty", r.StdErr);
    }

    [Fact]
    public void IllegalTo_OnStdin_FailsOnce()
    {
        CliResult r = Run("a.txt\nb.txt\n", "change-extension", "-", "--to", "a.b", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(ErrEnvelope("invalid_extension", "invalid extension: 'a.b'"), r.StdOut);
        Assert.DoesNotContain("\n{", r.StdOut.TrimEnd('\n'));
    }

    [Fact]
    public void AsUnix_BackslashLiteral_AndDotPrefixNotCollapsed()
    {
        CliResult slash = Run(null, "change-extension", "--as", "unix", @"a\b.txt", "--to", "md");
        Assert.Equal(ExitCodes.Ok, slash.Exit);
        Assert.Equal("a\\b.md\n", slash.StdOut);

        CliResult dots = Run(null, "change-extension", "./../a.tar.gz", "--to", "txt");
        Assert.Equal(ExitCodes.Ok, dots.Exit);
        Assert.Equal("./../a.tar.txt\n", dots.StdOut);

        CliResult repeated = Run(null, "change-extension", "--as", "windows", "a//b.txt", "--to", "md");
        Assert.Equal(ExitCodes.Ok, repeated.Exit);
        Assert.Equal("a\\\\b.md\n", repeated.StdOut);
    }

    [Fact]
    public void Roots_Unc_DriveRelative_DoNotTouchFilesystem()
    {
        CliResult root = Run(null, "change-extension", "/", "--to", "txt", "--as", "unix");
        Assert.Equal(ExitCodes.Ok, root.Exit);
        Assert.Equal("/\n", root.StdOut);

        CliResult drive = Run(null, "change-extension", "--as", "windows", "C:foo.txt", "--to", "md");
        Assert.Equal(ExitCodes.Ok, drive.Exit);
        Assert.Equal("C:\\foo.md\n", drive.StdOut);

        CliResult unc = Run(null, "change-extension", "--as", "windows", @"\\server\share\a.tar.gz", "--to", "txt");
        Assert.Equal(ExitCodes.Ok, unc.Exit);
        Assert.Equal("\\\\server\\share\\a.tar.txt\n", unc.StdOut);

        CliResult missing = Run(null, "change-extension", "no-such-dir/no-such.tar.gz", "--to", "txt");
        Assert.Equal(ExitCodes.Ok, missing.Exit);
        Assert.Equal("no-such-dir/no-such.tar.txt\n", missing.StdOut);
    }

    [Fact]
    public void TrailingDot_IsNotStripped()
    {
        CliResult add = Run(null, "change-extension", "a.", "--to", "txt");
        Assert.Equal("a..txt\n", add.StdOut);
        CliResult delete = Run(null, "change-extension", "a.", "--to", "");
        Assert.Equal("a.\n", delete.StdOut);
    }

    [Fact]
    public void RootHelp_ListsChangeExtension()
    {
        CliResult r = Run(null);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("change-extension", r.StdErr);
    }
}
