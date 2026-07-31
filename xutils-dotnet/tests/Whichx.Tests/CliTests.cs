using Whichx;

namespace Whichx.Tests;

/// <summary>平台特异用例的条件跳过：仅 Windows 生效（如 PATHEXT 语义）。</summary>
internal sealed class WindowsOnlyFactAttribute : FactAttribute
{
    public WindowsOnlyFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "仅 Windows：PATHEXT / 大小写不敏感语义";
        }
    }
}

/// <summary>平台特异用例的条件跳过：仅 Unix 生效（如执行权限位）。</summary>
internal sealed class UnixOnlyFactAttribute : FactAttribute
{
    public UnixOnlyFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "仅 Unix：执行权限位语义";
        }
    }
}

/// <summary>
/// 命令级测试（conventions §6：golden 断言覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// 通过 Console 重定向 + 进程环境变量替换在进程内调用 Program.Main；所有用例经全局锁串行执行。
/// 全部用例以临时目录构造假 PATH 环境，不依赖真实系统 PATH 内容。
/// </summary>
public class CliTests
{
    /// <summary>Console 重定向与环境变量均为进程级共享状态，必须串行。</summary>
    private static readonly Lock Gate = new();

    private sealed record CliResult(int Exit, string StdOut, string StdErr);

    /// <summary>
    /// 进程内运行 whichx：先替换 PATH / PATHEXT（null 表示删除该变量），运行后恢复；
    /// stdout/stderr 的换行统一为 \n 便于 golden 比较。
    /// </summary>
    private static CliResult Run(string? stdin, string? path, string? pathExt, params string[] args)
    {
        lock (Gate)
        {
            string? oldPath = Environment.GetEnvironmentVariable("PATH");
            string? oldPathExt = Environment.GetEnvironmentVariable("PATHEXT");
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            TextReader oldIn = Console.In;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
                Environment.SetEnvironmentVariable("PATH", path);
                Environment.SetEnvironmentVariable("PATHEXT", pathExt);
                Console.SetOut(outWriter);
                Console.SetError(errWriter);
                if (stdin is not null)
                {
                    Console.SetIn(new StringReader(stdin));
                }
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
                Console.SetIn(oldIn);
                Environment.SetEnvironmentVariable("PATH", oldPath);
                Environment.SetEnvironmentVariable("PATHEXT", oldPathExt);
            }
        }
    }

    /// <summary>临时目录构造的假 PATH 环境（含假可执行文件），用后即删。</summary>
    private sealed class TempPath : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("whichx-test-").FullName;

        /// <summary>创建子目录并返回全路径。</summary>
        public string Dir(string name)
        {
            string dir = Path.Combine(Root, name);
            Directory.CreateDirectory(dir);
            return dir;
        }

        /// <summary>创建假可执行文件（Unix 上附加执行权限位），返回全路径。</summary>
        public static string Exe(string dir, string fileName)
        {
            string fullPath = Path.Combine(dir, fileName);
            File.WriteAllText(fullPath, "");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(fullPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            return fullPath;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>平台可执行文件名（Windows 追加 .exe；测试统一声明小写 PATHEXT 以对齐词法拼接输出）。</summary>
    private static string ExeName(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    /// <summary>测试用 PATHEXT 声明（小写，使词法拼接输出与创建的文件名逐字一致）。</summary>
    private const string TestPathExt = ".com;.exe";

    /// <summary>以平台分隔符拼接 PATH。</summary>
    private static string JoinPath(params string[] dirs) => string.Join(Path.PathSeparator, dirs);

    /// <summary>JSON 字符串值中的反斜杠转义。</summary>
    private static string J(string s) => s.Replace("\\", "\\\\");

    // ---- -V/--version（conventions §1.2：<tool> <semver>） ----

    [Theory]
    [InlineData("-V")]
    [InlineData("--version")]
    public void Version_PrintsToolAndSemver(string flag)
    {
        CliResult r = Run(null, null, null, flag);
        Assert.Equal(0, r.Exit);
        Assert.Equal("whichx 0.3.0\n", r.StdOut);
    }

    // ---- --help：示例段与退出码表（conventions §1.3 / §2） ----

    [Theory]
    [InlineData(new[] { "--help" }, "whichx resolve dotnet          # → Selected / Candidates / PATH precedence 三段报告")]
    [InlineData(new[] { "resolve", "--help" }, "whichx resolve dotnet -q       # → 仅输出 C:\\Program Files\\dotnet\\dotnet.exe（传统 which 形态）")]
    [InlineData(new[] { "resolve", "--help" }, "cat tools.txt | whichx resolve - --json         # 每行一个 JSON 对象（JSONL）")]
    [InlineData(new[] { "path", "--help" }, "whichx path --duplicates --json")]
    public void Help_ContainsExamplesAndExitCodeTable(string[] args, string expectedExample)
    {
        CliResult r = Run(null, null, null, args);
        Assert.Equal(0, r.Exit);
        Assert.Contains("示例:", r.StdOut);
        Assert.Contains(expectedExample, r.StdOut);
        Assert.Contains("退出码:", r.StdOut);
        Assert.Contains("2   用法错误", r.StdOut);
    }

    // ---- resolve：--help 示例即契约（示例 1-3，设计文档 §2.2） ----

    [Fact]
    public void ResolveExample1_ThreeSectionReportGolden()
    {
        // "whichx resolve dotnet"：Selected / Candidates / PATH precedence 三段报告
        using var temp = new TempPath();
        string d1 = temp.Dir("dotnet-home");
        string d2 = temp.Dir("shims");
        string p1 = TempPath.Exe(d1, ExeName("dotnet"));
        string p2 = TempPath.Exe(d2, ExeName("dotnet"));
        CliResult r = Run(null, JoinPath(d1, d2), TestPathExt, "resolve", "dotnet");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $"Command: dotnet\n\nSelected:\n  {p1}\n\nCandidates:\n  1. {p1}\n  2. {p2}\n\n" +
            $"PATH precedence:\n  [01] {d1}\n  [02] {d2}\n",
            r.StdOut);
    }

    [Fact]
    public void ResolveExample2_QuietPrintsSelectedOnly()
    {
        // "whichx resolve dotnet -q"：传统 which 形态
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("dotnet"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "dotnet", "-q");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p1}\n", r.StdOut);
    }

    [Fact]
    public void ResolveExample3_JsonEnvelopeGolden()
    {
        // "whichx resolve git --json"：标准 envelope（设计文档 §4.1）
        using var temp = new TempPath();
        string d1 = temp.Dir("git-bin");
        string p1 = TempPath.Exe(d1, ExeName("git"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "git", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $$"""{"tool":"whichx","version":"0.3.0","command":"resolve","ok":true,"result":{"command":"git","selected":"{{J(p1)}}","candidates":[{"path":"{{J(p1)}}","directory":"{{J(d1)}}","path_index":1}]},"error":null}""" + "\n",
            r.StdOut);
    }

    // ---- resolve：未命中与非法命令名（退出码 1 / 3，设计文档 §2.2 / §4.1） ----

    [Fact]
    public void Resolve_NotFound_HumanTrack_Exit1()
    {
        using var temp = new TempPath();
        CliResult r = Run(null, JoinPath(temp.Dir("empty")), TestPathExt,
            "resolve", "nosuchtool", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Equal("whichx: command 'nosuchtool' not found in PATH\n", r.StdErr);
    }

    [Fact]
    public void Resolve_NotFound_JsonTrack_ResultKeptGolden()
    {
        // 定稿决策：not_found 时 result 不置 null（selected=null、candidates=[]）
        using var temp = new TempPath();
        CliResult r = Run(null, JoinPath(temp.Dir("empty")), TestPathExt,
            "resolve", "nosuchtool", "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal(
            """{"tool":"whichx","version":"0.3.0","command":"resolve","ok":false,"result":{"command":"nosuchtool","selected":null,"candidates":[]},"error":{"code":"not_found","message":"command 'nosuchtool' not found in PATH"}}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void Resolve_InvalidName_JsonTrack_Exit3_MessagePerDesignDoc()
    {
        // 设计文档 §4.1 出错示例二逐字对齐（result 为 null——本例操作未执行）
        using var temp = new TempPath();
        CliResult r = Run(null, JoinPath(temp.Dir("bin")), TestPathExt,
            "resolve", "bin/dotnet", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(
            """{"tool":"whichx","version":"0.3.0","command":"resolve","ok":false,"result":null,"error":{"code":"invalid_command_name","message":"command name must not contain path separators: 'bin/dotnet'"}}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void Resolve_InvalidName_HumanTrack_Exit3()
    {
        using var temp = new TempPath();
        CliResult r = Run(null, JoinPath(temp.Dir("bin")), TestPathExt,
            "resolve", @"bin\dotnet", "--no-color");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Equal("whichx: command name must not contain path separators: 'bin\\dotnet'\n", r.StdErr);
    }

    // ---- resolve：stdin 批处理（--help 示例 4/5，设计文档 §2.4） ----

    [Fact]
    public void ResolveExample4_StdinBatch_HumanCompactLines()
    {
        // "... | whichx resolve -"：每行紧凑单行形态 <command> -> <selected>
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string pa = TempPath.Exe(d1, ExeName("alfa"));
        string pb = TempPath.Exe(d1, ExeName("bravo"));
        CliResult r = Run("alfa\nbravo\n", JoinPath(d1), TestPathExt, "resolve", "-");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"alfa -> {pa}\nbravo -> {pb}\n", r.StdOut);
    }

    [Fact]
    public void ResolveExample5_StdinBatch_JsonlGolden()
    {
        // "... | whichx resolve - --json"：JSONL，每行一个完整 result 对象，不带外层 envelope
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string pa = TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run("alfa\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $$"""{"command":"alfa","selected":"{{J(pa)}}","candidates":[{"path":"{{J(pa)}}","directory":"{{J(d1)}}","path_index":1}]}""" + "\n",
            r.StdOut);
        Assert.DoesNotContain("\"tool\"", r.StdOut);
    }

    [Fact]
    public void StdinBatch_Jsonl_NotFoundLineHasNullSelectedEmptyCandidates()
    {
        // 未命中行 selected=null、candidates=[]，仍输出 JSONL 行；退出码取最大值 → 1
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string pa = TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run("alfa\nnosuch\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal(
            $$"""{"command":"alfa","selected":"{{J(pa)}}","candidates":[{"path":"{{J(pa)}}","directory":"{{J(d1)}}","path_index":1}]}""" + "\n" +
            """{"command":"nosuch","selected":null,"candidates":[]}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void StdinBatch_Mixed_HumanTrack_WorstExitCodeAndContinues()
    {
        // 未命中（1）与名称非法（3）行错误写 stderr 并继续；最终退出码 = max = 3
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string pa = TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run("nosuch\nbad/name\nalfa\n", JoinPath(d1), TestPathExt,
            "resolve", "-", "--no-color");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal($"alfa -> {pa}\n", r.StdOut);
        Assert.Equal(
            "whichx: nosuch: command 'nosuch' not found in PATH\n" +
            "whichx: bad/name: command name must not contain path separators: 'bad/name'\n",
            r.StdErr);
    }

    [Fact]
    public void StdinBatch_Quiet_PrintsSelectedOnly()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string pa = TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run("alfa\n", JoinPath(d1), TestPathExt, "resolve", "-", "-q");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{pa}\n", r.StdOut);
    }

    [Fact]
    public void StdinBatch_Json_InvalidNameLine_KeepsOneLinePerInputGolden()
    {
        // JSONL 契约：名称非法行同样输出一行（附 error 对象），错误不另写 stderr；退出码取最大 → 3
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string pa = TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run("alfa\nbad/name\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(
            $$"""{"command":"alfa","selected":"{{J(pa)}}","candidates":[{"path":"{{J(pa)}}","directory":"{{J(d1)}}","path_index":1}]}""" + "\n" +
            """{"command":"bad/name","selected":null,"candidates":[],"error":{"code":"invalid_command_name","message":"command name must not contain path separators: 'bad/name'"}}""" + "\n",
            r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void StdinBatch_BlankAndWhitespaceLines_SkippedInBothTracks()
    {
        // 空行与全空白行跳过：不产生输出、不计入退出码（设计文档 §2.4）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string pa = TempPath.Exe(d1, ExeName("alfa"));
        CliResult human = Run("alfa\n\n   \n", JoinPath(d1), TestPathExt, "resolve", "-");
        Assert.Equal(0, human.Exit);
        Assert.Equal($"alfa -> {pa}\n", human.StdOut);
        Assert.Equal("", human.StdErr);

        CliResult json = Run("\nalfa\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json");
        Assert.Equal(0, json.Exit);
        Assert.Equal(
            $$"""{"command":"alfa","selected":"{{J(pa)}}","candidates":[{"path":"{{J(pa)}}","directory":"{{J(d1)}}","path_index":1}]}""" + "\n",
            json.StdOut);
    }

    // ---- path：--help 示例即契约（示例 1-3，设计文档 §2.2） ----

    [Fact]
    public void PathExample1_FullReportGolden_ProblemsExit1()
    {
        // "whichx path"：全量报告；存在问题时按严重性分组（v0.3，设计文档 §2.5），发现问题 → 退出码 1
        using var temp = new TempPath();
        string d1 = temp.Dir("sys");
        string gone = Path.Combine(temp.Root, "old-tools");
        string dup = d1 + Path.DirectorySeparatorChar;   // 尾分隔符变体 → duplicate of [01]
        CliResult r = Run(null, JoinPath(d1, gone, dup), TestPathExt, "path", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        int width = Math.Max(d1.Length, Math.Max(gone.Length, dup.Length));
        Assert.Equal(
            $"Missing:\n[02] {gone.PadRight(width + 2)}missing\n\n" +
            $"Duplicates:\n[03] {dup.PadRight(width + 2)}duplicate of [01]\n\n" +
            $"OK:\n[01] {d1}\n",
            r.StdOut);
        Assert.Equal("2 problems: 1 missing, 1 duplicate\n", r.StdErr);
    }

    [Fact]
    public void Path_NoProblems_Exit0()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        CliResult r = Run(null, JoinPath(d1, d2), TestPathExt, "path", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"[01] {d1}\n[02] {d2}\n", r.StdOut);
        Assert.Equal("no problems\n", r.StdErr);
    }

    [Fact]
    public void PathExample2_MissingOnly_FiltersEntries()
    {
        // "whichx path --missing"：仅列不存在的目录；发现任意缺失 → 退出码 1
        using var temp = new TempPath();
        string d1 = temp.Dir("ok");
        string gone = Path.Combine(temp.Root, "gone");
        CliResult r = Run(null, JoinPath(d1, gone), TestPathExt, "path", "--missing", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal($"[02] {gone.PadRight(gone.Length + 2)}missing\n", r.StdOut);
    }

    [Fact]
    public void PathExample3_DuplicatesJson_FilteredEntriesFullCountsGolden()
    {
        // "whichx path --duplicates --json"：entries 过滤、计数恒为全量（设计文档 §4.2）
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string gone = Path.Combine(temp.Root, "gone");
        string dup = d1 + Path.DirectorySeparatorChar;
        CliResult r = Run(null, JoinPath(d1, gone, dup), TestPathExt, "path", "--duplicates", "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        string sep = OperatingSystem.IsWindows() ? ";" : ":";
        Assert.Equal(
            $$"""{"tool":"whichx","version":"0.3.0","command":"path","ok":true,"result":{"separator":"{{sep}}","entries":[{"index":3,"directory":"{{J(dup)}}","exists":true,"duplicate_of":1}],"missing_count":1,"duplicate_count":1},"error":null}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void Path_BothFlags_UnionFilter()
    {
        // 两 flag 同时给出：过滤条件取并集（设计文档 §2.2）
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string gone = Path.Combine(temp.Root, "gone");
        string dup = d1 + Path.DirectorySeparatorChar;
        CliResult r = Run(null, JoinPath(d1, gone, dup), TestPathExt,
            "path", "--missing", "--duplicates", "-q");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal($"{gone}\n{dup}\n", r.StdOut);
    }

    [Fact]
    public void Path_Quiet_OnlyDirectoriesNoStats()
    {
        // -q：仅目录路径本身（无序号与标注），统计行抑制；存在问题也不分组（v0.3 交互不变）
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string gone = Path.Combine(temp.Root, "gone");
        CliResult r = Run(null, JoinPath(d1, gone), TestPathExt, "path", "-q");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal($"{d1}\n{gone}\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    // ---- path 分组报告补充场景（设计文档 §2.5，v0.3） ----

    [Fact]
    public void PathGrouped_MixedWithRelativeEntry_FullGolden()
    {
        // missing + duplicate + 相对项混合：四组全呈现，组内 PATH 原序，对齐宽度按全部条目统一
        using var temp = new TempPath();
        string d1 = temp.Dir("sys");
        string gone = Path.Combine(temp.Root, "old-tools");
        string dup = d1 + Path.DirectorySeparatorChar;
        CliResult r = Run(null, JoinPath(d1, gone, dup, "."), TestPathExt, "path", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        int width = Math.Max(d1.Length, Math.Max(gone.Length, dup.Length));
        Assert.Equal(
            $"Missing:\n[02] {gone.PadRight(width + 2)}missing\n\n" +
            $"Duplicates:\n[03] {dup.PadRight(width + 2)}duplicate of [01]\n\n" +
            $"Notes:\n[04] {".".PadRight(width + 2)}relative entry\n\n" +
            $"OK:\n[01] {d1}\n",
            r.StdOut);
        // 相对项不计入 problems 统计与退出码
        Assert.Equal("2 problems: 1 missing, 1 duplicate\n", r.StdErr);
    }

    [Fact]
    public void PathGrouped_MissingAndDuplicateSameEntry_HighestSeverityGroupKeepsFullAnnotation()
    {
        // 同时 missing + duplicate 的条目归最高严重性组（Missing:），行内保留完整逗号并列标注
        using var temp = new TempPath();
        string gone = Path.Combine(temp.Root, "gone");
        CliResult r = Run(null, JoinPath(gone, gone), TestPathExt, "path", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        int width = gone.Length;
        Assert.Equal(
            $"Missing:\n[01] {gone.PadRight(width + 2)}missing\n" +
            $"[02] {gone.PadRight(width + 2)}missing, duplicate of [01]\n",
            r.StdOut);
        Assert.Equal("3 problems: 2 missing, 1 duplicate\n", r.StdErr);
    }

    [Fact]
    public void PathGrouped_RelativeEntryOnly_NoProblem_KeepsFlatForm()
    {
        // 仅相对项、无 missing/duplicate：不分组，保持 v0.1/v0.2 平铺形态零变化
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        CliResult r = Run(null, JoinPath(d1, "."), TestPathExt, "path", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"[01] {d1}\n[02] .\n", r.StdOut);
        Assert.Equal("no problems\n", r.StdErr);
    }

    [Fact]
    public void PathGrouped_Json_EntriesKeepPathOrderGolden()
    {
        // --json 轨字节级不变锁定：分组只是渲染层重排，entries 恒为 PATH 原序（设计文档 §4.2）
        using var temp = new TempPath();
        string d1 = temp.Dir("sys");
        string gone = Path.Combine(temp.Root, "old-tools");
        string dup = d1 + Path.DirectorySeparatorChar;
        CliResult r = Run(null, JoinPath(d1, gone, dup), TestPathExt, "path", "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        string sep = OperatingSystem.IsWindows() ? ";" : ":";
        Assert.Equal(
            $$"""{"tool":"whichx","version":"0.3.0","command":"path","ok":true,"result":{"separator":"{{sep}}","entries":[{"index":1,"directory":"{{J(d1)}}","exists":true,"duplicate_of":null},{"index":2,"directory":"{{J(gone)}}","exists":false,"duplicate_of":null},{"index":3,"directory":"{{J(dup)}}","exists":true,"duplicate_of":1}],"missing_count":1,"duplicate_count":1},"error":null}""" + "\n",
            r.StdOut);
    }

    // ---- PATH 未设置（设计文档 §2.2） ----

    [Fact]
    public void PathUnset_Resolve_TreatedAsNotFound_Exit1()
    {
        CliResult r = Run(null, null, TestPathExt, "resolve", "anything", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Contains("not found in PATH", r.StdErr);
    }

    [Fact]
    public void PathUnset_PathCommand_EmptyReportExit0WithWarning()
    {
        // PATH 未设置 → 空清单、计数为 0、退出码 0，stderr 警告
        CliResult r = Run(null, null, TestPathExt, "path", "--json", "--no-color");
        Assert.Equal(0, r.Exit);
        string sep = OperatingSystem.IsWindows() ? ";" : ":";
        Assert.Equal(
            $$"""{"tool":"whichx","version":"0.3.0","command":"path","ok":true,"result":{"separator":"{{sep}}","entries":[],"missing_count":0,"duplicate_count":0},"error":null}""" + "\n",
            r.StdOut);
        Assert.Contains("PATH 未设置或为空", r.StdErr);
    }

    // ---- 退出码 2：用法错误 ----

    [Theory]
    [InlineData("unknown-cmd")]                  // 未知子命令
    [InlineData("resolve")]                      // 缺少必需参数
    public void UsageErrors_Exit2(params string[] args)
    {
        CliResult r = Run(null, null, null, args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("whichx:", r.StdErr);
    }

    [Fact]
    public void BareInvocation_Exit2()
    {
        CliResult r = Run(null, null, null);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("缺少子命令", r.StdErr);
    }

    [Fact]
    public void NoColor_UsageError_StderrHasNoAnsi()
    {
        // 解析错误路径同样尊重 --no-color：stderr 无 ANSI 转义序列（前缀为素色 "whichx:"）
        CliResult r = Run(null, null, null, "resolve", "--no-color");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.DoesNotContain("\e[", r.StdErr);
        Assert.StartsWith("whichx: ", r.StdErr);
    }

    // ---- 平台特异用例（设计文档 §5；条件跳过保证 Windows 全绿） ----

    [WindowsOnlyFact]
    public void Windows_PathExtDeclaredOrder_DecidesSameDirPrecedence()
    {
        // 同目录内 tool.cmd 与 tool.exe 并存：候选次序严格按 PATHEXT 声明序（词法拼接保留声明大小写）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, "tool.cmd");
        TempPath.Exe(d1, "tool.exe");
        CliResult first = Run(null, JoinPath(d1), ".CMD;.EXE", "resolve", "tool", "-q");
        Assert.Equal(Path.Combine(d1, "tool.CMD"), first.StdOut.TrimEnd('\n'));
        CliResult reversed = Run(null, JoinPath(d1), ".exe;.cmd", "resolve", "tool", "-q");
        Assert.Equal(Path.Combine(d1, "tool.exe"), reversed.StdOut.TrimEnd('\n'));
    }

    [WindowsOnlyFact]
    public void Windows_CaseInsensitiveHit()
    {
        // 文件名大小写不敏感命中；输出为词法拼接（不还原真实大小写 MyTool.EXE）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, "MyTool.EXE");
        CliResult r = Run(null, JoinPath(d1), ".exe", "resolve", "mytool", "-q");
        Assert.Equal(0, r.Exit);
        Assert.Equal(Path.Combine(d1, "mytool.exe") + "\n", r.StdOut);
    }

    [WindowsOnlyFact]
    public void Windows_QuotedPathEntry_Resolved()
    {
        // 引号包裹的 PATH 目录项按 Windows PATH 语义剥离后正常参与搜索
        using var temp = new TempPath();
        string d1 = temp.Dir("quoted bin");
        string p1 = TempPath.Exe(d1, "tool.exe");
        CliResult r = Run(null, $"\"{d1}\"", TestPathExt, "resolve", "tool", "-q");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p1}\n", r.StdOut);
    }

    // ---- 环境变量占位符展开（设计文档 §2.2：resolve 先展开再探测，path 显示保留原样） ----

    /// <summary>在临时环境变量作用域内运行（用后恢复），供 %VAR% 展开用例构造占位符。</summary>
    private static CliResult RunWithVar(string varName, string varValue, string? stdin, string? path, string? pathExt, params string[] args)
    {
        Environment.SetEnvironmentVariable(varName, varValue);
        try
        {
            return Run(stdin, path, pathExt, args);
        }
        finally
        {
            Environment.SetEnvironmentVariable(varName, null);
        }
    }

    [WindowsOnlyFact]
    public void Windows_PathEntryWithPlaceholder_ResolveExpandsBeforeProbing()
    {
        // PATH 条目为 %VAR% 占位符：先展开再探测，输出为展开后目录的词法拼接
        using var temp = new TempPath();
        string d1 = temp.Dir("expanded bin");
        string p1 = TempPath.Exe(d1, "tool.exe");
        CliResult r = RunWithVar("WHICHX_TEST_ROOT", d1,
            null, "%WHICHX_TEST_ROOT%", TestPathExt, "resolve", "tool", "-q");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p1}\n", r.StdOut);
    }

    [WindowsOnlyFact]
    public void Windows_PathEntryWithPlaceholder_VerboseHintsExpansion()
    {
        // -v 时 stderr 提示展开项数（设计文档 §2.2）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, "tool.exe");
        CliResult r = RunWithVar("WHICHX_TEST_ROOT", d1,
            null, "%WHICHX_TEST_ROOT%", TestPathExt, "resolve", "tool", "-v", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains("1 个 PATH 目录项含环境变量占位符，已按展开后的目录探测", r.StdErr);
    }

    [WindowsOnlyFact]
    public void Windows_PathEntryWithPlaceholder_PathReportKeepsRawProbesExpanded()
    {
        // path 诊断：显示保留原样占位符，存在性按展开后目录探测 → 不误报 missing
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        CliResult r = RunWithVar("WHICHX_TEST_ROOT", d1,
            null, "%WHICHX_TEST_ROOT%", TestPathExt, "path", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Equal("[01] %WHICHX_TEST_ROOT%\n", r.StdOut);
        Assert.Equal("no problems\n", r.StdErr);
    }

    [WindowsOnlyFact]
    public void Windows_UndefinedPlaceholder_KeptLiteralAndSkipped()
    {
        // 未定义的变量保持字面原样 → 目录不存在，静默跳过 → 未命中
        using var temp = new TempPath();
        CliResult r = Run(null, "%WHICHX_UNDEFINED_VAR%", TestPathExt, "resolve", "tool", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Contains("not found in PATH", r.StdErr);
    }

    [UnixOnlyFact]
    public void Unix_FileWithoutExecuteBit_NotFound()
    {
        // 无 x 位的同名文件不列入候选（设计文档 §5 Unix）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string plain = Path.Combine(d1, "tool");
        File.WriteAllText(plain, "");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(plain, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        CliResult r = Run(null, JoinPath(d1), null, "resolve", "tool", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
    }

    [UnixOnlyFact]
    public void Unix_FileWithExecuteBit_Found()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, "tool");
        CliResult r = Run(null, JoinPath(d1), null, "resolve", "tool", "-q");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p1}\n", r.StdOut);
    }

    // ---- Unicode 路径（设计文档 §5 编码） ----

    [Fact]
    public void Resolve_UnicodeDirectory_JsonNotEscaped()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("工具 目录");
        TempPath.Exe(d1, ExeName("检查器"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "检查器", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Contains("工具 目录", r.StdOut);   // UnsafeRelaxedJsonEscaping：中文不转义为 \uXXXX
        Assert.Contains("检查器", r.StdOut);
    }

    // ---- -v/--verbose 与 -q/--quiet ----

    [Fact]
    public void Verbose_WritesNoteToStderr_ResultStaysOnStdout()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "alfa", "-v", "-q");
        // -q 抑制 verbose 说明（conventions §3.1）
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p1}\n", r.StdOut);
        Assert.Equal("", r.StdErr);

        CliResult verbose = Run(null, JoinPath(d1), TestPathExt, "resolve", "alfa", "-v");
        Assert.Equal(0, verbose.Exit);
        Assert.Contains("PATH 含 1 个目录项", verbose.StdErr);
        // 级别 1 不输出逐目录探测说明（那是级别 ≥2 的内容）
        Assert.DoesNotContain("探测 [", verbose.StdErr);
    }

    [Fact]
    public void VerboseLevel2_ResolveAddsPerDirectoryProbeTrace()
    {
        // -vv（叠加写法）：级别 ≥2 追加逐目录探测说明，不存在目录标注跳过（设计文档 §2.1）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string gone = Path.Combine(temp.Root, "gone");
        TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run(null, JoinPath(d1, gone), TestPathExt, "resolve", "alfa", "-vv", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains("PATH 含 2 个目录项", r.StdErr);
        Assert.Contains($"探测 [01] {d1}", r.StdErr);
        Assert.Contains($"探测 [02] {gone}（不存在，跳过）", r.StdErr);
    }

    [Fact]
    public void VerboseLevel2_SeparateTokens_SameAsBundled()
    {
        // "-v -v" 与 "-vv" 等价（计数型，级别 = 出现次数）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "alfa", "-v", "-v", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains($"探测 [01] {d1}", r.StdErr);
    }

    [Fact]
    public void PathVerbose_RelativeEntryHintOnStderr()
    {
        // PATH 含相对目录项 "."：path -v 时 stderr 提示按当前工作目录解释（设计文档 §2.2）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        CliResult r = Run(null, JoinPath(d1, "."), TestPathExt, "path", "-v", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"[01] {d1}\n[02] .\n", r.StdOut);
        Assert.Contains("PATH 第 [02] 项 '.' 为相对目录项，按当前工作目录解释", r.StdErr);
        Assert.Contains("no problems", r.StdErr);
    }

    [Fact]
    public void ResolveVerbose_RelativeEntryHintOnStderr()
    {
        // resolve 同样提示相对目录项（与 path 共用同一提示逻辑）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run(null, JoinPath(".", d1), TestPathExt, "resolve", "alfa", "-v", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains("PATH 第 [01] 项 '.' 为相对目录项，按当前工作目录解释", r.StdErr);
    }

    // ---- --env 环境快照替换（设计文档 §2.3，v0.2） ----

    /// <summary>在临时目录写入快照文件，返回全路径。</summary>
    private static string Snapshot(TempPath temp, string json)
    {
        string file = Path.Combine(temp.Root, "snapshot.json");
        File.WriteAllText(file, json);
        return file;
    }

    [Fact]
    public void ResolveEnv_SnapshotReplacesCurrentPath()
    {
        // 快照的 path 替代当前环境：命中快照目录而非进程 PATH 目录
        using var temp = new TempPath();
        string current = temp.Dir("current");
        string snapDir = temp.Dir("snapshot");
        TempPath.Exe(current, ExeName("tool"));
        string p2 = TempPath.Exe(snapDir, ExeName("tool"));
        string file = Snapshot(temp, $$"""{ "path": "{{J(snapDir)}}" }""");
        CliResult r = Run(null, JoinPath(current), TestPathExt, "resolve", "tool", "-q", "--env", file);
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p2}\n", r.StdOut);
    }

    [Fact]
    public void PathEnv_DiagnosesSnapshotEntries()
    {
        // path --env：诊断快照中的 PATH 而非当前环境（设计文档 §2.3：两子命令均接受）
        using var temp = new TempPath();
        string current = temp.Dir("current");
        string snapDir = temp.Dir("snapshot");
        CliResult r = Run(null, JoinPath(current), TestPathExt, "path", "-q", "--env",
            Snapshot(temp, $$"""{ "path": "{{J(snapDir)}}" }"""));
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{snapDir}\n", r.StdOut);
    }

    [WindowsOnlyFact]
    public void ResolveEnv_SnapshotPathextReplacesCurrent()
    {
        // 快照的 pathext 同样替代：进程 PATHEXT 为 .exe，快照声明 .cmd → 命中 tool.cmd
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, "tool.cmd");
        string file = Snapshot(temp, $$"""{ "path": "{{J(d1)}}", "pathext": ".cmd" }""");
        CliResult r = Run(null, JoinPath(d1), ".exe", "resolve", "tool", "-q", "--env", file);
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p1}\n", r.StdOut);
    }

    [Fact]
    public void ResolveEnv_FileNotFound_Exit4_JsonGolden()
    {
        // 快照文件不存在 → env_file_not_found，退出码 4（设计文档 §2.3 / §3）
        using var temp = new TempPath();
        string missing = Path.Combine(temp.Root, "no-such.json");
        CliResult r = Run(null, null, TestPathExt, "resolve", "tool", "--json", "--env", missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal(
            $$$"""{"tool":"whichx","version":"0.3.0","command":"resolve","ok":false,"result":null,"error":{"code":"env_file_not_found","message":"env snapshot file not found: '{{{J(missing)}}}'"}}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void ResolveEnv_FileNotFound_HumanTrack_StderrExit4()
    {
        using var temp = new TempPath();
        string missing = Path.Combine(temp.Root, "no-such.json");
        CliResult r = Run(null, null, TestPathExt, "resolve", "tool", "--no-color", "--env", missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("env snapshot file not found", r.StdErr);
    }

    [Fact]
    public void ResolveEnv_InvalidJson_Exit3()
    {
        // 快照非 JSON → invalid_env_file，退出码 3
        using var temp = new TempPath();
        string file = Snapshot(temp, "not json");
        CliResult r = Run(null, null, TestPathExt, "resolve", "tool", "--json", "--env", file);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("\"code\":\"invalid_env_file\"", r.StdOut);
        Assert.Contains("not valid JSON", r.StdOut);
    }

    [Fact]
    public void PathEnv_MissingPathField_Exit3()
    {
        // 缺 path 字段 → invalid_env_file，退出码 3（path 子命令同样生效）
        using var temp = new TempPath();
        string file = Snapshot(temp, """{ "pathext": ".EXE" }""");
        CliResult r = Run(null, null, TestPathExt, "path", "--no-color", "--env", file);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("missing 'path' field", r.StdErr);
    }

    [Fact]
    public void PathEnv_FileNotFound_Exit4_JsonGolden()
    {
        // path --env 快照文件不存在 → env_file_not_found，退出码 4（与 resolve 同一错误出口，设计文档 §2.3 / §3）
        using var temp = new TempPath();
        string missing = Path.Combine(temp.Root, "no-such.json");
        CliResult r = Run(null, null, TestPathExt, "path", "--json", "--env", missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal(
            $$$"""{"tool":"whichx","version":"0.3.0","command":"path","ok":false,"result":null,"error":{"code":"env_file_not_found","message":"env snapshot file not found: '{{{J(missing)}}}'"}}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void PathEnv_FileNotFound_HumanTrack_StderrExit4()
    {
        using var temp = new TempPath();
        string missing = Path.Combine(temp.Root, "no-such.json");
        CliResult r = Run(null, null, TestPathExt, "path", "--no-color", "--env", missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("env snapshot file not found", r.StdErr);
    }

    [Fact]
    public void Help_ContainsEnvExampleAndExitCode4()
    {
        // 示例即契约：--env 示例与退出码 4 行（conventions §1.3 / §2）
        CliResult r = Run(null, null, null, "resolve", "--help");
        Assert.Contains("whichx resolve dotnet --env terminal-a.json", r.StdOut);
        Assert.Contains("4   资源不存在（--env 快照文件不存在）", r.StdOut);
    }

    // ---- --env 与 stdin 批处理组合（设计文档 §2.3：快照加载失败直接结束，不读 stdin） ----

    [Fact]
    public void StdinBatchEnv_ResolvesAgainstSnapshotPath_JsonlGolden()
    {
        // 成功路径：批处理在快照 PATH 下解析——命中快照目录而非进程 PATH 目录（同名工具两处都有）
        using var temp = new TempPath();
        string current = temp.Dir("current");
        string snapDir = temp.Dir("snapshot");
        TempPath.Exe(current, ExeName("alfa"));
        string p2 = TempPath.Exe(snapDir, ExeName("alfa"));
        string file = Snapshot(temp, $$"""{ "path": "{{J(snapDir)}}" }""");
        CliResult r = Run("alfa\n", JoinPath(current), TestPathExt, "resolve", "-", "--json", "--env", file);
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $$"""{"command":"alfa","selected":"{{J(p2)}}","candidates":[{"path":"{{J(p2)}}","directory":"{{J(snapDir)}}","path_index":1}]}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void StdinBatchEnv_HumanTrack_ResolvesAgainstSnapshotPath()
    {
        // 人类轨同样生效：紧凑单行形态给出快照 PATH 下的解析结果
        using var temp = new TempPath();
        string current = temp.Dir("current");
        string snapDir = temp.Dir("snapshot");
        TempPath.Exe(current, ExeName("alfa"));
        string p2 = TempPath.Exe(snapDir, ExeName("alfa"));
        string file = Snapshot(temp, $$"""{ "path": "{{J(snapDir)}}" }""");
        CliResult r = Run("alfa\n", JoinPath(current), TestPathExt, "resolve", "-", "--env", file);
        Assert.Equal(0, r.Exit);
        Assert.Equal($"alfa -> {p2}\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void StdinBatchEnv_FileNotFound_Exit4_SingleEnvelopeNoJsonlLines()
    {
        // 失败路径 A：快照文件不存在 → 直接结束不读 stdin——stdout 仅一行 envelope，无任何 JSONL 结果行
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("alfa"));
        string missing = Path.Combine(temp.Root, "no-such.json");
        CliResult r = Run("alfa\nbravo\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json", "--env", missing);
        Assert.Equal(ExitCodes.NotFound, r.Exit);
        Assert.Equal(
            $$$"""{"tool":"whichx","version":"0.3.0","command":"resolve","ok":false,"result":null,"error":{"code":"env_file_not_found","message":"env snapshot file not found: '{{{J(missing)}}}'"}}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void StdinBatchEnv_InvalidJson_Exit3_DoesNotConsumeStdin()
    {
        // 失败路径 B：快照非 JSON → invalid_env_file 退出码 3，同样不消费 stdin（不输出任何结果行）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("alfa"));
        string file = Snapshot(temp, "not json");
        CliResult r = Run("alfa\nbravo\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json", "--env", file);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("\"code\":\"invalid_env_file\"", r.StdOut);
        Assert.Single(r.StdOut.TrimEnd('\n').Split('\n'));
        Assert.DoesNotContain("\"command\":\"alfa\"", r.StdOut);
    }

    // ---- --trace 解析链判定（设计文档 §2.3，v0.2） ----

    /// <summary>为假可执行文件写入平台对应的可执行魔数（Windows：MZ；Unix：ELF）。</summary>
    private static void WriteMagic(string path)
        => File.WriteAllBytes(path, OperatingSystem.IsWindows()
            ? "MZ"u8.ToArray()
            : [0x7F, (byte)'E', (byte)'L', (byte)'F']);

    /// <summary>尝试创建文件符号链接；无权限（Windows 非开发者模式/非管理员）时返回 false。</summary>
    private static bool TryCreateSymlink(string link, string target)
    {
        try
        {
            File.CreateSymbolicLink(link, target);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    [Fact]
    public void ResolveTrace_PlainEmptyFile_HumanShowsUnknown()
    {
        // 0 字节普通文件：无任何特征 → unknown，不视为错误（设计文档 §2.3）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--trace", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains($"  1. {p1}\n     trace: unknown\n", r.StdOut);
    }

    [Fact]
    public void ResolveTrace_Binary_JsonGolden()
    {
        // 可执行魔数 → binary；JSON 轨 candidates 元素追加 trace 对象（设计文档 §4.2）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        WriteMagic(p1);
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--json", "--trace");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $$$"""{"tool":"whichx","version":"0.3.0","command":"resolve","ok":true,"result":{"command":"tool","selected":"{{{J(p1)}}}","candidates":[{"path":"{{{J(p1)}}}","directory":"{{{J(d1)}}}","path_index":1,"trace":{"type":"binary","target":null,"chain":[]}}]},"error":null}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void ResolveTrace_WithoutFlag_JsonUnchanged()
    {
        // 未请求 --trace 时输出与 v0.1 字节级一致：不出现 trace 字段
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--json");
        Assert.Equal(0, r.Exit);
        Assert.DoesNotContain("\"trace\"", r.StdOut);
    }

    [Fact]
    public void ResolveTrace_Symlink_HumanShowsChain()
    {
        // 符号链接：人类轨候选行下展示解析链（FileSystemInfo.LinkTarget，禁反射）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string real = TempPath.Exe(temp.Dir("real"), ExeName("tool"));
        string link = Path.Combine(d1, ExeName("tool"));
        if (!TryCreateSymlink(link, real))
        {
            return; // 无符号链接创建权限（Windows 非开发者模式）：跳过
        }
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--trace", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains($"trace: symlink -> {real}", r.StdOut);
    }

    [WindowsOnlyFact]
    public void ResolveTrace_ScoopShim_HumanShowsTarget()
    {
        // Scoop shim：旁置 .shim 文件声明真实目标 → shim + 目标路径
        using var temp = new TempPath();
        string d1 = temp.Dir("shims");
        string target = Path.Combine(temp.Root, "apps", "tool.exe");
        TempPath.Exe(d1, "tool.exe");
        File.WriteAllText(Path.Combine(d1, "tool.shim"), $"path = \"{target}\"\r\nargs = \r\n");
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--trace", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains($"trace: shim -> {target}", r.StdOut);
    }

    [WindowsOnlyFact]
    public void ResolveTrace_CmdScript_HumanShowsForwardTarget()
    {
        // .cmd 脚本转发：含 %* 的转发行启发式提取目标
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string real = Path.Combine(temp.Root, "real", "node.exe");
        File.WriteAllText(Path.Combine(d1, "tool.cmd"), $"@echo off\r\n\"{real}\" %*\r\n");
        CliResult r = Run(null, JoinPath(d1), ".cmd", "resolve", "tool", "--trace", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains($"trace: script -> {real}", r.StdOut);
    }

    [Fact]
    public void Help_ContainsTraceExample()
    {
        // 示例即契约：--trace 示例（conventions §1.3）
        CliResult r = Run(null, null, null, "resolve", "--help");
        Assert.Contains("whichx resolve python --trace          # → 每个候选附类型与转发目标（shim / symlink / script）", r.StdOut);
    }

    // ---- --probe-version 只读版本探测（设计文档 §2.3，v0.2） ----

    [Fact]
    public void ResolveProbeVersion_NoVersionFile_JsonGolden()
    {
        // 无版本信息的文件：file_version 输出显式 null（设计文档 §4.2）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--json", "--probe-version");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $$$"""{"tool":"whichx","version":"0.3.0","command":"resolve","ok":true,"result":{"command":"tool","selected":"{{{J(p1)}}}","candidates":[{"path":"{{{J(p1)}}}","directory":"{{{J(d1)}}}","path_index":1,"file_version":null}]},"error":null}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void ResolveProbeVersion_NoVersionFile_HumanShowsNone()
    {
        // 人类轨：探测无结果展示 (none)，不视为错误
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--probe-version", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains($"  1. {p1}\n     version: (none)\n", r.StdOut);
    }

    [WindowsOnlyFact]
    public void ResolveProbeVersion_RealPeFile_VersionNonNull()
    {
        // 真实 PE 版本资源：cmd.exe 恒携带 VERSIONINFO → file_version 非 null（只读，不执行）
        string system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        CliResult r = Run(null, system32, ".exe", "resolve", "cmd", "--json", "--probe-version");
        Assert.Equal(0, r.Exit);
        Assert.Contains("\"file_version\":\"", r.StdOut);
        Assert.DoesNotContain("\"file_version\":null", r.StdOut);
    }

    [Fact]
    public void ResolveProbeVersion_WithoutFlag_JsonUnchanged()
    {
        // 未请求 --probe-version 时不出现 file_version 字段（与 v0.1 字节级一致）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--json", "--trace");
        Assert.Equal(0, r.Exit);
        Assert.DoesNotContain("file_version", r.StdOut);
    }

    [Fact]
    public void ResolveTraceAndProbeVersion_BothFieldsPresent()
    {
        // 两 flag 可组合：trace 与 file_version 同时输出
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "tool", "--json", "--trace", "--probe-version");
        Assert.Equal(0, r.Exit);
        Assert.Contains("\"trace\":{\"type\":\"unknown\"", r.StdOut);
        Assert.Contains("\"file_version\":null", r.StdOut);
    }

    [Fact]
    public void Help_ContainsProbeVersionExample()
    {
        // 示例即契约：--probe-version 示例（conventions §1.3）
        CliResult r = Run(null, null, null, "resolve", "--help");
        Assert.Contains("whichx resolve dotnet --probe-version          # → 每个候选附文件版本（只读探测，可为 null）", r.StdOut);
    }

    // ---- 批处理 JSONL 扩展字段形态（设计文档 §2.3 / §2.4：扩展字段仅 JSONL 行携带） ----

    [Fact]
    public void StdinBatchTrace_JsonlLineCarriesTraceObjectGolden()
    {
        // resolve - --json --trace：JSONL 行的 candidates 元素携带 trace 对象（binary 夹具）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        WriteMagic(p1);
        CliResult r = Run("tool\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json", "--trace");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $$$"""{"command":"tool","selected":"{{{J(p1)}}}","candidates":[{"path":"{{{J(p1)}}}","directory":"{{{J(d1)}}}","path_index":1,"trace":{"type":"binary","target":null,"chain":[]}}]}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void StdinBatchProbeVersion_JsonlLineHasNullFileVersionGolden()
    {
        // resolve - --json --probe-version：无版本夹具 → JSONL 行含显式 "file_version":null
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run("tool\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json", "--probe-version");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $$"""{"command":"tool","selected":"{{J(p1)}}","candidates":[{"path":"{{J(p1)}}","directory":"{{J(d1)}}","path_index":1,"file_version":null}]}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void StdinBatchTraceAndProbeVersion_JsonlLineCarriesBothFields()
    {
        // 两 flag 组合：JSONL 行同时携带 trace 与 file_version（0 字节夹具 → unknown + null）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("tool"));
        CliResult r = Run("tool\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json", "--trace", "--probe-version");
        Assert.Equal(0, r.Exit);
        Assert.Contains("\"trace\":{\"type\":\"unknown\",\"target\":null,\"chain\":[]}", r.StdOut);
        Assert.Contains("\"file_version\":null", r.StdOut);
    }

    // ---- --all / -a 人类轨全部命中展示（设计文档 §2.5，v0.3） ----

    [Fact]
    public void ResolveAllExample_MultiHit_HumanGoldenWithAnnotations()
    {
        // "whichx resolve python --all"：候选行尾对齐标注 selected / shadowed by 1
        using var temp = new TempPath();
        string d1 = temp.Dir("dotnet-home");
        string d2 = temp.Dir("shims");
        string p1 = TempPath.Exe(d1, ExeName("dotnet"));
        string p2 = TempPath.Exe(d2, ExeName("dotnet"));
        CliResult r = Run(null, JoinPath(d1, d2), TestPathExt, "resolve", "dotnet", "--all");
        Assert.Equal(0, r.Exit);
        int width = Math.Max(p1.Length, p2.Length);
        Assert.Equal(
            $"Command: dotnet\n\nSelected:\n  {p1}\n\nCandidates:\n" +
            $"  1. {p1.PadRight(width + 2)}selected\n  2. {p2.PadRight(width + 2)}shadowed by 1\n\n" +
            $"PATH precedence:\n  [01] {d1}\n  [02] {d2}\n",
            r.StdOut);
    }

    [Fact]
    public void ResolveAll_SingleHit_HumanGoldenSelectedOnly()
    {
        // 单命中：仅一行标注 selected，无 shadowed 行
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("dotnet"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "dotnet", "--all");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $"Command: dotnet\n\nSelected:\n  {p1}\n\nCandidates:\n" +
            $"  1. {p1.PadRight(p1.Length + 2)}selected\n\n" +
            $"PATH precedence:\n  [01] {d1}\n",
            r.StdOut);
    }

    [Fact]
    public void ResolveAll_NotFound_BehaviorUnchanged_Exit1()
    {
        // 未命中：--all 不改变行为（stdout 空、stderr 消息、退出码 1）
        using var temp = new TempPath();
        CliResult r = Run(null, JoinPath(temp.Dir("empty")), TestPathExt,
            "resolve", "nosuchtool", "--all", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Equal("whichx: command 'nosuchtool' not found in PATH\n", r.StdErr);
    }

    [Fact]
    public void ResolveAllExample_Quiet_AllHitsOnePerLine()
    {
        // "whichx resolve python --all -q"：全部命中每行一个（GNU which -a 形态）
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        string p1 = TempPath.Exe(d1, ExeName("dotnet"));
        string p2 = TempPath.Exe(d2, ExeName("dotnet"));
        CliResult r = Run(null, JoinPath(d1, d2), TestPathExt, "resolve", "dotnet", "--all", "-q");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p1}\n{p2}\n", r.StdOut);
    }

    [Fact]
    public void ResolveAll_ShortForm_A_SameAsLongForm()
    {
        // -a 短形式与 --all 等价
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        string p1 = TempPath.Exe(d1, ExeName("dotnet"));
        string p2 = TempPath.Exe(d2, ExeName("dotnet"));
        CliResult shortForm = Run(null, JoinPath(d1, d2), TestPathExt, "resolve", "dotnet", "-a", "-q");
        CliResult longForm = Run(null, JoinPath(d1, d2), TestPathExt, "resolve", "dotnet", "--all", "-q");
        Assert.Equal(0, shortForm.Exit);
        Assert.Equal($"{p1}\n{p2}\n", shortForm.StdOut);
        Assert.Equal(longForm.StdOut, shortForm.StdOut);
    }

    [Fact]
    public void ResolveAll_Batch_HumanOneLinePerHit()
    {
        // stdin 批处理 + --all：每个命中一行 <command> -> <path>（首行即 selected），错误行为不变
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        string p1 = TempPath.Exe(d1, ExeName("alfa"));
        string p2 = TempPath.Exe(d2, ExeName("alfa"));
        CliResult r = Run("alfa\nnosuch\n", JoinPath(d1, d2), TestPathExt,
            "resolve", "-", "--all", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal($"alfa -> {p1}\nalfa -> {p2}\n", r.StdOut);
        Assert.Equal("whichx: nosuch: command 'nosuch' not found in PATH\n", r.StdErr);
    }

    [Fact]
    public void ResolveAll_Batch_Quiet_AllHitsOnePerLine()
    {
        // stdin 批处理 + --all -q：全部命中每行一个路径
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        string p1 = TempPath.Exe(d1, ExeName("alfa"));
        string p2 = TempPath.Exe(d2, ExeName("alfa"));
        CliResult r = Run("alfa\n", JoinPath(d1, d2), TestPathExt, "resolve", "-", "--all", "-q");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p1}\n{p2}\n", r.StdOut);
    }

    [Fact]
    public void ResolveAll_Json_ByteIdenticalToWithoutAll()
    {
        // --json 轨字节级不变锁定：--all 不影响 envelope 与 JSONL 输出（设计文档 §2.5 / §4.2）
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        TempPath.Exe(d1, ExeName("dotnet"));
        TempPath.Exe(d2, ExeName("dotnet"));
        string path = JoinPath(d1, d2);
        CliResult withAll = Run(null, path, TestPathExt, "resolve", "dotnet", "--json", "--all");
        CliResult without = Run(null, path, TestPathExt, "resolve", "dotnet", "--json");
        Assert.Equal(0, withAll.Exit);
        Assert.Equal(without.StdOut, withAll.StdOut);

        CliResult batchWithAll = Run("dotnet\n", path, TestPathExt, "resolve", "-", "--json", "--all");
        CliResult batchWithout = Run("dotnet\n", path, TestPathExt, "resolve", "-", "--json");
        Assert.Equal(batchWithout.StdOut, batchWithAll.StdOut);
    }

    [Fact]
    public void ResolveAll_WithTrace_AnnotationAndTraceLineCoexist()
    {
        // --all 与 --trace 正交：候选行尾标注 + 下一行 trace 注解同时呈现
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        string p2 = TempPath.Exe(d2, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1, d2), TestPathExt,
            "resolve", "tool", "--all", "--trace", "--no-color");
        Assert.Equal(0, r.Exit);
        int width = Math.Max(p1.Length, p2.Length);
        Assert.Contains($"  1. {p1.PadRight(width + 2)}selected\n     trace: unknown\n", r.StdOut);
        Assert.Contains($"  2. {p2.PadRight(width + 2)}shadowed by 1\n     trace: unknown\n", r.StdOut);
    }

    [Fact]
    public void ResolveAll_WithProbeVersion_AnnotationAndVersionLineCoexist()
    {
        // --all 与 --probe-version 正交：候选行尾标注 + 下一行 version 注解同时呈现
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        string p1 = TempPath.Exe(d1, ExeName("tool"));
        string p2 = TempPath.Exe(d2, ExeName("tool"));
        CliResult r = Run(null, JoinPath(d1, d2), TestPathExt,
            "resolve", "tool", "--all", "--probe-version", "--no-color");
        Assert.Equal(0, r.Exit);
        int width = Math.Max(p1.Length, p2.Length);
        Assert.Contains($"  1. {p1.PadRight(width + 2)}selected\n     version: (none)\n", r.StdOut);
        Assert.Contains($"  2. {p2.PadRight(width + 2)}shadowed by 1\n     version: (none)\n", r.StdOut);
    }

    [Theory]
    [InlineData("whichx resolve python --all           # → Candidates 每行标注 selected / shadowed by 1")]
    [InlineData("whichx resolve python --all -q        # → 全部命中每行一个（GNU which -a 形态）")]
    public void Help_ContainsAllExample(string expectedExample)
    {
        // 示例即契约：--all 两条示例（conventions §1.3，设计文档 §2.5）
        CliResult r = Run(null, null, null, "resolve", "--help");
        Assert.Contains(expectedExample, r.StdOut);
    }
}

/// <summary>颜色判定纯函数测试（conventions §3.3：--no-color > NO_COLOR > 非 TTY）。</summary>
public class ConsoleModeTests
{
    [Theory]
    [InlineData(true, null, true, false)]      // flag 优先：禁用
    [InlineData(false, "1", true, false)]      // NO_COLOR 非空：禁用
    [InlineData(false, "", true, true)]        // NO_COLOR 空串视为未设置
    [InlineData(false, null, false, false)]    // 非 TTY：禁用
    [InlineData(false, null, true, true)]      // 全通过：启用
    public void ShouldUseColor_DetectionOrder(bool noColorFlag, string? env, bool isTty, bool expected)
        => Assert.Equal(expected, ConsoleMode.ShouldUseColor(noColorFlag, env, isTty));

    [Fact]
    public void ErrorPrefix_ColorWrapsAnsi_NoColorPlain()
    {
        Assert.Equal("whichx:", ConsoleMode.ErrorPrefix(color: false));
        Assert.Equal("\e[31mwhichx:\e[0m", ConsoleMode.ErrorPrefix(color: true));
    }
}
