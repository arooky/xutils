using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Diffline;

namespace Diffline.Tests;

/// <summary>
/// 命令级测试（conventions §6：覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// Console 重定向为进程级共享状态，全部用例经全局锁串行执行。
/// </summary>
public partial class CliTests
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

        public string WriteBytes(string relative, byte[] content)
        {
            string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            string? parent = Path.GetDirectoryName(path);
            if (parent is not null) Directory.CreateDirectory(parent);
            File.WriteAllBytes(path, content);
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
        Assert.Equal("diffline 0.6.8\n", r.StdOut);
    }

    [Theory]
    [InlineData("diffline before.txt before.txt" )]
    [InlineData("diffline --json before.txt after.txt" )]
    [InlineData("diffline --ignore-space --collapse-space --ignore-case before.txt normalized.txt" )]
    [InlineData("diffline - after.txt" )]
    [InlineData("diffline before.txt -" )]
    [InlineData("diffline -v before.txt after.txt" )]
    [InlineData("diffline --completion bash > diffline-completion.bash" )]
    [InlineData("diffline --man > diffline.1" )]
    public void Help_ContainsExamples(string expectedExample)
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("diffline", r.StdOut);
        Assert.Contains("示例:", r.StdOut);
        string[] firstLines = r.StdOut.Split('\n').Take(15).Select(line => line.Trim()).ToArray();
        Assert.Contains("示例:", firstLines);
        Assert.Contains("diffline before.txt before.txt", firstLines);
        Assert.Contains(expectedExample, r.StdOut);
    }

    [Fact]
    public void Help_ExplainsBusinessResult_AndManualKeepsFullExitTable()
    {
        CliResult help=Run("--help");
        Assert.Equal(0,help.Exit);Assert.Contains("0表示相同，1表示有差异",help.StdOut);
        Assert.Contains("查看版本",help.StdOut);Assert.DoesNotContain("envelope",help.StdOut);Assert.DoesNotContain("退出码:",help.StdOut);
        CliResult man=Run("--man");Assert.Equal(0,man.Exit);Assert.Empty(man.StdErr);
        Assert.Contains(".SH EXIT STATUS",man.StdOut);Assert.Contains("io_error",man.StdOut);Assert.Contains("cancelled",man.StdOut);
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
        Assert.Equal("0.6.8", env.GetProperty("version").GetString());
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
        Assert.Equal("0.6.8", env.GetProperty("version").GetString());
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
        Assert.Equal("0.6.8", env.GetProperty("version").GetString());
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
        Assert.Equal("0.6.8", env.GetProperty("version").GetString());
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

    [Fact]
    public void EmptyFiles_AreIdentical_AndDoNotEmitBodies()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "");
        string right = tmp.Write("right.txt", "");
        byte[] beforeLeft = File.ReadAllBytes(left);
        DateTime leftTime = File.GetLastWriteTimeUtc(left);

        CliResult quiet = Run("-q", "--no-color", left, right);
        Assert.Equal(ExitCodes.Ok, quiet.Exit);
        Assert.Equal("0 0 0 0\n", quiet.StdOut);
        Assert.Equal("", quiet.StdErr);

        CliResult json = Run("--json", left, right);
        Assert.Equal(ExitCodes.Ok, json.Exit);
        Assert.Equal("", json.StdErr);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.True(result.GetProperty("identical").GetBoolean());
        Assert.Equal(0, result.GetProperty("added").GetInt32());
        Assert.Equal(0, result.GetProperty("deleted").GetInt32());
        Assert.Equal(0, result.GetProperty("changed").GetInt32());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("first_line").ValueKind);
        Assert.Equal(0, result.GetProperty("hunks").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, Envelope(json.StdOut).GetProperty("error").ValueKind);

        Assert.Equal(beforeLeft, File.ReadAllBytes(left));
        Assert.Equal(leftTime, File.GetLastWriteTimeUtc(left));
    }

    [Fact]
    public void EmptyFile_VersusSingleNewline_IsOneAddBlock()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "");
        string right = tmp.Write("right.txt", "\n");
        const string marker = "SECRET-NOT-IN-OUTPUT";
        File.WriteAllText(Path.Combine(tmp.Root, "unused.txt"), marker);

        CliResult quiet = Run("-q", left, right);
        Assert.Equal(ExitCodes.ResultNo, quiet.Exit);
        Assert.Equal("1 0 0 1\n", quiet.StdOut);
        Assert.Equal("", quiet.StdErr);
        Assert.DoesNotContain(marker, quiet.StdOut);

        CliResult json = Run("--json", left, right);
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        Assert.Equal("", json.StdErr);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("different", env.GetProperty("error").GetProperty("code").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.False(result.GetProperty("identical").GetBoolean());
        Assert.Equal(1, result.GetProperty("added").GetInt32());
        Assert.Equal(0, result.GetProperty("deleted").GetInt32());
        Assert.Equal(0, result.GetProperty("changed").GetInt32());
        Assert.Equal(1, result.GetProperty("first_line").GetInt32());
        AssertJsonHunk(Assert.Single(result.GetProperty("hunks").EnumerateArray()), "add", 1, 0, 1, 1);
        Assert.DoesNotContain(marker, json.StdOut);
    }

    [Fact]
    public void OneSidedContent_VersusEmpty_IsOneDeleteBlock()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\nb\n");
        string right = tmp.Write("right.txt", "");
        CliResult human = Run("-v", "--no-color", left, right);
        Assert.Equal(ExitCodes.ResultNo, human.Exit);
        Assert.Equal("", human.StdErr);
        Assert.Contains("delete left=1 right=1\n", human.StdOut);
        Assert.Contains("added      0\n", human.StdOut);
        Assert.Contains("deleted    1\n", human.StdOut);
        Assert.Contains("changed    0\n", human.StdOut);
        Assert.Contains("first      1\n", human.StdOut);
        Assert.DoesNotContain("\na\n", "\n" + human.StdOut);

        CliResult json = Run("--json", left, right);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(0, result.GetProperty("added").GetInt32());
        Assert.Equal(1, result.GetProperty("deleted").GetInt32());
        Assert.Equal(0, result.GetProperty("changed").GetInt32());
        Assert.Equal(1, result.GetProperty("first_line").GetInt32());
        AssertJsonHunk(Assert.Single(result.GetProperty("hunks").EnumerateArray()), "delete", 1, 2, 1, 0);
    }

    [Fact]
    public void DuplicateLines_HumanAndJsonShareDeleteThenAdd()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\na\nb\n");
        string right = tmp.Write("right.txt", "a\nb\nb\n");

        CliResult quiet = Run("-q", left, right);
        Assert.Equal(ExitCodes.ResultNo, quiet.Exit);
        Assert.Equal("1 1 0 2\n", quiet.StdOut);
        Assert.Equal("", quiet.StdErr);

        CliResult human = Run("-v", "--no-color", left, right);
        Assert.Equal(ExitCodes.ResultNo, human.Exit);
        Assert.StartsWith("delete left=2 right=2\nadd left=4 right=3\n", human.StdOut);
        Assert.Contains("added      1\n", human.StdOut);
        Assert.Contains("deleted    1\n", human.StdOut);
        Assert.Contains("changed    0\n", human.StdOut);
        Assert.Contains("first      2\n", human.StdOut);

        CliResult json = Run("--json", left, right);
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        Assert.Equal("", json.StdErr);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("added").GetInt32());
        Assert.Equal(1, result.GetProperty("deleted").GetInt32());
        Assert.Equal(0, result.GetProperty("changed").GetInt32());
        Assert.Equal(2, result.GetProperty("first_line").GetInt32());
        JsonElement[] hunks = [.. result.GetProperty("hunks").EnumerateArray()];
        Assert.Equal(2, hunks.Length);
        AssertJsonHunk(hunks[0], "delete", 2, 1, 2, 0);
        AssertJsonHunk(hunks[1], "add", 4, 0, 3, 1);
    }

    [Fact]
    public void HeadInsertAndTailDelete_AreBlockCounts()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\nb\nc\n");
        string right = tmp.Write("right.txt", "Z\na\nb\n");
        CliResult quiet = Run("-q", left, right);
        Assert.Equal("1 1 0 1\n", quiet.StdOut);
        Assert.Equal(ExitCodes.ResultNo, quiet.Exit);

        CliResult human = Run("-v", "--no-color", left, right);
        Assert.StartsWith("add left=1 right=1\ndelete left=3 right=4\n", human.StdOut);
        Assert.Contains("first      1\n", human.StdOut);
        Assert.DoesNotContain("changed    1", human.StdOut);

        CliResult json = Run("--json", left, right);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("added").GetInt32());
        Assert.Equal(1, result.GetProperty("deleted").GetInt32());
        Assert.Equal(0, result.GetProperty("changed").GetInt32());
        Assert.Equal(1, result.GetProperty("first_line").GetInt32());
        JsonElement[] hunks = [.. result.GetProperty("hunks").EnumerateArray()];
        AssertJsonHunk(hunks[0], "add", 1, 0, 1, 1);
        AssertJsonHunk(hunks[1], "delete", 3, 1, 4, 0);
    }

    [Fact]
    public void ConsecutiveReplacement_IsOneChange_NotTwoLines()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\nb\nc\nd\n");
        string right = tmp.Write("right.txt", "a\nX\nY\nd\n");
        CliResult quiet = Run("-q", left, right);
        Assert.Equal(ExitCodes.ResultNo, quiet.Exit);
        Assert.Equal("0 0 1 2\n", quiet.StdOut);

        CliResult json = Run("--json", left, right);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(0, result.GetProperty("added").GetInt32());
        Assert.Equal(0, result.GetProperty("deleted").GetInt32());
        Assert.Equal(1, result.GetProperty("changed").GetInt32());
        Assert.Equal(2, result.GetProperty("first_line").GetInt32());
        AssertJsonHunk(Assert.Single(result.GetProperty("hunks").EnumerateArray()), "change", 2, 2, 2, 2);
    }

    [Fact]
    public void Newlines_LfCrlfAndCr_WithTrailingNewline_AreIdentical()
    {
        using var tmp = new TempDir();
        string lf = tmp.WriteBytes("lf.txt", "a\nb\n"u8.ToArray());
        string crlf = tmp.WriteBytes("crlf.txt", "a\r\nb\r\n"u8.ToArray());
        string cr = tmp.WriteBytes("cr.txt", "a\rb\r"u8.ToArray());
        string noTail = tmp.WriteBytes("notail.txt", "a\nb"u8.ToArray());

        CliResult lfCrlf = Run("-q", lf, crlf);
        Assert.Equal(ExitCodes.Ok, lfCrlf.Exit);
        Assert.Equal("0 0 0 0\n", lfCrlf.StdOut);
        Assert.Equal("", lfCrlf.StdErr);

        CliResult lfCr = Run("--json", lf, cr);
        Assert.Equal(ExitCodes.Ok, lfCr.Exit);
        Assert.Equal("", lfCr.StdErr);
        JsonElement same = Envelope(lfCr.StdOut).GetProperty("result");
        Assert.True(same.GetProperty("identical").GetBoolean());
        Assert.Equal(0, same.GetProperty("hunks").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, same.GetProperty("first_line").ValueKind);

        CliResult tail = Run("-q", lf, noTail);
        Assert.Equal(ExitCodes.Ok, tail.Exit);
        Assert.Equal("0 0 0 0\n", tail.StdOut);
    }

    [Fact]
    public void ExtraTrailingNewline_IsOneAddOfEmptyLine()
    {
        using var tmp = new TempDir();
        string left = tmp.WriteBytes("left.txt", "hello\n"u8.ToArray());
        string right = tmp.WriteBytes("right.txt", "hello\n\n"u8.ToArray());
        CliResult json = Run("--json", left, right);
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("added").GetInt32());
        Assert.Equal(0, result.GetProperty("deleted").GetInt32());
        Assert.Equal(0, result.GetProperty("changed").GetInt32());
        Assert.Equal(2, result.GetProperty("first_line").GetInt32());
        AssertJsonHunk(Assert.Single(result.GetProperty("hunks").EnumerateArray()), "add", 2, 0, 2, 1);
    }

    [Fact]
    public void NormalizeOrder_TrimPerLineThenCollapseThenOrdinalIgnoreCase()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "  Foo\t\tBar \n\u00A0Baz  Qux\t\n");
        string right = tmp.Write("right.txt", "foo bar\nbaz qux\n");

        CliResult collapseCase = Run("--collapse-space", "--ignore-case", "-q", left, right);
        Assert.Equal(ExitCodes.ResultNo, collapseCase.Exit);
        Assert.Equal("0 0 1 1\n", collapseCase.StdOut);

        CliResult trimCase = Run("--ignore-space", "--ignore-case", "-q", left, right);
        Assert.Equal(ExitCodes.ResultNo, trimCase.Exit);
        Assert.Equal("0 0 1 1\n", trimCase.StdOut);

        CliResult all = Run("--ignore-space", "--collapse-space", "--ignore-case", "-q", left, right);
        Assert.Equal(ExitCodes.Ok, all.Exit);
        Assert.Equal("0 0 0 0\n", all.StdOut);
        Assert.Equal("", all.StdErr);

        string spaced = tmp.Write("spaced.txt", "  a\n  b\n");
        string bare = tmp.Write("bare.txt", "a\nb\n");
        CliResult perLine = Run("--ignore-space", "-q", spaced, bare);
        Assert.Equal(ExitCodes.Ok, perLine.Exit);
        Assert.Equal("0 0 0 0\n", perLine.StdOut);
    }

    [Fact]
    public void Nbsp_IsTrimmedButNotCollapsed()
    {
        using var tmp = new TempDir();
        string padded = tmp.Write("padded.txt", "\u00A0foo\u00A0\n");
        string bare = tmp.Write("bare.txt", "foo\n");
        string internalNbsp = tmp.Write("nbsp.txt", "foo\u00A0\u00A0bar\n");
        string spaced = tmp.Write("spaced.txt", "foo bar\n");

        CliResult collapseOnly = Run("--collapse-space", "-q", padded, bare);
        Assert.Equal(ExitCodes.ResultNo, collapseOnly.Exit);
        Assert.Equal("0 0 1 1\n", collapseOnly.StdOut);

        CliResult trimOnly = Run("--ignore-space", "-q", padded, bare);
        Assert.Equal(ExitCodes.Ok, trimOnly.Exit);
        Assert.Equal("0 0 0 0\n", trimOnly.StdOut);

        CliResult all = Run("--ignore-space", "--collapse-space", "--ignore-case", "-q", internalNbsp, spaced);
        Assert.Equal(ExitCodes.ResultNo, all.Exit);
        Assert.Equal("0 0 1 1\n", all.StdOut);
    }

    [Fact]
    public void IgnoreCase_IsOrdinal_NotTurkishFolding()
    {
        using var tmp = new TempDir();
        string upper = tmp.Write("upper.txt", "I\n");
        string lower = tmp.Write("lower.txt", "i\n");
        string dotless = tmp.Write("dotless.txt", "\u0131\n");
        string dotted = tmp.Write("dotted.txt", "\u0130\n");

        CliResult ascii = Run("--ignore-case", "-q", upper, lower);
        Assert.Equal(ExitCodes.Ok, ascii.Exit);
        Assert.Equal("0 0 0 0\n", ascii.StdOut);

        CliResult without = Run("-q", upper, lower);
        Assert.Equal(ExitCodes.ResultNo, without.Exit);
        Assert.Equal("0 0 1 1\n", without.StdOut);

        CliResult dotlessCase = Run("--ignore-case", "-q", upper, dotless);
        Assert.Equal(ExitCodes.ResultNo, dotlessCase.Exit);
        Assert.Equal("0 0 1 1\n", dotlessCase.StdOut);

        CliResult dottedCase = Run("--ignore-case", "--json", dotted, lower);
        Assert.Equal(ExitCodes.ResultNo, dottedCase.Exit);
        JsonElement result = Envelope(dottedCase.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("changed").GetInt32());
        Assert.Equal(1, result.GetProperty("first_line").GetInt32());
        Assert.False(result.TryGetProperty("ignore_case", out _));
    }

    [Fact]
    public void Bom_IsStripped_AndDoesNotChangeLineText()
    {
        using var tmp = new TempDir();
        string bom = tmp.WriteBytes("bom.txt", [0xEF, 0xBB, 0xBF, (byte)'a', (byte)'\n']);
        string plain = tmp.WriteBytes("plain.txt", [(byte)'a', (byte)'\n']);
        string bomOnly = tmp.WriteBytes("bom-only.txt", [0xEF, 0xBB, 0xBF]);
        string empty = tmp.WriteBytes("empty.txt", []);

        CliResult text = Run("--json", bom, plain);
        Assert.Equal(ExitCodes.Ok, text.Exit);
        Assert.Equal("", text.StdErr);
        JsonElement same = Envelope(text.StdOut).GetProperty("result");
        Assert.True(same.GetProperty("identical").GetBoolean());
        Assert.Equal(0, same.GetProperty("hunks").GetArrayLength());
        Assert.DoesNotContain("\uFEFF", text.StdOut);

        CliResult only = Run("-q", bomOnly, empty);
        Assert.Equal(ExitCodes.Ok, only.Exit);
        Assert.Equal("0 0 0 0\n", only.StdOut);
        Assert.Equal("", only.StdErr);
    }

    [Fact]
    public void TruncatedUtf8_IsInvalidEncoding_NotOtherCodes()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "你好\n");
        string cut = tmp.WriteBytes("cut.txt", [0xE4, 0xB8]);
        byte[] before = File.ReadAllBytes(cut);

        CliResult human = Run("--no-color", left, cut);
        AssertHumanFailure(human, ExitCodes.InvalidInput, $"diffline: invalid UTF-8 encoding: '{cut}'\n");
        Assert.DoesNotContain("different", human.StdErr);
        Assert.DoesNotContain("permission denied", human.StdErr);
        Assert.DoesNotContain("does not exist", human.StdErr);
        Assert.DoesNotContain("你好", human.StdOut);
        Assert.DoesNotContain("你好", human.StdErr);

        CliResult json = Run("--json", left, cut);
        AssertJsonFailure(json, ExitCodes.InvalidInput, "invalid_encoding", $"invalid UTF-8 encoding: '{cut}'");
        Assert.Equal(before, File.ReadAllBytes(cut));
    }

    [Theory]
    [InlineData(new byte[] { 0xC3 })]
    [InlineData(new byte[] { 0xED, 0xA0, 0x80 })]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF, 0x80 })]
    public void IllegalOrCutUtf8_StaysExit3(byte[] bytes)
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\n");
        string bad = tmp.WriteBytes("bad.txt", bytes);
        CliResult r = Run("--json", bad, left);
        AssertJsonFailure(r, ExitCodes.InvalidInput, "invalid_encoding", $"invalid UTF-8 encoding: '{bad}'");
        Assert.DoesNotContain("not_found", r.StdOut);
        Assert.DoesNotContain("permission_denied", r.StdOut);
        Assert.DoesNotContain("different", r.StdOut);
    }

    /// <summary>
    /// 左文件仅含 0xFF、右文件不存在时必须是 invalid_encoding/3。
    /// 左路径先缺失时仍是 not_found/4，不提前解码右侧坏字节。真实子进程，超时只杀该进程。
    /// </summary>
    [Fact]
    public void BadLeftUtf8_MissingRight_IsInvalidEncoding()
    {
        using var tmp = new TempDir();
        string bad = tmp.WriteBytes("bad-left.txt", [0xFF]);
        string missing = Path.Combine(tmp.Root, "missing-right.txt");
        CliResult json = RunBounded(5_000, "--json", bad, missing);
        AssertJsonFailure(json, ExitCodes.InvalidInput, "invalid_encoding", $"invalid UTF-8 encoding: '{bad}'");
        Assert.DoesNotContain("not_found", json.StdOut);
        Assert.DoesNotContain("does not exist", json.StdOut);

        string badRight = tmp.WriteBytes("bad-right.txt", [0xFF]);
        string missingLeft = Path.Combine(tmp.Root, "missing-left.txt");
        CliResult leftMissing = RunBounded(5_000, "--json", missingLeft, badRight);
        AssertJsonFailure(leftMissing, ExitCodes.NotFound, "not_found", $"path does not exist: '{missingLeft}'");
        Assert.DoesNotContain("invalid_encoding", leftMissing.StdOut);
    }

    [Fact]
    public void MissingAndDirectory_AreNotConfused()
    {
        using var tmp = new TempDir();
        const string marker = "SECRET-NOT-IN-OUTPUT";
        string left = tmp.Write("left.txt", "a\n");
        tmp.Write("dir/secret.txt", marker + "\n");
        string missing = Path.Combine(tmp.Root, "missing.txt");
        string directory = Path.Combine(tmp.Root, "dir");

        CliResult missingHuman = Run("--no-color", left, missing);
        AssertHumanFailure(missingHuman, ExitCodes.NotFound, $"diffline: path does not exist: '{missing}'\n");
        Assert.DoesNotContain("invalid path", missingHuman.StdErr);
        Assert.DoesNotContain("permission denied", missingHuman.StdErr);
        Assert.DoesNotContain(marker, missingHuman.StdErr);

        CliResult missingJson = Run("--json", missing, left);
        AssertJsonFailure(missingJson, ExitCodes.NotFound, "not_found", $"path does not exist: '{missing}'");

        CliResult dirHuman = Run("--no-color", directory, left);
        AssertHumanFailure(dirHuman, ExitCodes.InvalidInput, $"diffline: not a regular file: '{directory}'\n");
        Assert.DoesNotContain(marker, dirHuman.StdErr);
        Assert.DoesNotContain("does not exist", dirHuman.StdErr);
        Assert.DoesNotContain("permission denied", dirHuman.StdErr);

        CliResult dirJson = Run("--json", left, directory);
        AssertJsonFailure(dirJson, ExitCodes.InvalidInput, "not_a_file", $"not a regular file: '{directory}'");
        Assert.DoesNotContain(marker, dirJson.StdOut);
    }

    [Fact]
    public void EmptyAndWhitespacePath_AreInvalidPath()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\n");
        CliResult empty = Run("--json", "", left);
        AssertJsonFailure(empty, ExitCodes.InvalidInput, "invalid_path", "path is empty");

        CliResult blank = Run("--no-color", left, "   ");
        AssertHumanFailure(blank, ExitCodes.InvalidInput, "diffline: path is empty\n");
        Assert.DoesNotContain("does not exist", blank.StdErr);
    }

    [Fact]
    public void EmbeddedNulInPath_IsInvalidPath()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\n");
        string bad = "bad\0name.txt";
        CliResult r = Run("--json", left, bad);
        AssertJsonFailure(r, ExitCodes.InvalidInput, "invalid_path", $"invalid path: '{bad}'");
        Assert.DoesNotContain("permission_denied", r.StdOut);
        Assert.DoesNotContain("not_found", r.StdOut);
    }

    [Fact]
    public void LongButLegalMissingName_IsNotFound()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\n");
        string missing = Path.Combine(tmp.Root, new string('b', 200));
        CliResult r = Run("--json", left, missing);
        AssertJsonFailure(r, ExitCodes.NotFound, "not_found", $"path does not exist: '{missing}'");
        Assert.DoesNotContain("invalid_path", r.StdOut);
        Assert.DoesNotContain("permission_denied", r.StdOut);
    }

    [WindowsOnlyFact]
    public void WindowsIllegalSyntax_IsInvalidPath_NotDeniedOrMissing()
    {
        using var tmp = new TempDir();
        const string marker = "SECRET-NOT-IN-OUTPUT";
        string left = tmp.Write("left.txt", marker + "\n");
        byte[] before = File.ReadAllBytes(left);
        string pipe = Path.Combine(tmp.Root, "foo|bar.txt");
        string wild = Path.Combine(tmp.Root, "foo?.txt");
        string star = Path.Combine(tmp.Root, "foo*.txt");
        string huge = Path.Combine(tmp.Root, new string('a', 300));

        foreach (string path in new[] { pipe, wild, star, huge, "NUL", "CON", "NUL:", "CoN:", @"\\.\NUL" })
        {
            CliResult human = Run("--no-color", left, path);
            AssertHumanFailure(human, ExitCodes.InvalidInput, $"diffline: invalid path: '{path}'\n");
            Assert.DoesNotContain(marker, human.StdOut);
            Assert.DoesNotContain(marker, human.StdErr);
            Assert.DoesNotContain("permission denied", human.StdErr);
            Assert.DoesNotContain("does not exist", human.StdErr);

            CliResult json = Run("--json", path, left);
            AssertJsonFailure(json, ExitCodes.InvalidInput, "invalid_path", $"invalid path: '{path}'");
            Assert.DoesNotContain(marker, json.StdOut);
            Assert.DoesNotContain("permission_denied", json.StdOut);
            Assert.DoesNotContain("not_found", json.StdOut);
            Assert.DoesNotContain("different", json.StdOut);
        }

        Assert.Equal(before, File.ReadAllBytes(left));
    }

    [WindowsOnlyFact]
    public void WindowsOrdinaryDeviceSpelling_StaysARealFile()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("nul.txt", "device-spelling\n");
        string right = tmp.Write("other.txt", "device-spelling\n");
        CliResult r = Run("--json", left, right);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("", r.StdErr);
        Assert.True(Envelope(r.StdOut).GetProperty("result").GetProperty("identical").GetBoolean());
        Assert.DoesNotContain("device-spelling", r.StdOut);
        Assert.Equal(JsonValueKind.Null, Envelope(r.StdOut).GetProperty("error").ValueKind);
    }

    [UnixOnlyFact]
    public void UnixPipeAndNulNames_AreOrdinaryFiles()
    {
        using var tmp = new TempDir();
        string pipe = tmp.Write("foo|bar.txt", "pipe-name\n");
        string nul = tmp.Write("NUL", "nul-name\n");
        CliResult pipeResult = Run("-q", pipe, pipe);
        Assert.Equal(ExitCodes.Ok, pipeResult.Exit);
        Assert.Equal("0 0 0 0\n", pipeResult.StdOut);
        Assert.DoesNotContain("pipe-name", pipeResult.StdOut);

        string missingNul = Path.Combine(tmp.Root, "CON");
        CliResult missing = Run("--json", nul, missingNul);
        AssertJsonFailure(missing, ExitCodes.NotFound, "not_found", $"path does not exist: '{missingNul}'");
    }

    [UnixOnlyFact]
    public void UnixLongName_MissingIsNotFound()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\n");
        string missing = Path.Combine(tmp.Root, new string('a', 300));
        CliResult r = Run("--json", left, missing);
        AssertJsonFailure(r, ExitCodes.NotFound, "not_found", $"path does not exist: '{missing}'");
    }

    [UnixOnlyFact]
    public void UnixPathLongerThanPathMax_MissingIsNotFound()
    {
        using var tmp = new TempDir();
        string left = tmp.Write("left.txt", "a\n");
        // Linux PATH_MAX 为 4096。组件短于 NAME_MAX，总长超过 PATH_MAX，与 300 字符单组件分开。
        const int pathMax = 4096;
        string segment = new string('p', 200);
        string missing = tmp.Root;
        while (missing.Length <= pathMax)
        {
            missing = Path.Combine(missing, segment);
        }

        Assert.True(missing.Length > pathMax);
        CliResult r = Run("--json", left, missing);
        AssertJsonFailure(r, ExitCodes.NotFound, "not_found", $"path does not exist: '{missing}'");
    }

    [ReadDenialFact]
    public void ReadDenied_IsPermissionDenied_NotOtherCodes()
    {
        using var tmp = new TempDir();
        const string marker = "SECRET-NOT-IN-OUTPUT";
        string left = tmp.Write("left.txt", "visible\n");
        string secret = tmp.Write("secret.txt", marker + "\n");
        byte[] before = File.ReadAllBytes(secret);
        DateTime mtime = File.GetLastWriteTimeUtc(secret);
        using IDisposable hold = ReadDenial.Acquire(secret);

        CliResult human = Run("--no-color", left, secret);
        AssertHumanFailure(human, ExitCodes.PermissionDenied, $"diffline: permission denied: '{secret}'\n");
        Assert.DoesNotContain(marker, human.StdOut);
        Assert.DoesNotContain(marker, human.StdErr);
        Assert.DoesNotContain("invalid path", human.StdErr);
        Assert.DoesNotContain("does not exist", human.StdErr);
        Assert.DoesNotContain("invalid UTF-8", human.StdErr);

        CliResult json = Run("--json", secret, left);
        AssertJsonFailure(json, ExitCodes.PermissionDenied, "permission_denied", $"permission denied: '{secret}'");
        Assert.DoesNotContain(marker, json.StdOut);
        Assert.DoesNotContain("invalid_path", json.StdOut);
        Assert.DoesNotContain("not_found", json.StdOut);
        Assert.DoesNotContain("different", json.StdOut);

        hold.Dispose();
        Assert.Equal(before, File.ReadAllBytes(secret));
        Assert.Equal(mtime, File.GetLastWriteTimeUtc(secret));
    }

    [FileSymlinkFact]
    public void FileSymlink_IsNotAFile_AndDoesNotReadTarget()
    {
        using var tmp = new TempDir();
        const string marker = "SECRET-NOT-IN-OUTPUT";
        string target = tmp.Write("target.txt", marker + "\n");
        string link = Path.Combine(tmp.Root, "link.txt");
        File.CreateSymbolicLink(link, target);
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
        byte[] targetBefore = File.ReadAllBytes(target);

        CliResult human = Run("--no-color", link, target);
        AssertHumanFailure(human, ExitCodes.InvalidInput, $"diffline: not a regular file: '{link}'\n");
        Assert.DoesNotContain(marker, human.StdOut);
        Assert.DoesNotContain(marker, human.StdErr);

        CliResult json = Run("--json", target, link);
        AssertJsonFailure(json, ExitCodes.InvalidInput, "not_a_file", $"not a regular file: '{link}'");
        Assert.DoesNotContain(marker, json.StdOut);
        Assert.Equal(targetBefore, File.ReadAllBytes(target));
    }

    /// <summary>示例即契约：diffline - samples/fixtures/tree/src/main.cpp</summary>
    [Fact]
    public void Example_StdinLeft_SameMainCpp_IsIdentical()
    {
        using var tmp = new TempDir();
        const string text = "int main() { return 0; }\n";
        string relative = Path.Combine("samples", "fixtures", "tree", "src", "main.cpp").Replace('\\', '/');
        tmp.Write(relative, text);
        CliResult r = RunPipe(Encoding.UTF8.GetBytes(text), tmp.Root, "-", relative);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("identical  true", r.StdOut);
        Assert.Contains("left       -", r.StdOut);
        Assert.Contains(relative, r.StdOut);
        Assert.DoesNotContain("first", r.StdOut);
    }

    /// <summary>示例即契约：diffline samples/fixtures/tree/docs/README.md -</summary>
    [Fact]
    public void Example_StdinRight_ReadmeDiffers()
    {
        using var tmp = new TempDir();
        string relative = Path.Combine("samples", "fixtures", "tree", "docs", "README.md").Replace('\\', '/');
        tmp.Write(relative, "# 文档根（夹具占位）\n");
        CliResult r = RunPipe("int main() { return 0; }\n"u8.ToArray(), tmp.Root, relative, "-");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Contains("identical  false", r.StdOut);
        Assert.Contains("right      -", r.StdOut);
        Assert.Contains("changed    1", r.StdOut);
        Assert.Contains("first      1", r.StdOut);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StdinSide_SameBytes_JsonKeepsDash(bool stdinIsLeft)
    {
        using var tmp = new TempDir();
        byte[] payload = "alpha\nbeta\n"u8.ToArray();
        string file = tmp.WriteBytes("side.txt", payload);
        CliResult r = RunPipe(payload, null, SideArgs(stdinIsLeft, file, "--json"));
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("0.6.8", env.GetProperty("version").GetString());
        Assert.True(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
        JsonElement result = env.GetProperty("result");
        Assert.Equal(
            new[] { "left", "right", "identical", "added", "deleted", "changed", "first_line", "hunks" },
            result.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.True(result.GetProperty("identical").GetBoolean());
        Assert.Equal(stdinIsLeft ? "-" : file, result.GetProperty("left").GetString());
        Assert.Equal(stdinIsLeft ? file : "-", result.GetProperty("right").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("first_line").ValueKind);
        Assert.Equal(0, result.GetProperty("hunks").GetArrayLength());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StdinSide_DifferentBytes_Exit1(bool stdinIsLeft)
    {
        using var tmp = new TempDir();
        string file = tmp.WriteBytes("side.txt", "left-line\n"u8.ToArray());
        CliResult human = RunPipe("right-line\n"u8.ToArray(), null, SideArgs(stdinIsLeft, file, "--no-color"));
        Assert.Equal(ExitCodes.ResultNo, human.Exit);
        Assert.Contains("identical  false", human.StdOut);
        Assert.Contains(stdinIsLeft ? "left       -" : "right      -", human.StdOut);
        Assert.Equal("", human.StdErr);

        CliResult json = RunPipe("right-line\n"u8.ToArray(), null, SideArgs(stdinIsLeft, file, "--json", "-q"));
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("different", env.GetProperty("error").GetProperty("code").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.False(result.GetProperty("identical").GetBoolean());
        Assert.Equal(1, result.GetProperty("changed").GetInt32());
        Assert.Equal(stdinIsLeft ? "-" : file, result.GetProperty("left").GetString());
        Assert.Equal(stdinIsLeft ? file : "-", result.GetProperty("right").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StdinSide_Empty_IsIdentical(bool stdinIsLeft)
    {
        using var tmp = new TempDir();
        string file = tmp.WriteBytes("empty.txt", []);
        CliResult r = RunPipe([], null, SideArgs(stdinIsLeft, file, "-q"));
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("0 0 0 0\n", r.StdOut);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StdinSide_Bom_IsStripped(bool stdinIsLeft)
    {
        using var tmp = new TempDir();
        string file = tmp.WriteBytes("plain.txt", "你好\n"u8.ToArray());
        byte[] stdin = [0xEF, 0xBB, 0xBF, 0xE4, 0xBD, 0xA0, 0xE5, 0xA5, 0xBD, (byte)'\n'];
        CliResult r = RunPipe(stdin, null, SideArgs(stdinIsLeft, file, "--json"));
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.True(Envelope(r.StdOut).GetProperty("result").GetProperty("identical").GetBoolean());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StdinSide_InvalidUtf8_Exit3(bool stdinIsLeft)
    {
        using var tmp = new TempDir();
        string file = tmp.WriteBytes("plain.txt", "a\n"u8.ToArray());
        CliResult human = RunPipe([0xFF, 0xFE], null, SideArgs(stdinIsLeft, file, "--no-color"));
        AssertHumanFailure(human, ExitCodes.InvalidInput, "diffline: invalid UTF-8 encoding: '-'\n");

        CliResult json = RunPipe([0x80], null, SideArgs(stdinIsLeft, file, "--json"));
        AssertJsonFailure(json, ExitCodes.InvalidInput, "invalid_encoding", "invalid UTF-8 encoding: '-'");
    }

    [Theory]
    [InlineData(true, "a\r\nb\r\n")]
    [InlineData(false, "a\r\nb\r\n")]
    [InlineData(true, "a\rb\r")]
    [InlineData(false, "a\rb\r")]
    [InlineData(true, "a")]
    [InlineData(false, "a")]
    public void StdinSide_Newlines_MatchFileLines(bool stdinIsLeft, string stdinText)
    {
        using var tmp = new TempDir();
        string file = tmp.WriteBytes("lf.txt", "a\nb\n"u8.ToArray());
        if (stdinText == "a")
        {
            file = tmp.WriteBytes("lf.txt", "a\n"u8.ToArray());
        }

        CliResult r = RunPipe(Encoding.UTF8.GetBytes(stdinText), null, SideArgs(stdinIsLeft, file, "-q"));
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("0 0 0 0\n", r.StdOut);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StdinSide_CompareFlags_KeepOrder(bool stdinIsLeft)
    {
        using var tmp = new TempDir();
        string padded = tmp.WriteBytes("padded.txt", "foo\n"u8.ToArray());
        CliResult rawSpace = RunPipe("  foo  \n"u8.ToArray(), null, SideArgs(stdinIsLeft, padded, "-q"));
        Assert.Equal(ExitCodes.ResultNo, rawSpace.Exit);
        CliResult ignoreSpace = RunPipe("  foo  \n"u8.ToArray(), null, SideArgs(stdinIsLeft, padded, "--ignore-space", "-q"));
        Assert.Equal(ExitCodes.Ok, ignoreSpace.Exit);
        Assert.Equal("0 0 0 0\n", ignoreSpace.StdOut);

        string lower = tmp.WriteBytes("lower.txt", "hello\n"u8.ToArray());
        CliResult rawCase = RunPipe("Hello\n"u8.ToArray(), null, SideArgs(stdinIsLeft, lower, "-q"));
        Assert.Equal(ExitCodes.ResultNo, rawCase.Exit);
        CliResult ignoreCase = RunPipe("Hello\n"u8.ToArray(), null, SideArgs(stdinIsLeft, lower, "--ignore-case", "-q"));
        Assert.Equal(ExitCodes.Ok, ignoreCase.Exit);

        string narrow = tmp.WriteBytes("narrow.txt", "foo bar\n"u8.ToArray());
        CliResult rawCollapse = RunPipe("foo  bar\n"u8.ToArray(), null, SideArgs(stdinIsLeft, narrow, "-q"));
        Assert.Equal(ExitCodes.ResultNo, rawCollapse.Exit);
        CliResult collapse = RunPipe("foo\t\tbar\n"u8.ToArray(), null, SideArgs(stdinIsLeft, narrow, "--collapse-space", "-q"));
        Assert.Equal(ExitCodes.Ok, collapse.Exit);

        string folded = tmp.WriteBytes("folded.txt", "foo bar\n"u8.ToArray());
        CliResult all = RunPipe("  FOO\t\tBAR  \n"u8.ToArray(), null, SideArgs(
            stdinIsLeft, folded, "--ignore-space", "--collapse-space", "--ignore-case", "-q"));
        Assert.Equal(ExitCodes.Ok, all.Exit);
        Assert.Equal("0 0 0 0\n", all.StdOut);
    }

    [Fact]
    public void BothStdin_IsUsage_WhileStdinStaysOpen()
    {
        using var tmp = new TempDir();
        const string marker = "SECRET-NOT-IN-OUTPUT";
        string dash = tmp.Write("-", marker + "\n");
        byte[] before = File.ReadAllBytes(dash);

        CliResult human = RunHeldStdin(2_000, tmp.Root, "--no-color", "-", "-");
        AssertHumanFailure(human, ExitCodes.Usage, "diffline: at most one input may be '-'\n");
        Assert.DoesNotContain(marker, human.StdOut);
        Assert.DoesNotContain(marker, human.StdErr);

        CliResult json = RunHeldStdin(2_000, tmp.Root, "--json", "-", "-");
        AssertJsonFailure(json, ExitCodes.Usage, "usage", "at most one input may be '-'");
        Assert.DoesNotContain(marker, json.StdOut);
        Assert.Equal(before, File.ReadAllBytes(dash));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StdinWithMissingFile_FailsBeforeRead(bool stdinIsLeft)
    {
        using var tmp = new TempDir();
        string missing = Path.Combine(tmp.Root, "no-such-stdin-peer.txt");
        CliResult json = RunHeldStdin(2_000, tmp.Root, SideArgs(stdinIsLeft, missing, "--json"));
        AssertJsonFailure(json, ExitCodes.NotFound, "not_found", $"path does not exist: '{missing}'");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StdinWithDirectory_FailsBeforeRead(bool stdinIsLeft)
    {
        using var tmp = new TempDir();
        string dir = Path.Combine(tmp.Root, "sub");
        Directory.CreateDirectory(dir);
        CliResult json = RunHeldStdin(2_000, tmp.Root, SideArgs(stdinIsLeft, dir, "--json"));
        AssertJsonFailure(json, ExitCodes.InvalidInput, "not_a_file", $"not a regular file: '{dir}'");
    }

    /// <summary>
    /// 坏 UTF-8 普通文件与 stdin 组合时，stdin 保持打开也必须先返回完整 envelope。
    /// 超时只结束本测试启动的 diffline。
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BadFileUtf8_HeldStdin_ReturnsBeforeStdinCloses(bool stdinIsLeft)
    {
        using var tmp = new TempDir();
        string bad = tmp.WriteBytes("bad-peer.txt", [0xFF]);
        CliResult json = RunHeldStdin(5_000, null, SideArgs(stdinIsLeft, bad, "--json"));
        AssertJsonFailure(json, ExitCodes.InvalidInput, "invalid_encoding", $"invalid UTF-8 encoding: '{bad}'");
        Assert.DoesNotContain("not_found", json.StdOut);
    }

    [Fact]
    public void DotSlashDash_IsAFile_NotStdin()
    {
        using var tmp = new TempDir();
        const string marker = "SECRET-NOT-IN-OUTPUT";
        string dash = tmp.Write("-", "dash-line\n");
        tmp.Write("other.txt", "dash-line\n");
        CliResult same = RunPipe(Encoding.UTF8.GetBytes(marker + "\n"), tmp.Root, "-q", "./-", "other.txt");
        Assert.Equal(ExitCodes.Ok, same.Exit);
        Assert.Equal("0 0 0 0\n", same.StdOut);
        Assert.DoesNotContain(marker, same.StdOut);
        Assert.DoesNotContain("dash-line", same.StdOut);

        CliResult missing = RunHeldStdin(2_000, tmp.Root, "--json", "./-", Path.Combine(tmp.Root, "no-such-dash.txt"));
        Assert.Equal(ExitCodes.NotFound, missing.Exit);
        Assert.Equal("not_found", Envelope(missing.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.DoesNotContain("usage", missing.StdOut);
        Assert.DoesNotContain(marker, missing.StdOut);
        Assert.Equal("dash-line\n"u8.ToArray(), File.ReadAllBytes(dash));
    }

    /// <summary>
    /// 显式 FIFO 在左右两个参数位、/dev/null、指向 FIFO 的符号链接都必须在打开前退出 3。
    /// 外部进程带时限，超时杀掉进程树。进程内 ReadAllBytes 会卡住测试宿主。
    /// </summary>
    [LinuxOnlyFact]
    public void LinuxNonRegularFile_DoesNotBlock()
    {
        string root = Directory.CreateTempSubdirectory("diffline-fifo-").FullName;
        try
        {
            string regular = Path.Combine(root, "regular.txt");
            File.WriteAllText(regular, "hello\n");
            string fifo = Path.Combine(root, "pipe.fifo");
            CreateFifo(fifo);
            string link = Path.Combine(root, "pipe.link");
            File.CreateSymbolicLink(link, fifo);

            AssertNotRegular(fifo, regular, fifo);
            AssertNotRegular(regular, fifo, fifo);
            AssertNotRegular("/dev/null", regular, "/dev/null");
            AssertNotRegular(link, regular, link);
            AssertNotRegularHeld("-", fifo, fifo);
            AssertNotRegularHeld(fifo, "-", fifo);
        }
        finally
        {
            DeleteOwnedFifoFixture(root);
        }
    }

    private const int FifoBoundMs = 5_000;

    private static void AssertNotRegular(string left, string right, string bad)
    {
        CliResult human = RunBounded(FifoBoundMs, "--no-color", left, right);
        AssertHumanFailure(human, ExitCodes.InvalidInput, $"diffline: not a regular file: '{bad}'\n");
        Assert.DoesNotContain("hello", human.StdOut);
        Assert.DoesNotContain("hello", human.StdErr);

        CliResult json = RunBounded(FifoBoundMs, "--json", left, right);
        AssertJsonFailure(json, ExitCodes.InvalidInput, "not_a_file", $"not a regular file: '{bad}'");
        Assert.DoesNotContain("hello", json.StdOut);
    }

    /// <summary>stdin 保持打开时，另一侧非普通文件仍须在读取 stdin 之前退出。</summary>
    private static void AssertNotRegularHeld(string left, string right, string bad)
    {
        CliResult json = RunHeldStdin(FifoBoundMs, null, "--json", left, right);
        AssertJsonFailure(json, ExitCodes.InvalidInput, "not_a_file", $"not a regular file: '{bad}'");
        Assert.DoesNotContain("hello", json.StdOut);
    }

    private static void CreateFifo(string path)
    {
        var start = new ProcessStartInfo("mkfifo")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("-m");
        start.ArgumentList.Add("600");
        start.ArgumentList.Add(path);
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 mkfifo");
        Task<string> error = process.StandardError.ReadToEndAsync();
        _ = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(FifoBoundMs))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(FifoBoundMs);
            throw new TimeoutException("mkfifo 超时，已终止");
        }

        if (!error.Wait(FifoBoundMs))
        {
            throw new TimeoutException("mkfifo 错误输出未排空");
        }

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"mkfifo 失败：{error.Result}");
        }
    }

    private static string[] SideArgs(bool stdinIsLeft, string file, params string[] prefix)
    {
        var args = new List<string>(prefix.Length + 2);
        args.AddRange(prefix);
        if (stdinIsLeft)
        {
            args.Add("-");
            args.Add(file);
        }
        else
        {
            args.Add(file);
            args.Add("-");
        }

        return args.ToArray();
    }

    /// <summary>把原始字节写进 stdin 后关闭。不经过会改编码或换行的文本管道。</summary>
    private static CliResult RunPipe(byte[] stdin, string? cwd, params string[] args)
        => RunExternal(stdin, cwd, holdStdin: false, timeoutMs: 20_000, args);

    /// <summary>stdin 保持打开，直到进程退出或超时。用于证明实现没有去读 stdin。</summary>
    private static CliResult RunHeldStdin(int timeoutMs, string? cwd, params string[] args)
        => RunExternal(stdin: null, cwd, holdStdin: true, timeoutMs, args);

    private static CliResult RunExternal(byte[]? stdin, string? cwd, bool holdStdin, int timeoutMs, string[] args)
    {
        var start = new ProcessStartInfo(DifflineExe())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (cwd is not null)
        {
            start.WorkingDirectory = cwd;
        }

        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 diffline");
        if (!holdStdin)
        {
            if (stdin is { Length: > 0 })
            {
                process.StandardInput.BaseStream.Write(stdin, 0, stdin.Length);
                process.StandardInput.BaseStream.Flush();
            }

            process.StandardInput.Close();
        }

        using var stdoutBytes = new MemoryStream();
        using var stderrBytes = new MemoryStream();
        Task stdout = Task.Factory.StartNew(() => process.StandardOutput.BaseStream.CopyTo(stdoutBytes),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Task stderr = Task.Factory.StartNew(() => process.StandardError.BaseStream.CopyTo(stderrBytes),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        bool exited = false;
        try
        {
            exited = process.WaitForExit(timeoutMs);
            if (!exited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(timeoutMs);
            }
            else
            {
                process.WaitForExit();
            }

            if (!Task.WaitAll([stdout, stderr], timeoutMs))
            {
                throw new TimeoutException("diffline 输出未在期限内排空");
            }

            if (!exited)
            {
                throw new TimeoutException("diffline 在期限内未退出，已终止进程树");
            }

            return DecodeProcessResult(process.ExitCode, stdoutBytes, stderrBytes, args);
        }
        finally
        {
            if (holdStdin)
            {
                try
                {
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                }
                catch (InvalidOperationException)
                {
                }
            }

            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }

                process.WaitForExit(timeoutMs);
            }
            FinishReaders(process, stdout, stderr, timeoutMs);
        }
    }

    /// <summary>外部 diffline。先等退出再读完输出；超时则杀掉整个进程树，避免卡在 FIFO 的 open 上。</summary>
    private static CliResult RunBounded(int timeoutMs, params string[] args)
    {
        var start = new ProcessStartInfo(DifflineExe())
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

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("无法启动 diffline");
        process.StandardInput.Close();
        using var stdoutBytes = new MemoryStream();
        using var stderrBytes = new MemoryStream();
        Task stdout = Task.Factory.StartNew(() => process.StandardOutput.BaseStream.CopyTo(stdoutBytes),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Task stderr = Task.Factory.StartNew(() => process.StandardError.BaseStream.CopyTo(stderrBytes),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        bool exited = false;
        try
        {
            exited = process.WaitForExit(timeoutMs);
            if (!exited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(timeoutMs);
            }
            else
            {
                process.WaitForExit();
            }

            if (!Task.WaitAll([stdout, stderr], timeoutMs))
            {
                throw new TimeoutException("diffline 输出未在期限内排空");
            }

            if (!exited)
            {
                throw new TimeoutException("diffline 在期限内未退出，已终止进程树");
            }

            return DecodeProcessResult(process.ExitCode, stdoutBytes, stderrBytes, args);
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                }

                process.WaitForExit(timeoutMs);
            }
            FinishReaders(process, stdout, stderr, timeoutMs);
        }
    }

    private static CliResult DecodeProcessResult(int exitCode, MemoryStream stdout, MemoryStream stderr, string[] args)
    {
        byte[] rawOut = stdout.ToArray();
        byte[] rawErr = stderr.ToArray();
        string? evidence = Environment.GetEnvironmentVariable("XUTILS_TEST_EVIDENCE_ROOT");
        if (!string.IsNullOrEmpty(evidence))
        {
            Directory.CreateDirectory(evidence);
            string prefix = Path.Combine(evidence, "diffline-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(prefix + ".stdout", rawOut);
            File.WriteAllBytes(prefix + ".stderr", rawErr);
            File.WriteAllText(prefix + ".command.txt", string.Join("\n", args), new UTF8Encoding(false));
        }
        // 产品管道契约是UTF-8；测试按实际字节严格解码，不能依赖Windows控制台OEM代码页。
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        return new CliResult(exitCode, utf8.GetString(rawOut).ReplaceLineEndings("\n"), utf8.GetString(rawErr).ReplaceLineEndings("\n"));
    }

    private static void FinishReaders(Process process, Task stdout, Task stderr, int timeoutMs)
    {
        if (stdout.IsCompleted && stderr.IsCompleted) return;
        process.StandardOutput.Close();
        process.StandardError.Close();
        try
        {
            if (!Task.WaitAll([stdout, stderr], timeoutMs))
                throw new TimeoutException("diffline 管道读取线程未在清理期限内结束");
        }
        catch (AggregateException) when (stdout.IsCompleted && stderr.IsCompleted)
        {
            // 关闭管道可导致读取异常；只在确认任务全部结束后保留主路径原失败。
        }
    }

    private static void DeleteOwnedFifoFixture(string root)
    {
        string name = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (!name.StartsWith("diffline-fifo-", StringComparison.Ordinal) || !Directory.Exists(root))
        {
            return;
        }

        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Directory.Delete(root, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException) when (attempt < 4)
            {
                Thread.Sleep(50);
            }
        }
    }

    private static string DifflineExe()
    {
        var baseDir = new DirectoryInfo(AppContext.BaseDirectory);
        string config = baseDir.Parent!.Name;
        string file = OperatingSystem.IsWindows() ? "diffline.exe" : "diffline";
        string exe = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "Diffline", "bin", config, "net10.0", file));
        Assert.True(File.Exists(exe), $"找不到 diffline 可执行文件：{exe}");
        return exe;
    }

    private static void AssertHumanFailure(CliResult r, int exit, string stderr)
    {
        Assert.Equal(exit, r.Exit);
        Assert.Equal("", r.StdOut);
        string expected = stderr.Replace(@"\", @"\\", StringComparison.Ordinal);
        Assert.StartsWith(expected, r.StdErr);
        string recovery=r.StdErr[expected.Length..];
        Assert.Single(recovery.Split('\n',StringSplitOptions.RemoveEmptyEntries));
        Assert.Matches("[\u4e00-\u9fff]",recovery);Assert.DoesNotContain("System.",recovery);
    }

    private static void AssertJsonFailure(CliResult r, int exit, string code, string message)
    {
        Assert.Equal(exit, r.Exit);
        Assert.Equal("", r.StdErr);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("diffline", env.GetProperty("tool").GetString());
        Assert.Equal("0.6.8", env.GetProperty("version").GetString());
        Assert.Equal("diffline", env.GetProperty("command").GetString());
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.Equal(code, env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(message, env.GetProperty("error").GetProperty("message").GetString());
    }

    private static void AssertJsonHunk(
        JsonElement hunk, string kind, int leftStart, int leftCount, int rightStart, int rightCount)
    {
        Assert.Equal(kind, hunk.GetProperty("kind").GetString());
        Assert.Equal(leftStart, hunk.GetProperty("left_start").GetInt32());
        Assert.Equal(leftCount, hunk.GetProperty("left_count").GetInt32());
        Assert.Equal(rightStart, hunk.GetProperty("right_start").GetInt32());
        Assert.Equal(rightCount, hunk.GetProperty("right_count").GetInt32());
    }
}

/// <summary>xUnit 2 在发现测试时写入 Skip，不用 xUnit 3 的动态跳过。</summary>
public sealed class WindowsOnlyFactAttribute : FactAttribute
{
    public WindowsOnlyFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Windows 拒绝的路径语法（保留设备名、非法字符、过长组件）只在 Windows 上验证";
        }
    }
}

/// <summary>仅 Linux 执行；其他平台 Skip。FIFO 不能在发现阶段直接 return，否则会被记成通过。</summary>
internal sealed class LinuxOnlyFactAttribute : FactAttribute
{
    public LinuxOnlyFactAttribute()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip = "需要 Linux 实跑 FIFO";
        }
    }
}

/// <summary>xUnit 2 在发现测试时写入 Skip，不用 xUnit 3 的动态跳过。</summary>
public sealed class UnixOnlyFactAttribute : FactAttribute
{
    public UnixOnlyFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "这些名字在 Windows 上不是普通文件；Unix 行为未在本机验证";
        }
    }
}

/// <summary>能制造读取拒绝时才运行。发现阶段探测，失败则把用例标成跳过。</summary>
public sealed class ReadDenialFactAttribute : FactAttribute
{
    private static readonly string? ProbeSkipReason = ReadDenial.Probe();

    public ReadDenialFactAttribute()
    {
        if (ProbeSkipReason is not null)
        {
            Skip = ProbeSkipReason;
        }
    }
}

/// <summary>文件符号链接可创建时才运行。发现阶段探测，失败则把用例标成跳过。</summary>
public sealed class FileSymlinkFactAttribute : FactAttribute
{
    private static readonly string? ProbeSkipReason = ProbeFileSymlink();

    public FileSymlinkFactAttribute()
    {
        if (ProbeSkipReason is not null)
        {
            Skip = ProbeSkipReason;
        }
    }

    private static string? ProbeFileSymlink()
    {
        string root = Path.Combine(Path.GetTempPath(), "diffline-symlink-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            string target = Path.Combine(root, "target.txt");
            File.WriteAllText(target, "x");
            string link = Path.Combine(root, "link.txt");
            File.CreateSymbolicLink(link, target);
            if ((File.GetAttributes(link) & FileAttributes.ReparsePoint) == 0)
            {
                return "文件符号链接已创建，但没有 ReparsePoint 属性";
            }

            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return $"本机无法创建文件符号链接（{e.GetType().Name}: {e.Message}）";
        }
        finally
        {
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch (IOException)
            {
            }
        }
    }
}

/// <summary>测试用的读取拒绝。Windows 用独占打开；Unix 去掉读权限。不改用户目录。</summary>
internal static class ReadDenial
{
    internal static string? Probe()
    {
        string root = Path.Combine(Path.GetTempPath(), "diffline-deny-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            string path = Path.Combine(root, "secret.txt");
            File.WriteAllText(path, "x");
            using IDisposable hold = Acquire(path);
            try
            {
                _ = File.ReadAllBytes(path);
                return OperatingSystem.IsWindows()
                    ? "本机对 FileShare.None 的文件仍能读出内容，无法制造读取拒绝"
                    : "去掉读权限后仍能读出内容（可能以特权用户运行），跳过读取拒绝";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return $"本机无法制造读取拒绝（{e.GetType().Name}: {e.Message}）";
        }
        finally
        {
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch (IOException)
            {
            }
        }
    }

    internal static IDisposable Acquire(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        }

        return new UnixModeHold(path);
    }

    [UnsupportedOSPlatform("windows")]
    private sealed class UnixModeHold : IDisposable
    {
        private readonly string _path;
        private readonly UnixFileMode _previous;

        internal UnixModeHold(string path)
        {
            _path = path;
            _previous = File.GetUnixFileMode(path);
            File.SetUnixFileMode(path, UnixFileMode.None);
        }

        public void Dispose() => File.SetUnixFileMode(_path, _previous);
    }
}
