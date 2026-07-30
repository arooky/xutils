using Pathx;

namespace Pathx.Tests;

/// <summary>
/// 命令级测试（conventions §6：golden 断言覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// 通过 Console 重定向在进程内调用 Program.Main；所有用例经全局锁串行执行。
/// </summary>
public class CliTests
{
    /// <summary>Console 重定向为进程级共享状态，必须串行。</summary>
    private static readonly Lock Gate = new();

    private sealed record CliResult(int Exit, string StdOut, string StdErr);

    /// <summary>进程内运行 pathx；stdout/stderr 的换行统一为 \n 便于 golden 比较。</summary>
    private static CliResult Run(string? stdin, params string[] args)
    {
        lock (Gate)
        {
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            TextReader oldIn = Console.In;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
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
            }
        }
    }

    // ---- -V/--version（conventions §1.2：<tool> <semver>） ----

    [Theory]
    [InlineData("-V")]
    [InlineData("--version")]
    public void Version_PrintsToolAndSemver(string flag)
    {
        CliResult r = Run(null, flag);
        Assert.Equal(0, r.Exit);
        Assert.Equal("pathx 0.1.0\n", r.StdOut);
    }

    // ---- root --help 示例即契约（2 条；示例 1 由 NormalizeExample1_FoldsDots 覆盖） ----

    [Fact]
    public void RootExample2_SplitJson_Golden()
    {
        // HelpText.RootExamples 第 2 条原样执行；结果与设计文档 §2.2 一致
        CliResult r = Run(null, "split", @"D:\Project\src\main.cpp", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.1.0","command":"split","ok":true,"result":{"input":"D:\\Project\\src\\main.cpp","kind":"windows","root":"D:\\","dir":"D:\\Project\\src","components":["Project","src","main.cpp"],"file_name":"main.cpp","stem":"main","extension":"cpp","extensions":["cpp"]},"error":null}""" + "\n",
            r.StdOut);
    }

    // ---- normalize：--help 示例即契约（3 条） ----

    [Fact]
    public void NormalizeExample1_FoldsDots()
    {
        CliResult r = Run(null, "normalize", "./src/../src/main.cpp");
        Assert.Equal(0, r.Exit);
        Assert.Equal("src/main.cpp\n", r.StdOut);
    }

    [Fact]
    public void NormalizeExample2_DriveWithTrailingSeparator()
    {
        CliResult r = Run(null, "normalize", @"C:\proj\.\a\..\b\");
        Assert.Equal(0, r.Exit);
        Assert.Equal("C:\\proj\\b\n", r.StdOut);
    }

    [Fact]
    public void NormalizeExample3_AsWindowsForcesBackslash()
    {
        CliResult r = Run(null, "normalize", "C:/proj/./a/../b", "--as", "windows");
        Assert.Equal(0, r.Exit);
        Assert.Equal("C:\\proj\\b\n", r.StdOut);
    }

    /// <summary>§2.1 示例：unix 解释下 \ 是普通字符，单一组件原样输出。</summary>
    [Fact]
    public void Normalize_AsUnix_SingleComponentUnchanged()
    {
        CliResult r = Run(null, "normalize", @"src\..\lib", "--as", "unix");
        Assert.Equal(0, r.Exit);
        Assert.Equal("src\\..\\lib\n", r.StdOut);
    }

    /// <summary>§5/§7 跨平台边界：UNC 根保留，根后段落正常折叠。</summary>
    [Fact]
    public void Normalize_Unc_CollapsesDotsKeepsRoot()
    {
        CliResult r = Run(null, "normalize", @"\\server\share\a\..\b");
        Assert.Equal(0, r.Exit);
        Assert.Equal("\\\\server\\share\\b\n", r.StdOut);
    }

    /// <summary>§5/§7 跨平台边界：\\?\ 长路径前缀原样保留，前缀后的段落正常折叠。</summary>
    [Fact]
    public void Normalize_LongPathPrefix_PreservedAndCollapsed()
    {
        CliResult r = Run(null, "normalize", @"\\?\C:\proj\.\a\..\b");
        Assert.Equal(0, r.Exit);
        Assert.Equal("\\\\?\\C:\\proj\\b\n", r.StdOut);
    }

    // ---- normalize：JSON 轨 golden ----

    [Fact]
    public void Normalize_Json_EnvelopeGolden()
    {
        CliResult r = Run(null, "normalize", "./src/../src/main.cpp", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.1.0","command":"normalize","ok":true,"result":{"input":"./src/../src/main.cpp","normalized":"src/main.cpp"},"error":null}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void Normalize_Json_UnicodeNotEscaped()
    {
        // UnsafeRelaxedJsonEscaping：中文不转义为 \uXXXX
        CliResult r = Run(null, "normalize", "文档/./视频", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Contains("\"normalized\":\"文档/视频\"", r.StdOut);
    }

    /// <summary>§5/§7 跨平台边界：混合分隔符 + Unicode（中文/空格）路径的 --json 全链路 golden。</summary>
    [Fact]
    public void Normalize_MixedSeparatorsUnicode_JsonGolden()
    {
        // 首个分隔符为 \ → auto 输出跟随 \；中文与空格不转义
        CliResult r = Run(null, "normalize", "C:\\项目/./子 目录\\..\\文件.txt", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.1.0","command":"normalize","ok":true,"result":{"input":"C:\\项目/./子 目录\\..\\文件.txt","normalized":"C:\\项目\\文件.txt"},"error":null}""" + "\n",
            r.StdOut);
    }

    // ---- absolute：--help 示例即契约（2 条） ----

    [Fact]
    public void AbsoluteExample1_JoinsWithBase()
    {
        CliResult r = Run(null, "absolute", @"src\Program.cs", "--base", @"D:\Project");
        Assert.Equal(0, r.Exit);
        Assert.Equal("D:\\Project\\src\\Program.cs\n", r.StdOut);
    }

    [Fact]
    public void AbsoluteExample2_RootedPathIgnoresBase()
    {
        CliResult r = Run(null, "absolute", @"D:\data\..\logs", "--base", @"C:\ignored");
        Assert.Equal(0, r.Exit);
        Assert.Equal("D:\\logs\n", r.StdOut);
    }

    [Fact]
    public void Absolute_DefaultBase_IsCwd()
    {
        // 默认 base = cwd，按本机规则解析；auto 无显式分隔符时回退本机风格（§2.1）
        char sep = PathLexical.NativeSeparator;
        string expected = Environment.CurrentDirectory.Replace('\\', sep).Replace('/', sep) + sep + "foo";
        CliResult r = Run(null, "absolute", "foo");
        Assert.Equal(0, r.Exit);
        Assert.Equal(expected + "\n", r.StdOut);
    }

    [Fact]
    public void Absolute_AsUnix_CwdDriveKeptWithSlash()
    {
        // §2.1 示例：cwd 盘符保留，仅输出分隔符转 /（如 C:/proj/foo）
        string expected = Environment.CurrentDirectory.Replace('\\', '/') + "/foo";
        CliResult r = Run(null, "absolute", "foo", "--as", "unix");
        Assert.Equal(0, r.Exit);
        Assert.Equal(expected + "\n", r.StdOut);
    }

    [Fact]
    public void Absolute_Json_ContainsInputBaseAbsolute()
    {
        CliResult r = Run(null, "absolute", "src", "--base", @"D:\Project", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.1.0","command":"absolute","ok":true,"result":{"input":"src","base":"D:\\Project","absolute":"D:\\Project\\src"},"error":null}""" + "\n",
            r.StdOut);
    }

    // ---- relative：--help 示例即契约（2 条） ----

    [Fact]
    public void RelativeExample1_WindowsSiblings()
    {
        CliResult r = Run(null, "relative", @"D:\Project\src", @"D:\Project\tests");
        Assert.Equal(0, r.Exit);
        Assert.Equal("..\\tests\n", r.StdOut);
    }

    [Fact]
    public void RelativeExample2_UnixPaths()
    {
        CliResult r = Run(null, "relative", "/a/b", "/a/c/d");
        Assert.Equal(0, r.Exit);
        Assert.Equal("../c/d\n", r.StdOut);
    }

    [Fact]
    public void Relative_CrossDrive_Exit1_HumanTrack()
    {
        // 跨盘符无相对路径：人类轨错误写 stderr，退出码 1
        CliResult r = Run(null, "relative", @"C:\a", @"D:\b");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("pathx:", r.StdErr);
        Assert.Contains("no relative path exists between roots 'C:\\' and 'D:\\'", r.StdErr);
    }

    [Fact]
    public void Relative_CrossDrive_Exit1_JsonTrack()
    {
        CliResult r = Run(null, "relative", @"C:\a", @"D:\b", "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.1.0","command":"relative","ok":false,"result":null,"error":{"code":"no_relative_path","message":"no relative path exists between roots 'C:\\' and 'D:\\'"}}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void Relative_Json_SuccessGolden()
    {
        CliResult r = Run(null, "relative", @"D:\Project\src", @"D:\Project\tests", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.1.0","command":"relative","ok":true,"result":{"from":"D:\\Project\\src","to":"D:\\Project\\tests","relative":"..\\tests"},"error":null}""" + "\n",
            r.StdOut);
    }

    // ---- split：--help 示例即契约（2 条），人类轨与 JSON 轨双 golden ----

    [Fact]
    public void SplitExample1_HumanBlockGolden()
    {
        // 人类轨块与设计文档 §2.2 示例逐字一致
        CliResult r = Run(null, "split", @"D:\Project\src\main.cpp");
        Assert.Equal(0, r.Exit);
        Assert.Equal("""
            kind       windows
            root       D:\
            dir        D:\Project\src
            components Project, src, main.cpp
            file_name  main.cpp
            stem       main
            extension  cpp
            extensions cpp

            """.ReplaceLineEndings("\n"), r.StdOut);
    }

    [Fact]
    public void SplitExample2_JsonGolden()
    {
        // JSON 轨与设计文档 §2.2 多扩展名示例一致
        CliResult r = Run(null, "split", "archive.tar.gz", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.1.0","command":"split","ok":true,"result":{"input":"archive.tar.gz","kind":"relative","root":null,"dir":null,"components":["archive.tar.gz"],"file_name":"archive.tar.gz","stem":"archive.tar","extension":"gz","extensions":["tar","gz"]},"error":null}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void Split_RootPath_NullFieldsBlankInHumanTrack()
    {
        // 不适用字段留空（file_name 为 null → extension/extensions 为 null）
        CliResult r = Run(null, "split", @"C:\");
        Assert.Equal(0, r.Exit);
        Assert.Equal("""
            kind       windows
            root       C:\
            dir
            components
            file_name
            stem
            extension
            extensions

            """.ReplaceLineEndings("\n"), r.StdOut);
    }

    [Fact]
    public void Split_HiddenFile_Json()
    {
        // 隐藏文件：extensions=[]（存在但为空，区别于 null）
        CliResult r = Run(null, "split", ".gitignore", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Contains("\"stem\":\".gitignore\",\"extension\":null,\"extensions\":[]", r.StdOut);
    }

    /// <summary>§5/§7 跨平台边界：UNC 路径 kind=unc，root/dir 含完整 \\server\share 根。</summary>
    [Fact]
    public void Split_Unc_HumanBlockGolden()
    {
        CliResult r = Run(null, "split", @"\\server\share\docs\a.txt");
        Assert.Equal(0, r.Exit);
        Assert.Equal("""
            kind       unc
            root       \\server\share
            dir        \\server\share\docs
            components docs, a.txt
            file_name  a.txt
            stem       a
            extension  txt
            extensions txt

            """.ReplaceLineEndings("\n"), r.StdOut);
    }

    /// <summary>§5/§7 跨平台边界：\\?\UNC\ 前缀路径 kind=unc，前缀原样保留在 root 中。</summary>
    [Fact]
    public void Split_LongPathUncPrefix_JsonGolden()
    {
        CliResult r = Run(null, "split", @"\\?\UNC\server\share\file.txt", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.1.0","command":"split","ok":true,"result":{"input":"\\\\?\\UNC\\server\\share\\file.txt","kind":"unc","root":"\\\\?\\UNC\\server\\share","dir":"\\\\?\\UNC\\server\\share","components":["file.txt"],"file_name":"file.txt","stem":"file","extension":"txt","extensions":["txt"]},"error":null}""" + "\n",
            r.StdOut);
    }

    // ---- 退出码 2：用法错误 ----

    [Theory]
    [InlineData("unknown-cmd")]                          // 未知子命令
    [InlineData("normalize")]                            // 缺少必需参数
    [InlineData("relative", "onlyone")]                  // relative 缺第二个参数
    public void UsageErrors_Exit2(params string[] args)
    {
        CliResult r = Run(null, args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("pathx:", r.StdErr);
    }

    [Fact]
    public void AsWsl_IllegalValue_Exit2()
    {
        // §2.1：wsl 不是 --as 的合法取值 → 退出码 2
        CliResult r = Run(null, "normalize", "a/b", "--as", "wsl");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("wsl", r.StdErr);
    }

    [Fact]
    public void BareInvocation_Exit2()
    {
        CliResult r = Run(null);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("缺少子命令", r.StdErr);
    }

    // ---- 退出码 3：输入无效 ----

    [Fact]
    public void EmptyPath_Exit3_HumanTrack()
    {
        CliResult r = Run(null, "normalize", "");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("path is empty", r.StdErr);
    }

    [Fact]
    public void EmptyPath_Exit3_JsonTrack()
    {
        CliResult r = Run(null, "normalize", "", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.1.0","command":"normalize","ok":false,"result":null,"error":{"code":"invalid_path","message":"path is empty"}}""" + "\n",
            r.StdOut);
    }

    // ---- stdin 批处理（§2.4） ----

    [Fact]
    public void StdinBatch_HumanTrack_LineByLine()
    {
        // 逐行输出结果，全部成功时退出码 0
        CliResult r = Run("a/./b\nC:\\x\\..\\y\n", "normalize", "-");
        Assert.Equal(0, r.Exit);
        Assert.Equal("a/b\nC:\\y\n", r.StdOut);
    }

    // ---- stdin 批处理：混合成功/失败（§2.4：错误写 stderr 并继续，退出码取最大值） ----

    [Fact]
    public void StdinBatch_Mixed_HumanTrack_WorstExitCode()
    {
        // 空行触发 invalid_path（3）：stdout 只含成功行；stderr 带"行内容: 消息"前缀；退出码 = max(0, 3)
        CliResult r = Run("a/./b\n\nC:\\x\\..\\y\n", "normalize", "-");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("a/b\nC:\\y\n", r.StdOut);
        Assert.Equal("pathx: : path is empty\n", r.StdErr);
    }

    [Fact]
    public void StdinBatch_Mixed_Json_SuccessLinesOnlyOnStdout()
    {
        // JSONL 轨：stdout 只含成功行的 result 对象；错误仍写 stderr；退出码取最大值
        CliResult r = Run("a/./b\n\nC:\\x\\..\\y\n", "normalize", "-", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(
            """{"input":"a/./b","normalized":"a/b"}""" + "\n" +
            """{"input":"C:\\x\\..\\y","normalized":"C:\\y"}""" + "\n",
            r.StdOut);
        Assert.Equal("pathx: : path is empty\n", r.StdErr);
    }

    [Fact]
    public void StdinBatch_Mixed_Split_ContinuesAfterFailure()
    {
        // 失败行不中断后续行处理（失败行在中间，其后成功行照常输出）
        CliResult r = Run("a.tar.gz\n\nMakefile\n", "split", "-", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(
            """{"input":"a.tar.gz","kind":"relative","root":null,"dir":null,"components":["a.tar.gz"],"file_name":"a.tar.gz","stem":"a.tar","extension":"gz","extensions":["tar","gz"]}""" + "\n" +
            """{"input":"Makefile","kind":"relative","root":null,"dir":null,"components":["Makefile"],"file_name":"Makefile","stem":"Makefile","extension":null,"extensions":[]}""" + "\n",
            r.StdOut);
        Assert.Contains(": path is empty", r.StdErr);
    }

    [Fact]
    public void StdinBatch_Json_IsJsonlWithoutEnvelope()
    {
        // JSONL：每行一个完整 result 对象（含 input 字段），不带外层 envelope
        CliResult r = Run("a/./b\nC:\\x\\..\\y\n", "normalize", "-", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"input":"a/./b","normalized":"a/b"}""" + "\n" +
            """{"input":"C:\\x\\..\\y","normalized":"C:\\y"}""" + "\n",
            r.StdOut);
        Assert.DoesNotContain("\"tool\"", r.StdOut);
    }

    [Fact]
    public void StdinBatch_AsAuto_PerLineStyleDetection()
    {
        // auto 逐行独立判定风格：第一行跟随 /，第二行跟随 \
        CliResult r = Run("a/./b\nC:\\x\\.\\y\n", "normalize", "-");
        Assert.Equal(0, r.Exit);
        Assert.Equal("a/b\nC:\\x\\y\n", r.StdOut);
    }

    [Fact]
    public void StdinBatch_AsWindows_ForcedPerLine()
    {
        // 强制模式对每行生效
        CliResult r = Run("a/./b\n/x/../y\n", "normalize", "-", "--as", "windows");
        Assert.Equal(0, r.Exit);
        Assert.Equal("a\\b\n\\y\n", r.StdOut);
    }

    [Fact]
    public void StdinBatch_Absolute_JsonlWithBase()
    {
        CliResult r = Run("src\nlib\n", "absolute", "-", "--base", @"D:\P", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"input":"src","base":"D:\\P","absolute":"D:\\P\\src"}""" + "\n" +
            """{"input":"lib","base":"D:\\P","absolute":"D:\\P\\lib"}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void StdinBatch_Split_Jsonl()
    {
        CliResult r = Run("a.tar.gz\n", "split", "-", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"input":"a.tar.gz","kind":"relative","root":null,"dir":null,"components":["a.tar.gz"],"file_name":"a.tar.gz","stem":"a.tar","extension":"gz","extensions":["tar","gz"]}""" + "\n",
            r.StdOut);
    }

    // ---- --help：示例段与退出码表（conventions §1.3 / §2） ----

    [Theory]
    [InlineData(new[] { "--help" }, "pathx normalize \"./src/../src/main.cpp\"")]
    [InlineData(new[] { "normalize", "--help" }, "pathx normalize \"C:/proj/./a/../b\" --as windows")]
    [InlineData(new[] { "absolute", "--help" }, "pathx absolute \"src\\Program.cs\" --base \"D:\\Project\"")]
    [InlineData(new[] { "relative", "--help" }, "pathx relative \"D:\\Project\\src\" \"D:\\Project\\tests\"")]
    [InlineData(new[] { "split", "--help" }, "pathx split \"archive.tar.gz\" --json")]
    public void Help_ContainsExamplesAndExitCodeTable(string[] args, string expectedExample)
    {
        CliResult r = Run(null, args);
        Assert.Equal(0, r.Exit);
        Assert.Contains("示例:", r.StdOut);
        Assert.Contains(expectedExample, r.StdOut);
        Assert.Contains("退出码:", r.StdOut);
        Assert.Contains("2   用法错误", r.StdOut);
    }

    // ---- -v/--verbose 与 -q/--quiet ----

    [Fact]
    public void Verbose_WritesNoteToStderr_ResultStaysOnStdout()
    {
        CliResult r = Run(null, "normalize", "a/./b", "-v");
        Assert.Equal(0, r.Exit);
        Assert.Equal("a/b\n", r.StdOut);          // stdout 只放结果数据
        Assert.Contains("解释风格", r.StdErr);
    }

    [Fact]
    public void Quiet_SuppressesVerboseNote()
    {
        CliResult r = Run(null, "normalize", "a/./b", "-v", "-q");
        Assert.Equal(0, r.Exit);
        Assert.Equal("a/b\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    // ---- --no-color 接受且不影响结果 ----

    [Fact]
    public void NoColor_AcceptedAndOutputUnchanged()
    {
        CliResult r = Run(null, "normalize", "a/./b", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Equal("a/b\n", r.StdOut);
    }

    [Fact]
    public void NoColor_UsageError_StderrHasNoAnsi()
    {
        // 解析错误路径同样尊重 --no-color：stderr 无 ANSI 转义序列（前缀为素色 "pathx:"）
        CliResult r = Run(null, "normalize", "a/./b", "--as", "wsl", "--no-color");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.DoesNotContain("\e[", r.StdErr);
        Assert.StartsWith("pathx: ", r.StdErr);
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
        Assert.Equal("pathx:", ConsoleMode.ErrorPrefix(color: false));
        Assert.Equal("\e[31mpathx:\e[0m", ConsoleMode.ErrorPrefix(color: true));
    }
}
