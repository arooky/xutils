using System.Text;
using System.Text.Json;
using Newerx;

namespace Newerx.Tests;

/// <summary>
/// 命令级测试（conventions §6：覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// Console 重定向为进程级共享状态，全部用例经全局锁串行执行。
/// 文件系统时间是 I/O：确定性用例实建临时文件并 SetLastWriteTimeUtc。
/// </summary>
public partial class CliTests
{
    private static readonly Lock Gate = new();
    private static readonly TimeSpan MtimeGap = TimeSpan.FromSeconds(2);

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
        public string Root { get; } = Directory.CreateTempSubdirectory("newerx-test-").FullName;

        public string Write(string relative, string content = "x\n")
        {
            string path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            string? parent = Path.GetDirectoryName(path);
            if (parent is not null) Directory.CreateDirectory(parent);
            File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return path;
        }

        public void Dispose()
        {
            try { DeleteWithoutFollowing(Root); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>只删除重解析点自身，不跟随 junction / symlink 进入目标。</summary>
        private static void DeleteWithoutFollowing(string root)
        {
            if (!Directory.Exists(root))
            {
                return;
            }

            var pending = new Stack<string>();
            var dirs = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                string dir = pending.Pop();
                dirs.Push(dir);
                IEnumerable<string> children;
                try
                {
                    children = Directory.EnumerateFileSystemEntries(dir).ToList();
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (string child in children)
                {
                    FileAttributes attr;
                    try
                    {
                        attr = File.GetAttributes(child);
                    }
                    catch (IOException)
                    {
                        continue;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        continue;
                    }

                    if ((attr & FileAttributes.ReparsePoint) != 0)
                    {
                        if ((attr & FileAttributes.Directory) != 0)
                        {
                            Directory.Delete(child, recursive: false);
                        }
                        else
                        {
                            File.Delete(child);
                        }

                        continue;
                    }

                    if ((attr & FileAttributes.Directory) != 0)
                    {
                        pending.Push(child);
                    }
                    else
                    {
                        try { File.SetAttributes(child, FileAttributes.Normal); }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                        File.Delete(child);
                    }
                }
            }

            while (dirs.Count > 0)
            {
                try { Directory.Delete(dirs.Pop(), recursive: false); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static void SetUtc(string path, DateTime utc)
    {
        DateTime t = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
        {
            Directory.SetLastWriteTimeUtc(path, t);
            return;
        }

        File.SetLastWriteTimeUtc(path, t);
    }

    [Theory]
    [InlineData("-V")]
    [InlineData("--version")]
    public void Version_PrintsToolAndSemver(string flag)
    {
        CliResult r = Run(flag);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("newerx 0.4.0\n", r.StdOut);
    }

    [Theory]
    [InlineData("newerx samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp")]
    [InlineData("newerx --json samples/fixtures/tree/src/main.cpp samples/fixtures/tree/docs/README.md")]
    [InlineData("newerx --tolerance 1s samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp")]
    [InlineData("newerx samples/fixtures/tree/src samples/fixtures/tree/docs")]
    [InlineData("newerx --recursive samples/fixtures/tree/src samples/fixtures/tree/docs")]
    public void Help_ContainsExamples(string expectedExample)
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("newerx", r.StdOut);
        Assert.Contains("示例:", r.StdOut);
        Assert.Contains(expectedExample, r.StdOut);
    }

    [Fact]
    public void Help_ContainsExitCodeTable()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("退出码:", r.StdOut);
        Assert.Contains("0    第一参数 mtime 超出容差且新于第二", r.StdOut);
        Assert.Contains("1    第一参数更旧，或两路径 mtime 相同 / 落入容差", r.StdOut);
        Assert.Contains("2    用法错误", r.StdOut);
        Assert.Contains("3    输入无效（空路径 / 非普通文件或目录 / 重解析点 / 非法 duration / --recursive 不是两个目录）", r.StdOut);
        Assert.Contains("4    资源不存在", r.StdOut);
    }

    /// <summary>示例即契约：newerx samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp</summary>
    [Fact]
    public void Example_SameMainCpp_IsEqualExit1()
    {
        using var tmp = new TempDir();
        string relative = Path.Combine("samples", "fixtures", "tree", "src", "main.cpp");
        tmp.Write(relative.Replace('\\', '/'), "int main() { return 0; }\n");
        string arg = relative.Replace('\\', '/');
        CliResult r = RunInCwd(tmp.Root, "--no-color", arg, arg);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Matches(@"newer\s+equal", r.StdOut);
    }

    /// <summary>示例即契约：newerx --json samples/fixtures/tree/src/main.cpp samples/fixtures/tree/docs/README.md</summary>
    [Fact]
    public void Example_MainCppVsReadme_JsonShape()
    {
        using var tmp = new TempDir();
        tmp.Write("samples/fixtures/tree/src/main.cpp", "int main() { return 0; }\n");
        tmp.Write("samples/fixtures/tree/docs/README.md", "# 文档根（夹具占位）\n");
        string left = Path.Combine("samples", "fixtures", "tree", "src", "main.cpp").Replace('\\', '/');
        string right = Path.Combine("samples", "fixtures", "tree", "docs", "README.md").Replace('\\', '/');
        CliResult r = RunInCwd(tmp.Root, "--json", left, right);
        Assert.True(r.Exit is ExitCodes.Ok or ExitCodes.ResultNo);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("newerx", env.GetProperty("tool").GetString());
        Assert.Equal("0.4.0", env.GetProperty("version").GetString());
        Assert.Equal("newerx", env.GetProperty("command").GetString());
        JsonElement result = env.GetProperty("result");
        string? newer = result.GetProperty("newer").GetString();
        Assert.True(newer is "first" or "second" or "equal");
        Assert.False(string.IsNullOrEmpty(result.GetProperty("first_mtime").GetString()));
        Assert.False(string.IsNullOrEmpty(result.GetProperty("second_mtime").GetString()));
        Assert.EndsWith("Z", result.GetProperty("first_mtime").GetString());
    }

    [Fact]
    public void FirstNewer_Exit0_JsonOk()
    {
        using var tmp = new TempDir();
        string first = tmp.Write("first.txt");
        string second = tmp.Write("second.txt");
        DateTime baseUtc = new(2026, 9, 17, 5, 0, 0, DateTimeKind.Utc);
        SetUtc(second, baseUtc);
        SetUtc(first, baseUtc + MtimeGap);
        CliResult r = Run("--json", first, second);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.True(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
        Assert.Equal("first", env.GetProperty("result").GetProperty("newer").GetString());
    }

    [Fact]
    public void SecondNewer_Exit1_NotNewer()
    {
        using var tmp = new TempDir();
        string first = tmp.Write("first.txt");
        string second = tmp.Write("second.txt");
        DateTime baseUtc = new(2026, 9, 17, 5, 0, 0, DateTimeKind.Utc);
        SetUtc(first, baseUtc);
        SetUtc(second, baseUtc + MtimeGap);
        CliResult human = Run("--no-color", first, second);
        Assert.Equal(ExitCodes.ResultNo, human.Exit);
        Assert.Matches(@"newer\s+second", human.StdOut);

        CliResult json = Run("--json", first, second);
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("not_newer", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("second", env.GetProperty("result").GetProperty("newer").GetString());
    }

    [Fact]
    public void EqualMtime_Exit1_JsonEqual()
    {
        using var tmp = new TempDir();
        string first = tmp.Write("a.txt");
        string second = tmp.Write("b.txt");
        DateTime t = new(2026, 9, 17, 6, 0, 0, DateTimeKind.Utc);
        SetUtc(first, t);
        SetUtc(second, t);
        CliResult r = Run("--json", first, second);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("equal", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("equal", env.GetProperty("result").GetProperty("newer").GetString());
    }

    [Fact]
    public void Quiet_PrintsWinnerToken()
    {
        using var tmp = new TempDir();
        string first = tmp.Write("first.txt");
        string second = tmp.Write("second.txt");
        DateTime baseUtc = new(2026, 9, 17, 5, 0, 0, DateTimeKind.Utc);
        SetUtc(second, baseUtc);
        SetUtc(first, baseUtc + MtimeGap);
        CliResult r = Run("-q", first, second);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("first\n", r.StdOut);
    }

    [Fact]
    public void Quiet_Equal_PrintsEqual()
    {
        using var tmp = new TempDir();
        string a = tmp.Write("a.txt");
        CliResult r = Run("-q", a, a);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("equal\n", r.StdOut);
    }

    [Fact]
    public void JsonAndHuman_ShareNewer()
    {
        using var tmp = new TempDir();
        string first = tmp.Write("first.txt");
        string second = tmp.Write("second.txt");
        DateTime baseUtc = new(2026, 9, 17, 5, 0, 0, DateTimeKind.Utc);
        SetUtc(first, baseUtc);
        SetUtc(second, baseUtc + MtimeGap);
        CliResult human = Run("--no-color", first, second);
        Assert.Equal(ExitCodes.ResultNo, human.Exit);
        Assert.Matches(@"newer\s+second", human.StdOut);

        CliResult json = Run("--json", first, second);
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        Assert.Equal("second", Envelope(json.StdOut).GetProperty("result").GetProperty("newer").GetString());
    }

    [Fact]
    public void Verbose_ListsTicks()
    {
        using var tmp = new TempDir();
        string a = tmp.Write("a.txt");
        CliResult r = Run("-v", "--no-color", a, a);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Contains("first_ticks", r.StdOut);
        Assert.Contains("second_ticks", r.StdOut);
        Assert.Matches(@"newer\s+equal", r.StdOut);
    }

    [Fact]
    public void QuietWinsOverVerbose()
    {
        using var tmp = new TempDir();
        string a = tmp.Write("a.txt");
        CliResult r = Run("-q", "-v", a, a);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("equal\n", r.StdOut);
    }

    [Fact]
    public void WindowsSlash_Accepted()
    {
        using var tmp = new TempDir();
        tmp.Write("sub/note.txt");
        string mixed = tmp.Root.Replace('\\', '/') + "/sub/note.txt";
        CliResult r = Run("-q", mixed, mixed);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("equal\n", r.StdOut);
    }

    [Fact]
    public void MissingFile_Exit4()
    {
        using var tmp = new TempDir();
        string first = tmp.Write("first.txt");
        string missing = Path.Combine(tmp.Root, "no-such-newerx-file.txt");
        CliResult r = Run(first, missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Contains("does not exist", r.StdErr);
    }

    [Fact]
    public void MissingFile_JsonEnvelope()
    {
        using var tmp = new TempDir();
        string first = tmp.Write("first.txt");
        string missing = Path.Combine(tmp.Root, "no-such-newerx-file.txt");
        CliResult r = Run("--json", first, missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("not_found", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void SameDirectoryTwice_IsEqualExit1()
    {
        using var tmp = new TempDir();
        CliResult r = Run("-q", tmp.Root, tmp.Root);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("equal\n", r.StdOut);
    }

    /// <summary>
    /// 目录只比节点自身 mtime：子文件刻意更新，仍由目录节点决定赢家。
    /// 先写子项，最后再 SetLastWriteTimeUtc 目录节点（创建子项会刷新父目录时间）。
    /// </summary>
    [Fact]
    public void Directories_CompareNodeMtime_NotChildren()
    {
        using var tmp = new TempDir();
        string dirA = Path.Combine(tmp.Root, "dir-a");
        string dirB = Path.Combine(tmp.Root, "dir-b");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);
        string child = tmp.Write("dir-a/child.txt");
        DateTime baseUtc = new(2026, 9, 17, 5, 0, 0, DateTimeKind.Utc);
        SetUtc(child, baseUtc + TimeSpan.FromSeconds(10));
        SetUtc(dirA, baseUtc);
        SetUtc(dirB, baseUtc + MtimeGap);
        CliResult r = Run("--json", dirA, dirB);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("second", env.GetProperty("result").GetProperty("newer").GetString());
        Assert.Equal("not_newer", env.GetProperty("error").GetProperty("code").GetString());
        Assert.False(env.GetProperty("result").TryGetProperty("first_evidence_path", out _));
        Assert.False(env.GetProperty("result").TryGetProperty("second_evidence_path", out _));
    }

    [Fact]
    public void FileVsDirectory_Mixed_FirstNewer()
    {
        using var tmp = new TempDir();
        string file = tmp.Write("file.txt");
        string dir = Path.Combine(tmp.Root, "dir");
        Directory.CreateDirectory(dir);
        DateTime baseUtc = new(2026, 9, 17, 5, 0, 0, DateTimeKind.Utc);
        SetUtc(dir, baseUtc);
        SetUtc(file, baseUtc + MtimeGap);
        CliResult r = Run("--json", file, dir);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("first", Envelope(r.StdOut).GetProperty("result").GetProperty("newer").GetString());
    }

    [Fact]
    public void EmptyPath_Exit3()
    {
        using var tmp = new TempDir();
        string first = tmp.Write("first.txt");
        CliResult r = Run(first, "   ");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("path is empty", r.StdErr);
    }

    [Fact]
    public void UnknownFlag_Exit2()
    {
        CliResult r = Run("--no-such-flag");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("newerx:", r.StdErr);
    }

    [Fact]
    public void MissingSecond_Exit2()
    {
        using var tmp = new TempDir();
        string first = tmp.Write("first.txt");
        CliResult r = Run(first);
        Assert.Equal(ExitCodes.Usage, r.Exit);
    }

    [Fact]
    public void ExtraPath_Exit2()
    {
        using var tmp = new TempDir();
        string a = tmp.Write("a.txt");
        string b = tmp.Write("b.txt");
        string c = tmp.Write("c.txt");
        CliResult r = Run(a, b, c);
        Assert.Equal(ExitCodes.Usage, r.Exit);
    }

    /// <summary>示例即契约：newerx samples/fixtures/tree/src samples/fixtures/tree/docs</summary>
    [Fact]
    public void Example_SrcDirVsDocsDir_ComparesWithoutExit3()
    {
        using var tmp = new TempDir();
        tmp.Write("samples/fixtures/tree/src/main.cpp", "int main() { return 0; }\n");
        tmp.Write("samples/fixtures/tree/docs/README.md", "# 文档根（夹具占位）\n");
        string left = Path.Combine("samples", "fixtures", "tree", "src").Replace('\\', '/');
        string right = Path.Combine("samples", "fixtures", "tree", "docs").Replace('\\', '/');
        CliResult r = RunInCwd(tmp.Root, "--no-color", left, right);
        Assert.True(r.Exit is ExitCodes.Ok or ExitCodes.ResultNo);
        Assert.Matches(@"newer\s+(first|second|equal)", r.StdOut);
    }

    /// <summary>示例即契约：newerx --tolerance 1s samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp</summary>
    [Fact]
    public void Example_ToleranceSameMainCpp_IsEqualExit1()
    {
        using var tmp = new TempDir();
        string relative = Path.Combine("samples", "fixtures", "tree", "src", "main.cpp");
        tmp.Write(relative.Replace('\\', '/'), "int main() { return 0; }\n");
        string arg = relative.Replace('\\', '/');
        CliResult r = RunInCwd(tmp.Root, "--no-color", "--tolerance", "1s", arg, arg);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Matches(@"newer\s+equal", r.StdOut);
    }

    [Fact]
    public void ToleranceWithinGap_Exit1_Equal()
    {
        using var tmp = new TempDir();
        string first = tmp.Write("first.txt");
        string second = tmp.Write("second.txt");
        DateTime baseUtc = new(2026, 9, 17, 5, 0, 0, DateTimeKind.Utc);
        SetUtc(second, baseUtc);
        SetUtc(first, baseUtc + TimeSpan.FromMilliseconds(200));
        CliResult r = Run("--json", "--tolerance", "1s", first, second);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("equal", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("equal", env.GetProperty("result").GetProperty("newer").GetString());
        Assert.Equal("0.4.0", env.GetProperty("version").GetString());
    }

    [Fact]
    public void ToleranceBeyondGap_FirstNewer_Exit0()
    {
        using var tmp = new TempDir();
        string first = tmp.Write("first.txt");
        string second = tmp.Write("second.txt");
        DateTime baseUtc = new(2026, 9, 17, 5, 0, 0, DateTimeKind.Utc);
        SetUtc(second, baseUtc);
        SetUtc(first, baseUtc + MtimeGap);
        CliResult r = Run("--json", "--tolerance", "500ms", first, second);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.True(env.GetProperty("ok").GetBoolean());
        Assert.Equal("first", env.GetProperty("result").GetProperty("newer").GetString());
    }

    [Fact]
    public void InvalidDuration_Exit3_Json()
    {
        using var tmp = new TempDir();
        string first = tmp.Write("first.txt");
        string second = tmp.Write("second.txt");
        CliResult r = Run("--json", "--tolerance", "notaduration", first, second);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_duration", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void ToleranceSingleSegmentOverflow_Exit3_JsonEnvelope()
    {
        using var tmp = new TempDir();
        string first = tmp.Write("first.txt");
        string second = tmp.Write("second.txt");
        CliResult r = Run("--json", "--tolerance", new string('9', 300) + "s", first, second);
        AssertInvalidDurationEnvelope(r);
    }

    [Fact]
    public void ToleranceCumulativeOverflow_Exit3_JsonEnvelope()
    {
        using var tmp = new TempDir();
        string first = tmp.Write("first.txt");
        string second = tmp.Write("second.txt");
        CliResult r = Run("--json", "--tolerance", "600000000000s600000000000s", first, second);
        AssertInvalidDurationEnvelope(r);
    }

    private static void AssertInvalidDurationEnvelope(CliResult r)
    {
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(3, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("newerx", env.GetProperty("tool").GetString());
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_duration", env.GetProperty("error").GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(env.GetProperty("error").GetProperty("message").GetString()));
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void ToleranceMissingValue_Exit2()
    {
        CliResult r = Run("--tolerance");
        Assert.Equal(ExitCodes.Usage, r.Exit);
    }

    [Fact]
    public void ToleranceZeroExplicit_KeepsStrict()
    {
        using var tmp = new TempDir();
        string first = tmp.Write("first.txt");
        string second = tmp.Write("second.txt");
        DateTime baseUtc = new(2026, 9, 17, 5, 0, 0, DateTimeKind.Utc);
        SetUtc(second, baseUtc);
        SetUtc(first, baseUtc + TimeSpan.FromMilliseconds(200));
        CliResult r = Run("--json", "--tolerance", "0s", first, second);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("first", Envelope(r.StdOut).GetProperty("result").GetProperty("newer").GetString());
    }
}
