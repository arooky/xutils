using System.Text;
using System.Text.Json;
using Diffline;

namespace Diffline.Tests;

/// <summary>
/// 命令级测试（conventions §6：覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// Console 重定向为进程级共享状态，全部用例经全局锁串行执行。
/// </summary>
public class CliTests
{
    private static readonly Lock Gate = new();

    private sealed record CliResult(int Exit, string StdOut, string StdErr);

    private static CliResult Run(params string[] args) => RunCore(null, args);

    private static CliResult RunInCwd(string cwd, params string[] args) => RunCore(cwd, args);

    private static CliResult RunCore(string? cwd, string[] args)
    {
        lock (Gate)
        {
            string? oldCwd = cwd is null ? null : Environment.CurrentDirectory;
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
                if (cwd is not null) Environment.CurrentDirectory = cwd;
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
                if (oldCwd is not null) Environment.CurrentDirectory = oldCwd;
            }
        }
    }

    private static JsonElement Envelope(string stdout)
    {
        using JsonDocument doc = JsonDocument.Parse(stdout);
        return doc.RootElement.Clone();
    }

    private sealed class TempDir : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("diffline-test-").FullName;

        public string Write(string relative, string content, bool crlf = false)
        {
            string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            string? parent = Path.GetDirectoryName(path);
            if (parent is not null) Directory.CreateDirectory(parent);
            string text = crlf ? content.Replace("\n", "\r\n") : content;
            File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return path;
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Theory]
    [InlineData("-V")]
    [InlineData("--version")]
    public void Version_PrintsToolAndSemver(string flag)
    {
        CliResult r = Run(flag);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("diffline 0.4.0\n", r.StdOut);
    }

    [Theory]
    [InlineData("diffline samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp")]
    [InlineData("diffline --json samples/fixtures/tree/src/main.cpp samples/fixtures/tree/docs/README.md")]
    [InlineData("diffline --ignore-space samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp")]
    [InlineData("diffline --ignore-case samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp")]
    [InlineData("diffline --collapse-space samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp")]
    public void Help_ContainsExamples(string expectedExample)
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("diffline", r.StdOut);
        Assert.Contains("示例:", r.StdOut);
        Assert.Contains(expectedExample, r.StdOut);
    }

    [Fact]
    public void Help_ContainsExitCodeTable()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("退出码:", r.StdOut);
        Assert.Contains("0    两文件相同", r.StdOut);
        Assert.Contains("1    两文件有差异", r.StdOut);
        Assert.Contains("2    用法错误", r.StdOut);
        Assert.Contains("4    资源不存在", r.StdOut);
    }

    /// <summary>示例即契约：diffline samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp</summary>
    [Fact]
    public void Example_SameMainCpp_IsIdentical()
    {
        using var tmp = new TempDir();
        string relative = Path.Combine("samples", "fixtures", "tree", "src", "main.cpp");
        tmp.Write(relative.Replace('\\', '/'), "int main() { return 0; }\n");
        string arg = relative.Replace('\\', '/');
        CliResult r = RunInCwd(tmp.Root, arg, arg);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("identical  true", r.StdOut);
        Assert.Contains("added      0", r.StdOut);
        Assert.Contains("deleted    0", r.StdOut);
        Assert.Contains("changed    0", r.StdOut);
        Assert.DoesNotContain("first", r.StdOut);
    }

    /// <summary>示例即契约：diffline --json samples/fixtures/tree/src/main.cpp samples/fixtures/tree/docs/README.md</summary>
    [Fact]
    public void Example_MainCppVsReadme_JsonDiffers()
    {
        using var tmp = new TempDir();
        tmp.Write("samples/fixtures/tree/src/main.cpp", "int main() { return 0; }\n");
        tmp.Write("samples/fixtures/tree/docs/README.md", "# 文档根（夹具占位）\n");
        string left = Path.Combine("samples", "fixtures", "tree", "src", "main.cpp").Replace('\\', '/');
        string right = Path.Combine("samples", "fixtures", "tree", "docs", "README.md").Replace('\\', '/');
        CliResult r = RunInCwd(tmp.Root, "--json", left, right);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("diffline", env.GetProperty("tool").GetString());
        Assert.Equal("0.4.0", env.GetProperty("version").GetString());
        Assert.Equal("diffline", env.GetProperty("command").GetString());
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("different", env.GetProperty("error").GetProperty("code").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.False(result.GetProperty("identical").GetBoolean());
        Assert.Equal(0, result.GetProperty("added").GetInt32());
        Assert.Equal(0, result.GetProperty("deleted").GetInt32());
        Assert.Equal(1, result.GetProperty("changed").GetInt32());
        Assert.Equal(1, result.GetProperty("first_line").GetInt32());
        Assert.False(result.TryGetProperty("ignore_space", out _));
    }

    /// <summary>示例即契约：diffline --ignore-space samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp</summary>
    [Fact]
    public void Example_IgnoreSpace_SameMainCpp_IsIdentical()
    {
        using var tmp = new TempDir();
        string relative = Path.Combine("samples", "fixtures", "tree", "src", "main.cpp");
        tmp.Write(relative.Replace('\\', '/'), "int main() { return 0; }\n");
        string arg = relative.Replace('\\', '/');
        CliResult r = RunInCwd(tmp.Root, "--ignore-space", arg, arg);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("identical  true", r.StdOut);
    }

    [Fact]
    public void IgnoreSpace_TrimEnds_MakesIdentical()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "  foo\t\nbar  \n");
        string right = tmp.Write("right.txt", "foo\nbar\n");
        CliResult without = Run("-q", left, right);
        Assert.Equal(ExitCodes.ResultNo, without.Exit);
        Assert.Equal("0 0 1 1\n", without.StdOut);

        CliResult with = Run("--ignore-space", "-q", left, right);
        Assert.Equal(ExitCodes.Ok, with.Exit);
        Assert.Equal("0 0 0 0\n", with.StdOut);
    }

    [Fact]
    public void IgnoreSpace_Json_Identical_HasNoIgnoreSpaceField()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "  x\n");
        string right = tmp.Write("right.txt", "x\n");
        CliResult r = Run("--json", "--ignore-space", left, right);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("0.4.0", env.GetProperty("version").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        JsonElement result = env.GetProperty("result");
        Assert.True(result.GetProperty("identical").GetBoolean());
        Assert.False(result.TryGetProperty("ignore_space", out _));
    }

    [Fact]
    public void IgnoreSpace_DoesNotFoldInternalWhitespace()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "foo  bar\n");
        string right = tmp.Write("right.txt", "foo bar\n");
        CliResult r = Run("--ignore-space", "-q", left, right);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("0 0 1 1\n", r.StdOut);
    }

    [Fact]
    public void IgnoreSpace_StillCaseSensitive()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", " Foo \n");
        string right = tmp.Write("right.txt", " foo \n");
        CliResult r = Run("--ignore-space", "-q", left, right);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("0 0 1 1\n", r.StdOut);
    }

    /// <summary>示例即契约：diffline --ignore-case samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp</summary>
    [Fact]
    public void Example_IgnoreCase_SameMainCpp_IsIdentical()
    {
        using var tmp = new TempDir();
        string relative = Path.Combine("samples", "fixtures", "tree", "src", "main.cpp");
        tmp.Write(relative.Replace('\\', '/'), "int main() { return 0; }\n");
        string arg = relative.Replace('\\', '/');
        CliResult r = RunInCwd(tmp.Root, "--ignore-case", arg, arg);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("identical  true", r.StdOut);
    }

    [Fact]
    public void IgnoreCase_MakesIdentical()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "Hello\n");
        string right = tmp.Write("right.txt", "hello\n");
        CliResult without = Run("-q", left, right);
        Assert.Equal(ExitCodes.ResultNo, without.Exit);
        Assert.Equal("0 0 1 1\n", without.StdOut);

        CliResult with = Run("--ignore-case", "-q", left, right);
        Assert.Equal(ExitCodes.Ok, with.Exit);
        Assert.Equal("0 0 0 0\n", with.StdOut);
    }

    [Fact]
    public void IgnoreCase_Json_Identical_HasNoIgnoreCaseField()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "Hello\n");
        string right = tmp.Write("right.txt", "hello\n");
        CliResult r = Run("--json", "--ignore-case", left, right);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("0.4.0", env.GetProperty("version").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        JsonElement result = env.GetProperty("result");
        Assert.True(result.GetProperty("identical").GetBoolean());
        Assert.False(result.TryGetProperty("ignore_case", out _));
        Assert.False(result.TryGetProperty("ignore_space", out _));
    }

    [Fact]
    public void IgnoreSpaceThenIgnoreCase_MakesIdentical()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", " Foo \n");
        string right = tmp.Write("right.txt", " foo \n");
        CliResult spaceOnly = Run("--ignore-space", "-q", left, right);
        Assert.Equal(ExitCodes.ResultNo, spaceOnly.Exit);
        Assert.Equal("0 0 1 1\n", spaceOnly.StdOut);

        CliResult both = Run("--ignore-space", "--ignore-case", "-q", left, right);
        Assert.Equal(ExitCodes.Ok, both.Exit);
        Assert.Equal("0 0 0 0\n", both.StdOut);
    }

    /// <summary>示例即契约：diffline --collapse-space samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp</summary>
    [Fact]
    public void Example_CollapseSpace_SameMainCpp_IsIdentical()
    {
        using var tmp = new TempDir();
        string relative = Path.Combine("samples", "fixtures", "tree", "src", "main.cpp");
        tmp.Write(relative.Replace('\\', '/'), "int main() { return 0; }\n");
        string arg = relative.Replace('\\', '/');
        CliResult r = RunInCwd(tmp.Root, "--collapse-space", arg, arg);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("identical  true", r.StdOut);
    }

    [Fact]
    public void CollapseSpace_FoldsInternalWhitespace()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "foo  bar\n");
        string right = tmp.Write("right.txt", "foo bar\n");
        CliResult without = Run("-q", left, right);
        Assert.Equal(ExitCodes.ResultNo, without.Exit);
        Assert.Equal("0 0 1 1\n", without.StdOut);

        CliResult with = Run("--collapse-space", "-q", left, right);
        Assert.Equal(ExitCodes.Ok, with.Exit);
        Assert.Equal("0 0 0 0\n", with.StdOut);
    }

    [Fact]
    public void CollapseSpace_FoldsTabs()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "foo\t\tbar\n");
        string right = tmp.Write("right.txt", "foo bar\n");
        CliResult r = Run("--collapse-space", "-q", left, right);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("0 0 0 0\n", r.StdOut);
    }

    [Fact]
    public void CollapseSpace_DoesNotTrim()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", " foo\n");
        string right = tmp.Write("right.txt", "foo\n");
        CliResult r = Run("--collapse-space", "-q", left, right);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("0 0 1 1\n", r.StdOut);
    }

    [Fact]
    public void CollapseSpace_Json_Identical_HasNoCollapseSpaceField()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "foo  bar\n");
        string right = tmp.Write("right.txt", "foo bar\n");
        CliResult r = Run("--json", "--collapse-space", left, right);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("0.4.0", env.GetProperty("version").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        JsonElement result = env.GetProperty("result");
        Assert.True(result.GetProperty("identical").GetBoolean());
        Assert.False(result.TryGetProperty("collapse_space", out _));
        Assert.False(result.TryGetProperty("ignore_space", out _));
        Assert.False(result.TryGetProperty("ignore_case", out _));
    }

    [Fact]
    public void IgnoreSpaceThenCollapseThenIgnoreCase_MakesIdentical()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", " Foo  Bar \n");
        string right = tmp.Write("right.txt", "foo bar\n");
        CliResult collapseOnly = Run("--collapse-space", "-q", left, right);
        Assert.Equal(ExitCodes.ResultNo, collapseOnly.Exit);

        CliResult all = Run("--ignore-space", "--collapse-space", "--ignore-case", "-q", left, right);
        Assert.Equal(ExitCodes.Ok, all.Exit);
        Assert.Equal("0 0 0 0\n", all.StdOut);
    }

    [Fact]
    public void Quiet_PrintsFourIntegers()
    {
        using var tmp = new TempDir();
        string a = tmp.Write("a.txt", "hi\n");
        string b = tmp.Write("b.txt", "there\n");
        CliResult r = Run("-q", a, b);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("0 0 1 1\n", r.StdOut);
    }

    [Fact]
    public void Quiet_Identical_FirstIsZero()
    {
        using var tmp = new TempDir();
        string a = tmp.Write("a.txt", "same\n");
        string b = tmp.Write("b.txt", "same\n");
        CliResult r = Run("-q", a, b);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("0 0 0 0\n", r.StdOut);
    }

    [Fact]
    public void JsonAndHuman_ShareCounts()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "aa\nbb\n");
        string right = tmp.Write("right.txt", "aa\nxx\n");
        CliResult human = Run("--no-color", left, right);
        Assert.Equal(ExitCodes.ResultNo, human.Exit);
        Assert.Contains("identical  false", human.StdOut);
        Assert.Contains("changed    1", human.StdOut);
        Assert.Contains("first      2", human.StdOut);

        CliResult json = Run("--json", left, right);
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.False(result.GetProperty("identical").GetBoolean());
        Assert.Equal(1, result.GetProperty("changed").GetInt32());
        Assert.Equal(2, result.GetProperty("first_line").GetInt32());
    }

    [Fact]
    public void CrlfVsLf_SameLines_AreIdentical()
    {
        using var tmp = new TempDir();
        string lf = tmp.Write("lf.txt", "a\nb\n");
        string crlf = tmp.Write("crlf.txt", "a\nb\n", crlf: true);
        CliResult r = Run("-q", lf, crlf);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("0 0 0 0\n", r.StdOut);
    }

    [Fact]
    public void WindowsSlash_Accepted()
    {
        using var tmp = new TempDir();
        tmp.Write("sub/note.txt", "x\n");
        string mixed = tmp.Root.Replace('\\', '/') + "/sub/note.txt";
        CliResult r = Run("-q", mixed, mixed);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("0 0 0 0\n", r.StdOut);
    }

    [Fact]
    public void InsertOneLine_IsOneAddHunk_NotWholeFile()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\nb\nc\n");
        string right = tmp.Write("right.txt", "x\na\nb\nc\n");
        CliResult r = Run("--json", left, right);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("added").GetInt32());
        Assert.Equal(0, result.GetProperty("changed").GetInt32());
        Assert.Equal(0, result.GetProperty("deleted").GetInt32());
    }

    [Fact]
    public void Verbose_ListsHunks()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\nb\n");
        string right = tmp.Write("right.txt", "a\nx\n");
        CliResult r = Run("-v", "--no-color", left, right);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Contains("change left=2 right=2", r.StdOut);
        Assert.Contains("identical  false", r.StdOut);
    }

    [Fact]
    public void QuietWinsOverVerbose()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\n");
        string right = tmp.Write("right.txt", "b\n");
        CliResult r = Run("-q", "-v", left, right);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("0 0 1 1\n", r.StdOut);
    }

    [Fact]
    public void MissingFile_Exit4()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\n");
        string missing = Path.Combine(tmp.Root, "no-such-diffline-file.txt");
        CliResult r = Run(left, missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Contains("does not exist", r.StdErr);
    }

    [Fact]
    public void MissingFile_JsonEnvelope()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\n");
        string missing = Path.Combine(tmp.Root, "no-such-diffline-file.txt");
        CliResult r = Run("--json", left, missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("not_found", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void Directory_Exit3()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\n");
        CliResult r = Run(left, tmp.Root);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("not a regular file", r.StdErr);
    }

    [Fact]
    public void UnknownFlag_Exit2()
    {
        CliResult r = Run("--no-such-flag");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("diffline:", r.StdErr);
    }

    [Fact]
    public void MissingRight_Exit2()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\n");
        CliResult r = Run(left);
        Assert.Equal(ExitCodes.Usage, r.Exit);
    }

    [Fact]
    public void ExtraPath_Exit2()
    {
        using var tmp = new TempDir();
        string a = tmp.Write("a.txt", "a\n");
        string b = tmp.Write("b.txt", "a\n");
        string c = tmp.Write("c.txt", "a\n");
        CliResult r = Run(a, b, c);
        Assert.Equal(ExitCodes.Usage, r.Exit);
    }

    [Fact]
    public void InvalidUtf8_Exit3()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\n");
        string bad = Path.Combine(tmp.Root, "bad.txt");
        File.WriteAllBytes(bad, [0xFF, 0xFE, 0x00]);
        CliResult r = Run(left, bad);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("invalid UTF-8", r.StdErr);
    }
}
