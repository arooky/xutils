using Pathx;

namespace Pathx.Tests;

/// <summary>
/// isabs 的命令级测试（设计文档 §2.3 isabs；--help 示例即契约 + 边界用例清单逐条覆盖）。
/// </summary>
public class IsAbsCliTests
{
    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    /// <summary>HelpText.IsAbsExamples 第 1 条。</summary>
    [Fact]
    public void Example1_AbsoluteDrive_TrueWithExitZero()
    {
        CliResult r = Run(null, "isabs", @"C:\proj\a");
        Assert.Equal(0, r.Exit);
        Assert.Equal("true\n", r.StdOut);
    }

    /// <summary>HelpText.IsAbsExamples 第 2 条：相对路径以退出码 1 表达“否”。</summary>
    [Fact]
    public void Example2_Relative_FalseWithExitOne()
    {
        CliResult r = Run(null, "isabs", "../x");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("false\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>HelpText.IsAbsExamples 第 3 条：--as unix 下盘符路径是单一相对组件。</summary>
    [Fact]
    public void Example3_AsUnix_DrivePathIsRelative()
    {
        CliResult r = Run(null, "isabs", @"C:\a", "--as", "unix");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("false\n", r.StdOut);
    }

    [Theory]
    [InlineData("C:foo", 0, "true\n")]                  // 盘符相对形式判为绝对
    [InlineData(@"\foo", 0, "true\n")]                  // 单前导分隔符拆出根
    [InlineData("//server/share", 0, "true\n")]
    [InlineData(@"\\?\C:\x", 0, "true\n")]
    [InlineData("main.cpp", ExitCodes.ResultNo, "false\n")]
    public void BoundaryCases(string input, int exit, string stdout)
    {
        CliResult r = Run(null, "isabs", input);
        Assert.Equal(exit, r.Exit);
        Assert.Equal(stdout, r.StdOut);
    }

    /// <summary>退出码 1 时仍是成功语义：ok=true、error=null（§2.3）。</summary>
    [Fact]
    public void Json_RelativeStillOkTrue()
    {
        CliResult r = Run(null, "isabs", "../x", "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.5.0","command":"isabs","ok":true,"result":{"input":"../x","absolute":false,"kind":"relative"},"error":null}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void Json_DriveRelativeForm_Golden()
    {
        CliResult r = Run(null, "isabs", "C:foo", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.5.0","command":"isabs","ok":true,"result":{"input":"C:foo","absolute":true,"kind":"windows"},"error":null}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void Empty_InvalidPath_ExitThree()
    {
        CliResult r = Run(null, "isabs", "", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.5.0","command":"isabs","ok":false,"result":null,"error":{"code":"invalid_path","message":"path is empty"}}""" + "\n",
            r.StdOut);
    }

    /// <summary>stdin 批处理：false 行贡献退出码 1，最终取最大值（§2.4）。</summary>
    [Fact]
    public void StdinBatch_HumanTrack_WorstExitCode()
    {
        CliResult r = Run("C:\\proj\\a\n../x\n", "isabs", "-");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("true\nfalse\n", r.StdOut);
    }

    [Fact]
    public void StdinBatch_Jsonl()
    {
        CliResult r = Run("C:\\a\n../x\n", "isabs", "-", "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal(
            """{"input":"C:\\a","absolute":true,"kind":"windows"}""" + "\n" +
            """{"input":"../x","absolute":false,"kind":"relative"}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void StdinBatch_EmptyLine_ExitThreeWinsOverResultNo()
    {
        // max(0, 1, 3) = 3
        CliResult r = Run("C:\\a\n../x\n\n", "isabs", "-");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("true\nfalse\n", r.StdOut);
        Assert.Contains(": path is empty", r.StdErr);
    }
}

/// <summary>same 的命令级测试（§2.3 same；物理模式见 PathPhysicalTests）。</summary>
public class SameCliTests
{
    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    /// <summary>HelpText.SameExamples 第 1 条：Windows 风格根默认忽略大小写。</summary>
    [Fact]
    public void Example1_WindowsRoot_IgnoresCase()
    {
        CliResult r = Run(null, "same", @"C:\X\a", @"c:\x\a");
        Assert.Equal(0, r.Exit);
        Assert.Equal("same\n", r.StdOut);
    }

    /// <summary>HelpText.SameExamples 第 2 条：--ci 强制忽略大小写。</summary>
    [Fact]
    public void Example2_Ci_ForcesIgnoreCase()
    {
        CliResult r = Run(null, "same", "/A", "/a", "--ci");
        Assert.Equal(0, r.Exit);
        Assert.Equal("same\n", r.StdOut);
    }

    /// <summary>HelpText.SameExamples 第 3 条：Unix 根默认大小写敏感 → 退出码 1。</summary>
    [Fact]
    public void Example3_UnixRoot_CaseSensitive()
    {
        CliResult r = Run(null, "same", "/A", "/a");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("different\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void Json_LexicalGolden()
    {
        CliResult r = Run(null, "same", @"C:\proj\a\..\config.json", @"C:\proj\config.json", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.5.0","command":"same","ok":true,"result":{"a":"C:\\proj\\a\\..\\config.json","b":"C:\\proj\\config.json","mode":"lexical","ignore_case":true,"same":true,"resolved_a":"C:\\proj\\config.json","resolved_b":"C:\\proj\\config.json"},"error":null}""" + "\n",
            r.StdOut);
    }

    /// <summary>跨盘符是合法判定“不同”而非错误：ok=true、error=null、退出码 1。</summary>
    [Fact]
    public void Json_DifferentDrives_OkTrueExitOne()
    {
        CliResult r = Run(null, "same", @"C:\x", @"D:\x", "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.5.0","command":"same","ok":true,"result":{"a":"C:\\x","b":"D:\\x","mode":"lexical","ignore_case":true,"same":false,"resolved_a":"C:\\x","resolved_b":"D:\\x"},"error":null}""" + "\n",
            r.StdOut);
    }

    /// <summary>--as 在词法模式下受支持（§2.3 适用矩阵）。</summary>
    [Theory]
    [InlineData(new[] { "same", "/A", "/a", "--as", "unix" }, ExitCodes.ResultNo)]
    [InlineData(new[] { "same", "/A", "/a", "--as", "unix", "--ci" }, 0)]
    public void AsAcceptedInLexicalMode(string[] args, int exit)
    {
        CliResult r = Run(null, args);
        Assert.Equal(exit, r.Exit);
    }

    /// <summary>--physical 与 --ci 互斥 → 退出码 2（§2.3）。</summary>
    [Fact]
    public void PhysicalWithCi_UsageError()
    {
        CliResult r = Run(null, "same", "a", "b", "--physical", "--ci");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("--physical", r.StdErr);
    }

    /// <summary>--physical 模式不接受 --as → 退出码 2（§2.3 适用矩阵）。</summary>
    [Fact]
    public void PhysicalWithAs_UsageError()
    {
        CliResult r = Run(null, "same", "a", "b", "--physical", "--as", "windows");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("--as", r.StdErr);
    }

    [Theory]
    [InlineData("")]
    public void EmptyOperand_InvalidPath(string empty)
    {
        CliResult r = Run(null, "same", empty, @"C:\x");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("path is empty", r.StdErr);
    }

    [Fact]
    public void MissingSecondOperand_UsageError()
    {
        CliResult r = Run(null, "same", @"C:\x");
        Assert.Equal(ExitCodes.Usage, r.Exit);
    }

    /// <summary>不支持 stdin 批处理（§2.3 末矩阵）：`-` 按字面路径处理，不读 stdin。</summary>
    [Fact]
    public void DashIsLiteralPath_NotStdinBatch()
    {
        CliResult r = Run("ignored\n", "same", "-", "-");
        Assert.Equal(0, r.Exit);
        Assert.Equal("same\n", r.StdOut);
    }
}

/// <summary>convert 的命令级测试（§2.3 convert）。</summary>
public class ConvertCliTests
{
    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    /// <summary>HelpText.ConvertExamples 三条示例即契约。</summary>
    [Theory]
    [InlineData(new[] { "convert", @"C:\Users\User\Project", "--to", "wsl" }, "/mnt/c/Users/User/Project\n")]
    [InlineData(new[] { "convert", "/mnt/d/data", "--to", "windows" }, "D:\\data\n")]
    [InlineData(new[] { "convert", @"D:\x", "--to", "wsl", "--preserve-case" }, "/mnt/D/x\n")]
    public void Examples(string[] args, string expected)
    {
        CliResult r = Run(null, args);
        Assert.Equal(0, r.Exit);
        Assert.Equal(expected, r.StdOut);
    }

    [Fact]
    public void Json_EnvelopeGolden()
    {
        CliResult r = Run(null, "convert", @"C:\Users\User\Project", "--to", "wsl", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.5.0","command":"convert","ok":true,"result":{"input":"C:\\Users\\User\\Project","to":"wsl","converted":"/mnt/c/Users/User/Project"},"error":null}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void Json_UnsupportedConversionGolden()
    {
        CliResult r = Run(null, "convert", @"\\server\share\x", "--to", "wsl", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.5.0","command":"convert","ok":false,"result":null,"error":{"code":"unsupported_conversion","message":"cannot convert UNC path to wsl style: WSL has no stable /mnt mapping for UNC shares"}}""" + "\n",
            r.StdOut);
    }

    [Theory]
    [InlineData("/mnt/c", "windows", "C:\\\n")]          // 无尾部组件
    [InlineData("/mnt/C/x", "windows", "C:\\x\n")]        // 挂载盘符大写也识别
    [InlineData("C:", "wsl", "/mnt/c\n")]                 // 裸盘符
    [InlineData(@"C:\a\..\b", "wsl", "/mnt/c/b\n")]       // 先规范化再转换
    [InlineData(@"a\b", "wsl", "a/b\n")]                  // 相对路径不报错
    public void BoundaryCases(string input, string to, string expected)
    {
        CliResult r = Run(null, "convert", input, "--to", to);
        Assert.Equal(0, r.Exit);
        Assert.Equal(expected, r.StdOut);
    }

    [Theory]
    [InlineData(@"\\?\C:\x", "unix")]
    [InlineData("/a/b", "windows")]
    public void UnsupportedConversion_ExitThree(string input, string to)
    {
        CliResult r = Run(null, "convert", input, "--to", to);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    [Fact]
    public void MissingTo_UsageError()
    {
        CliResult r = Run(null, "convert", @"C:\x");
        Assert.Equal(ExitCodes.Usage, r.Exit);
    }

    [Fact]
    public void InvalidTo_UsageError()
    {
        CliResult r = Run(null, "convert", @"C:\x", "--to", "macos");
        Assert.Equal(ExitCodes.Usage, r.Exit);
    }

    /// <summary>不接受 --as → 退出码 2（§2.3 适用矩阵）。</summary>
    [Fact]
    public void AsSpecified_UsageError()
    {
        CliResult r = Run(null, "convert", @"C:\x", "--to", "wsl", "--as", "windows");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("--as", r.StdErr);
    }

    [Fact]
    public void StdinBatch_HumanTrack()
    {
        CliResult r = Run("C:\\a\n/mnt/d/x\n", "convert", "-", "--to", "wsl");
        Assert.Equal(0, r.Exit);
        Assert.Equal("/mnt/c/a\n/mnt/d/x\n", r.StdOut);
    }

    [Fact]
    public void StdinBatch_Jsonl_ContinuesAfterUnsupported()
    {
        CliResult r = Run("C:\\a\n\\\\server\\share\\x\nD:\\b\n", "convert", "-", "--to", "wsl", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(
            """{"input":"C:\\a","to":"wsl","converted":"/mnt/c/a"}""" + "\n" +
            """{"input":"D:\\b","to":"wsl","converted":"/mnt/d/b"}""" + "\n",
            r.StdOut);
        // 失败行只写 stderr，不中断后续行（§2.4）
        Assert.Contains("WSL", r.StdErr);
    }
}

/// <summary>uri 的命令级测试（§2.3 uri）。</summary>
public class UriCliTests
{
    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    /// <summary>HelpText.UriExamples 三条示例即契约。</summary>
    [Theory]
    [InlineData(new[] { "uri", @"D:\a b.txt" }, "file:///D:/a%20b.txt\n")]
    [InlineData(new[] { "uri", "--decode", "file:///D:/a%20b.txt" }, "D:\\a b.txt\n")]
    [InlineData(new[] { "uri", @"\\server\share\x" }, "file://server/share/x\n")]
    public void Examples(string[] args, string expected)
    {
        CliResult r = Run(null, args);
        Assert.Equal(0, r.Exit);
        Assert.Equal(expected, r.StdOut);
    }

    /// <summary>encode 方向 JSON golden：非 ASCII 先 UTF-8 字节化再逐字节编码，path 为 null。</summary>
    [Fact]
    public void Json_EncodeGolden()
    {
        CliResult r = Run(null, "uri", "D:\\测试\\a b.txt", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.5.0","command":"uri","ok":true,"result":{"input":"D:\\测试\\a b.txt","direction":"encode","uri":"file:///D:/%E6%B5%8B%E8%AF%95/a%20b.txt","path":null},"error":null}""" + "\n",
            r.StdOut);
    }

    /// <summary>decode 方向 JSON golden：uri 为 null。</summary>
    [Fact]
    public void Json_DecodeGolden()
    {
        CliResult r = Run(null, "uri", "--decode", "file://localhost/D:/x", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.5.0","command":"uri","ok":true,"result":{"input":"file://localhost/D:/x","direction":"decode","uri":null,"path":"D:\\x"},"error":null}""" + "\n",
            r.StdOut);
    }

    [Theory]
    [InlineData("file:/D:/x", "D:\\x\n")]                      // RFC 8089 单斜杠形式
    [InlineData("file:///d|/x", "d:\\x\n")]                     // 古体竖线形式
    [InlineData("file://server/share/x", "\\\\server\\share\\x\n")]
    [InlineData("file:///a/b", "/a/b\n")]
    public void DecodeBoundaryCases(string input, string expected)
    {
        CliResult r = Run(null, "uri", "--decode", input);
        Assert.Equal(0, r.Exit);
        Assert.Equal(expected, r.StdOut);
    }

    [Fact]
    public void Json_NotFileUriGolden()
    {
        CliResult r = Run(null, "uri", "--decode", "http://x", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.5.0","command":"uri","ok":false,"result":null,"error":{"code":"not_file_uri","message":"not a file URI: 'http://x'"}}""" + "\n",
            r.StdOut);
    }

    [Theory]
    [InlineData("file:///a%ZZb")]
    [InlineData("file:///a?x=1")]
    public void InvalidUri_ExitThree(string input)
    {
        CliResult r = Run(null, "uri", "--decode", input);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    [Fact]
    public void Empty_InvalidPath_ExitThree()
    {
        CliResult r = Run(null, "uri", "");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
    }

    /// <summary>相对路径 encode：先基于 cwd 绝对化（不验证存在性）。</summary>
    [Fact]
    public void EncodeRelative_IsAbsolutized()
    {
        CliResult r = Run(null, "uri", "no-such-file.txt");
        Assert.Equal(0, r.Exit);
        Assert.StartsWith("file:///", r.StdOut);
        Assert.EndsWith("/no-such-file.txt\n", r.StdOut);
    }

    /// <summary>不接受 --as → 退出码 2（§2.3 适用矩阵）。</summary>
    [Fact]
    public void AsSpecified_UsageError()
    {
        CliResult r = Run(null, "uri", @"D:\x", "--as", "unix");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("--as", r.StdErr);
    }

    [Fact]
    public void StdinBatch_Encode()
    {
        CliResult r = Run("D:\\x\n/a/b\n", "uri", "-");
        Assert.Equal(0, r.Exit);
        Assert.Equal("file:///D:/x\nfile:///a/b\n", r.StdOut);
    }

    [Fact]
    public void StdinBatch_Decode_Jsonl()
    {
        CliResult r = Run("file:///D:/x\nhttp://x\n", "uri", "-", "--decode", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(
            """{"input":"file:///D:/x","direction":"decode","uri":null,"path":"D:\\x"}""" + "\n",
            r.StdOut);
        Assert.Contains("not a file URI", r.StdErr);
    }
}

/// <summary>quote 的命令级测试（§2.3 quote）。</summary>
public class QuoteCliTests
{
    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    /// <summary>HelpText.QuoteExamples 三条示例即契约。</summary>
    [Theory]
    [InlineData(new[] { "quote", @"D:\Program Files\App", "--shell", "powershell" }, "'D:\\Program Files\\App'\n")]
    [InlineData(new[] { "quote", "/tmp/a b's file", "--shell", "bash" }, "'/tmp/a b'\\''s file'\n")]
    [InlineData(new[] { "quote", "a b", "--shell", "bash", "--raw" }, "a\\ b\n")]
    public void Examples(string[] args, string expected)
    {
        CliResult r = Run(null, args);
        Assert.Equal(0, r.Exit);
        Assert.Equal(expected, r.StdOut);
    }

    [Fact]
    public void Json_EnvelopeGolden()
    {
        CliResult r = Run(null, "quote", @"D:\Program Files\App", "--shell", "powershell", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.5.0","command":"quote","ok":true,"result":{"input":"D:\\Program Files\\App","shell":"powershell","raw":false,"quoted":"'D:\\Program Files\\App'"},"error":null}""" + "\n",
            r.StdOut);
    }

    [Theory]
    [InlineData("/tmp/plain", "bash", "/tmp/plain\n")]        // 无特殊字符原样输出
    [InlineData("%PATH%", "cmd", "\"%%PATH%%\"\n")]           // cmd 下 % → %%
    [InlineData("", "bash", "''\n")]                          // 空字符串合法，输出空引号
    [InlineData("", "cmd", "\"\"\n")]
    [InlineData("/tmp/测试 🚀", "bash", "'/tmp/测试 🚀'\n")]   // Unicode 不转义不编码
    public void BoundaryCases(string input, string shell, string expected)
    {
        CliResult r = Run(null, "quote", input, "--shell", shell);
        Assert.Equal(0, r.Exit);
        Assert.Equal(expected, r.StdOut);
    }

    /// <summary>--shell cmd 不支持 --raw → 退出码 2（§2.3）。</summary>
    [Fact]
    public void CmdWithRaw_UsageError()
    {
        CliResult r = Run(null, "quote", "x", "--shell", "cmd", "--raw");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("--raw", r.StdErr);
    }

    /// <summary>cmd 无法安全表达换行 → unquotable，退出码 3。</summary>
    [Fact]
    public void CmdWithNewline_Unquotable()
    {
        CliResult r = Run(null, "quote", "a\nb", "--shell", "cmd", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("\"code\":\"unquotable\"", r.StdOut);
    }

    /// <summary>评审修复：powershell 下管道/重定向/通配符必须触发引用（防注入，§2.3 边界用例）。</summary>
    [Theory]
    [InlineData("C:\\logs\\error.txt|Get-Process", "'C:\\logs\\error.txt|Get-Process'\n")]
    [InlineData("a<b", "'a<b'\n")]
    [InlineData("a>b", "'a>b'\n")]
    [InlineData("a*b", "'a*b'\n")]
    [InlineData("a?b", "'a?b'\n")]
    public void PowerShellMetachars_Quoted(string input, string expected)
    {
        CliResult r = Run(null, "quote", input, "--shell", "powershell");
        Assert.Equal(0, r.Exit);
        Assert.Equal(expected, r.StdOut);
    }

    /// <summary>评审修复：cmd 下 ! 触发引用（delayed expansion，§2.3 边界用例），双轨同源。</summary>
    [Fact]
    public void CmdBang_Quoted_DualTrack()
    {
        CliResult human = Run(null, "quote", "!PATH!", "--shell", "cmd");
        Assert.Equal(0, human.Exit);
        Assert.Equal("\"!PATH!\"\n", human.StdOut);

        CliResult json = Run(null, "quote", "!PATH!", "--shell", "cmd", "--json");
        Assert.Equal(0, json.Exit);
        Assert.Contains("\"quoted\":\"\\\"!PATH!\\\"\"", json.StdOut);
    }

    /// <summary>评审修复：--raw + 换行 → unquotable 退出码 3（人类轨 stderr / JSON 轨 error.code）。</summary>
    [Fact]
    public void RawWithNewline_Unquotable_DualTrack()
    {
        CliResult json = Run(null, "quote", "a\nb", "--shell", "bash", "--raw", "--json");
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        Assert.Contains("\"ok\":false", json.StdOut);
        Assert.Contains("\"code\":\"unquotable\"", json.StdOut);

        CliResult human = Run(null, "quote", "a\nb", "--shell", "powershell", "--raw");
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.Contains("newline", human.StdErr);
    }

    [Fact]
    public void InvalidShell_UsageError()
    {
        CliResult r = Run(null, "quote", "x", "--shell", "fish");
        Assert.Equal(ExitCodes.Usage, r.Exit);
    }

    /// <summary>不接受 --as → 退出码 2（§2.3 适用矩阵）。</summary>
    [Fact]
    public void AsSpecified_UsageError()
    {
        CliResult r = Run(null, "quote", "x", "--as", "windows");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("--as", r.StdErr);
    }

    /// <summary>--shell auto：PSModulePath 命中（Windows）/ SHELL 命中（其他平台）。</summary>
    [Fact]
    public void AutoDetect_PSModulePathOrShellEnv()
    {
        CliResult r = CliRunner.RunWithEnvironment(
            null,
            [("PSModulePath", @"C:\Modules"), ("SHELL", "/bin/bash")],
            "quote", "a b", "--json");
        Assert.Equal(0, r.Exit);
        string expected = OperatingSystem.IsWindows() ? "powershell" : "bash";
        Assert.Contains($"\"shell\":\"{expected}\"", r.StdOut);
    }

    /// <summary>--shell auto：SHELL 命中已知 POSIX shell 时在任意平台均为 bash 规则（Windows 下需 PSModulePath 缺失）。</summary>
    [Fact]
    public void AutoDetect_ShellEnvOnly_IsBash()
    {
        CliResult r = CliRunner.RunWithEnvironment(
            null,
            [("PSModulePath", null), ("SHELL", "/bin/zsh")],
            "quote", "a b", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Contains("\"shell\":\"bash\"", r.StdOut);
        Assert.Contains("\"quoted\":\"'a b'\"", r.StdOut);
    }

    /// <summary>-v 时把探测依据写 stderr（§2.3；stdout 只放结果）。</summary>
    [Fact]
    public void AutoDetect_VerboseWritesReasonToStderr()
    {
        CliResult r = CliRunner.RunWithEnvironment(
            null,
            [("PSModulePath", null), ("SHELL", "/bin/bash")],
            "quote", "a b", "-v");
        Assert.Equal(0, r.Exit);
        Assert.Equal("'a b'\n", r.StdOut);
        Assert.Contains("--shell auto", r.StdErr);
    }

    [Fact]
    public void StdinBatch_HumanTrack()
    {
        CliResult r = Run("a b\nplain\n", "quote", "-", "--shell", "bash");
        Assert.Equal(0, r.Exit);
        Assert.Equal("'a b'\nplain\n", r.StdOut);
    }

    [Fact]
    public void StdinBatch_Jsonl()
    {
        CliResult r = Run("a b\n", "quote", "-", "--shell", "cmd", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"input":"a b","shell":"cmd","raw":false,"quoted":"\"a b\""}""" + "\n",
            r.StdOut);
    }
}

/// <summary>不接受 --as 的命令在 --help 中显式声明（§2.3 适用矩阵；全局 --as 仍对所有子命令可见）。</summary>
public class AsMatrixHelpTests
{
    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    [Theory]
    [InlineData("resolve")]
    [InlineData("convert")]
    [InlineData("uri")]
    [InlineData("quote")]
    public void HelpDeclaresAsUnsupported(string command)
    {
        CliResult r = Run(null, command, "--help");
        Assert.Equal(0, r.Exit);
        Assert.Contains("本命令不接受 --as", r.StdOut);
    }

    [Theory]
    [InlineData("normalize")]
    [InlineData("absolute")]
    [InlineData("relative")]
    [InlineData("split")]
    [InlineData("isabs")]
    [InlineData("same")]
    public void HelpOmitsNoteForSupportingCommands(string command)
    {
        CliResult r = Run(null, command, "--help");
        Assert.Equal(0, r.Exit);
        Assert.DoesNotContain("本命令不接受 --as", r.StdOut);
    }
}
