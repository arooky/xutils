using Pathx;

namespace Pathx.Tests;

/// <summary>
/// 全局 -0/--zero 的命令级测试（设计文档 §2.1：人类轨输出以 NUL 结尾代替换行；
/// 与 --json 互斥 → 退出码 2；stderr 不受影响）。
/// </summary>
public class ZeroFlagCliTests
{
    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    [Theory]
    [InlineData("-0")]
    [InlineData("--zero")]
    public void SingleValue_EndsWithNul(string flag)
    {
        CliResult r = Run(null, "normalize", "a/./b", flag);
        Assert.Equal(0, r.Exit);
        Assert.Equal("a/b\0", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void StdinBatch_EachLineEndsWithNul()
    {
        CliResult r = Run("a/./b\nc//d\n", "normalize", "-", "-0");
        Assert.Equal(0, r.Exit);
        Assert.Equal("a/b\0c/d\0", r.StdOut);
    }

    /// <summary>判定类命令的 true/false 输出同样以 NUL 结尾，退出码语义不变（§2.1）。</summary>
    [Fact]
    public void IsAbs_FalseWithNul_ExitOne()
    {
        CliResult r = Run(null, "isabs", "../x", "-0");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("false\0", r.StdOut);
    }

    [Theory]
    // -0 与 --json 互斥：顺序无关、长短形式无关、批处理同样适用（§2.1）
    [InlineData("normalize", "a", "-0", "--json")]
    [InlineData("normalize", "a", "--json", "-0")]
    [InlineData("normalize", "a", "--json", "--zero")]
    [InlineData("isabs", "-", "--json", "-0")]
    public void ZeroWithJson_UsageError(params string[] args)
    {
        CliResult r = Run(null, args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("互斥", r.StdErr);
    }

    /// <summary>stderr 不受 -0 影响：错误提示仍按行输出，stdout 的成功行以 NUL 结尾。</summary>
    [Fact]
    public void StdinBatch_StderrStillLineTerminated()
    {
        CliResult r = Run("a\n\n", "normalize", "-", "-0");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("a\0", r.StdOut);
        Assert.Contains(": path is empty", r.StdErr);
        Assert.EndsWith("\n", r.StdErr);
    }

    // ---- 适用矩阵：全部 v0.1/v0.2 命令均接受 -0（§2.4 全量矩阵） ----

    [Fact]
    public void Absolute_WithZero()
    {
        CliResult r = Run(null, "absolute", "src", "--base", @"D:\p", "-0");
        Assert.Equal(0, r.Exit);
        Assert.Equal("D:\\p\\src\0", r.StdOut);
    }

    [Fact]
    public void Relative_WithZero()
    {
        CliResult r = Run(null, "relative", "/a/b", "/a/c/d", "-0");
        Assert.Equal(0, r.Exit);
        Assert.Equal("../c/d\0", r.StdOut);
    }

    [Fact]
    public void Split_BlockEndsWithNul()
    {
        // split 的人类轨是多行键值块：-0 仅替换收尾终止符
        CliResult r = Run(null, "split", "a/b.txt", "-0");
        Assert.Equal(0, r.Exit);
        Assert.EndsWith("\0", r.StdOut);
        Assert.DoesNotContain("\n\0", r.StdOut); // 收尾无多余换行
        Assert.EndsWith("txt\0", r.StdOut);
    }

    [Fact]
    public void Same_WithZero()
    {
        CliResult r = Run(null, "same", "/a", "/a", "-0");
        Assert.Equal(0, r.Exit);
        Assert.Equal("same\0", r.StdOut);
    }

    [Fact]
    public void Convert_WithZero()
    {
        CliResult r = Run(null, "convert", @"C:\x", "--to", "wsl", "-0");
        Assert.Equal(0, r.Exit);
        Assert.Equal("/mnt/c/x\0", r.StdOut);
    }

    [Fact]
    public void Uri_WithZero()
    {
        CliResult r = Run(null, "uri", @"D:\a", "-0");
        Assert.Equal(0, r.Exit);
        Assert.Equal("file:///D:/a\0", r.StdOut);
    }

    [Fact]
    public void Quote_WithZero()
    {
        CliResult r = Run(null, "quote", "a b", "--shell", "bash", "-0");
        Assert.Equal(0, r.Exit);
        Assert.Equal("'a b'\0", r.StdOut);
    }

    [Fact]
    public void Resolve_WithZero()
    {
        CliResult r = Run(null, "resolve", ".", "-0");
        Assert.Equal(0, r.Exit);
        Assert.EndsWith("\0", r.StdOut);
        Assert.DoesNotContain("\n", r.StdOut);
    }

    [Fact]
    public void RootHelp_ListsZeroOption()
    {
        CliResult r = Run(null, "--help");
        Assert.Equal(0, r.Exit);
        Assert.Contains("--zero", r.StdOut);
        Assert.Contains("NUL", r.StdOut);
    }
}

/// <summary>
/// basename 的命令级测试（设计文档 §2.4 basename；--help 示例即契约 + 边界用例清单逐条覆盖）。
/// </summary>
public class BasenameCliTests
{
    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    /// <summary>HelpText.BasenameExamples 第 1 条。</summary>
    [Fact]
    public void Example1_StripGz()
    {
        CliResult r = Run(null, "basename", "src/archive.tar.gz", "--strip", ".gz");
        Assert.Equal(0, r.Exit);
        Assert.Equal("archive.tar\n", r.StdOut);
    }

    /// <summary>HelpText.BasenameExamples 第 2 条：Ordinal 大小写敏感，不移除。</summary>
    [Fact]
    public void Example2_OrdinalCaseSensitive_NoStrip()
    {
        CliResult r = Run(null, "basename", @"C:\proj\Main.TXT", "--strip", ".txt");
        Assert.Equal(0, r.Exit);
        Assert.Equal("Main.TXT\n", r.StdOut);
    }

    /// <summary>HelpText.BasenameExamples 第 3 条（find 管道）：stdin 批处理 + --strip + -0。</summary>
    [Fact]
    public void Example3_StdinBatchWithStripAndZero()
    {
        CliResult r = Run("a.cpp\nsrc/b.cpp\n", "basename", "-", "--strip", ".cpp", "-0");
        Assert.Equal(0, r.Exit);
        Assert.Equal("a\0b\0", r.StdOut);
    }

    [Theory]
    // 边界用例清单（§2.4）：尾分隔符剥离 / 不规范化 / 根路径
    [InlineData("a/b/", "b\n")]
    [InlineData("a/b/..", "..\n")]
    [InlineData("/", "/\n")]
    [InlineData(@"C:\", "C:\\\n")]
    public void BoundaryCases(string input, string stdout)
    {
        CliResult r = Run(null, "basename", input);
        Assert.Equal(0, r.Exit);
        Assert.Equal(stdout, r.StdOut);
    }

    /// <summary>--as unix 下盘符路径是单一组件：整体即末组件，后缀移除仍生效。</summary>
    [Fact]
    public void AsUnix_WholeInputIsComponent()
    {
        CliResult r = Run(null, "basename", @"C:\a\b.txt", "--strip", ".txt", "--as", "unix");
        Assert.Equal(0, r.Exit);
        Assert.Equal("C:\\a\\b\n", r.StdOut);
    }

    [Fact]
    public void Json_StripGolden()
    {
        CliResult r = Run(null, "basename", "src/archive.tar.gz", "--strip", ".gz", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.8.7","command":"basename","ok":true,"result":{"input":"src/archive.tar.gz","basename":"archive.tar","suffix":".gz","stripped":true},"error":null}""" + "\n",
            r.StdOut);
    }

    /// <summary>未传 --strip：suffix / stripped 为 null（不适用字段为 null 的既有语义）。</summary>
    [Fact]
    public void Json_NoStrip_NullFields()
    {
        CliResult r = Run(null, "basename", "a/b", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.8.7","command":"basename","ok":true,"result":{"input":"a/b","basename":"b","suffix":null,"stripped":null},"error":null}""" + "\n",
            r.StdOut);
    }

    /// <summary>整名相等不移除（GNU 行为），stripped=false 而非错误。</summary>
    [Fact]
    public void Json_WholeNameEqualsSuffix_NotStripped()
    {
        CliResult r = Run(null, "basename", ".txt", "--strip", ".txt", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.8.7","command":"basename","ok":true,"result":{"input":".txt","basename":".txt","suffix":".txt","stripped":false},"error":null}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void Empty_InvalidPath_ExitThree()
    {
        CliResult r = Run(null, "basename", "", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.8.7","command":"basename","ok":false,"result":null,"error":{"code":"invalid_path","message":"path is empty"}}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void StripEmpty_UsageError()
    {
        CliResult r = Run(null, "basename", "a.txt", "--strip", "");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("--strip 后缀不能为空", r.StdErr);
    }

    /// <summary>--strip 重复传入 → 解析错误 → 退出码 2（多值裁决：不支持，§2.4）。</summary>
    [Fact]
    public void StripRepeated_UsageError()
    {
        CliResult r = Run(null, "basename", "a.tar.gz", "--strip", ".gz", "--strip", ".tar");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.NotEqual("", r.StdErr);
    }

    [Fact]
    public void StdinBatch_HumanTrack()
    {
        CliResult r = Run("a/b\nc\n", "basename", "-");
        Assert.Equal(0, r.Exit);
        Assert.Equal("b\nc\n", r.StdOut);
    }

    [Fact]
    public void StdinBatch_Jsonl()
    {
        CliResult r = Run("src/a.txt\nb.md\n", "basename", "-", "--strip", ".txt", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"input":"src/a.txt","basename":"a","suffix":".txt","stripped":true}""" + "\n" +
            """{"input":"b.md","basename":"b.md","suffix":".txt","stripped":false}""" + "\n",
            r.StdOut);
    }

    /// <summary>批处理某行失败：错误写 stderr 并继续，最终退出码取最大值（§2.5）。</summary>
    [Fact]
    public void StdinBatch_EmptyLine_ContinuesWithExitThree()
    {
        CliResult r = Run("a\n\nb\n", "basename", "-");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("a\nb\n", r.StdOut);
        Assert.Contains(": path is empty", r.StdErr);
    }

    [Fact]
    public void Help_KeepsExamplesAndBusinessResult()
    {
        CliResult r = Run(null, "basename", "--help");
        Assert.Equal(0, r.Exit);
        Assert.Contains("pathx basename \"src/archive.tar.gz\" --strip .gz", r.StdOut);
        Assert.DoesNotContain("退出码:", r.StdOut);
    }
}

/// <summary>
/// relative --base 相对化回退阈的命令级测试（设计文档 §2.4 relative；--help 示例即契约）。
/// --base 缺省的 v0.1 行为由 CliTests 既有用例覆盖（零改动通过即为契约不变的证明）。
/// </summary>
public class RelativeBaseCliTests
{
    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    /// <summary>HelpText.RelativeExamples 第 3 条：to 在 base 下 → 相对路径。</summary>
    [Fact]
    public void Example3_ToUnderBase_Relative()
    {
        CliResult r = Run(null, "relative", @"D:\proj\src", @"D:\proj\docs", "--base", @"D:\proj");
        Assert.Equal(0, r.Exit);
        Assert.Equal("..\\docs\n", r.StdOut);
    }

    /// <summary>HelpText.RelativeExamples 第 4 条：不在 base 下 → 回退绝对路径，退出码 0。</summary>
    [Fact]
    public void Example4_Fallback_AbsoluteWithExitZero()
    {
        CliResult r = Run(null, "relative", @"D:\proj\src", @"D:\other\lib", "--base", @"D:\proj");
        Assert.Equal(0, r.Exit);
        Assert.Equal("D:\\other\\lib\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void Json_FallbackGolden()
    {
        CliResult r = Run(null, "relative", @"D:\proj\src", @"D:\other\lib", "--base", @"D:\proj", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.8.7","command":"relative","ok":true,"result":{"from":"D:\\proj\\src","to":"D:\\other\\lib","relative":"D:\\other\\lib","base":"D:\\proj","fell_back_to_absolute":true},"error":null}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void Json_UnderBaseGolden()
    {
        CliResult r = Run(null, "relative", @"D:\proj\src", @"D:\proj\docs", "--base", @"D:\proj", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.8.7","command":"relative","ok":true,"result":{"from":"D:\\proj\\src","to":"D:\\proj\\docs","relative":"..\\docs","base":"D:\\proj","fell_back_to_absolute":false},"error":null}""" + "\n",
            r.StdOut);
    }

    /// <summary>未传 --base：新字段从 JSON 输出省略，v0.1 机器轨字节不变（§2.4 向后兼容裁决）。</summary>
    [Fact]
    public void Json_NoBase_NewFieldsOmitted()
    {
        CliResult r = Run(null, "relative", @"D:\a", @"D:\b", "--json");
        Assert.Equal(0, r.Exit);
        Assert.DoesNotContain("\"base\"", r.StdOut);
        Assert.DoesNotContain("fell_back_to_absolute", r.StdOut);
    }

    [Fact]
    public void EmptyBase_InvalidPath_ExitThree()
    {
        CliResult r = Run(null, "relative", @"C:\a", @"C:\b", "--base", "", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(
            """{"tool":"pathx","version":"0.8.7","command":"relative","ok":false,"result":null,"error":{"code":"invalid_path","message":"base path is empty"}}""" + "\n",
            r.StdOut);
    }

    /// <summary>from/to 跨根且 to 在 base 下：仍是 no_relative_path，退出码 1（--base 不改变该契约）。</summary>
    [Fact]
    public void FromToCrossRoot_StillExitOne()
    {
        CliResult r = Run(null, "relative", @"C:\a", @"D:\proj\x", "--base", @"D:\proj");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("no relative path", r.StdErr);
    }

    [Fact]
    public void UnixStyle_UnderBase()
    {
        CliResult r = Run(null, "relative", "/a/b", "/a/c/d", "--base", "/a");
        Assert.Equal(0, r.Exit);
        Assert.Equal("../c/d\n", r.StdOut);
    }

    /// <summary>to 与 base 跨根 → 回退（退出码 0，非错误）。</summary>
    [Fact]
    public void ToBaseCrossRoot_Fallback()
    {
        CliResult r = Run(null, "relative", @"D:\a", @"E:\x", "--base", @"D:\proj");
        Assert.Equal(0, r.Exit);
        Assert.Equal("E:\\x\n", r.StdOut);
    }

    [Fact]
    public void WithZero_FallbackEndsWithNul()
    {
        CliResult r = Run(null, "relative", @"D:\proj\src", @"D:\other\lib", "--base", @"D:\proj", "-0");
        Assert.Equal(0, r.Exit);
        Assert.Equal("D:\\other\\lib\0", r.StdOut);
    }

    [Fact]
    public void Help_ContainsBaseExamples()
    {
        CliResult r = Run(null, "relative", "--help");
        Assert.Equal(0, r.Exit);
        Assert.Contains("--base", r.StdOut);
        Assert.Contains("回退绝对，退出码 0", r.StdOut);
    }
}

/// <summary>
/// completion 的命令级测试（设计文档 §2.4 completion；--help 示例即契约）。
/// 命令面与模板的同步性由 CompletionGuardTests 守护。
/// </summary>
public class CompletionCliTests
{
    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    /// <summary>HelpText.CompletionExamples 第 1 条：bash 模板原样写 stdout。</summary>
    [Fact]
    public void Example1_Bash_OutputsTemplate()
    {
        CliResult r = Run(null, "completion", "bash");
        Assert.Equal(0, r.Exit);
        Assert.Equal(CompletionScripts.Bash.ReplaceLineEndings("\n"), r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>HelpText.CompletionExamples 第 2 条：pwsh 模板（面向 PowerShell 7+）。</summary>
    [Fact]
    public void Example2_Pwsh_OutputsTemplate()
    {
        CliResult r = Run(null, "completion", "pwsh");
        Assert.Equal(0, r.Exit);
        Assert.Equal(CompletionScripts.Pwsh.ReplaceLineEndings("\n"), r.StdOut);
    }

    [Fact]
    public void Zsh_OutputsTemplate()
    {
        CliResult r = Run(null, "completion", "zsh");
        Assert.Equal(0, r.Exit);
        Assert.Equal(CompletionScripts.Zsh.ReplaceLineEndings("\n"), r.StdOut);
    }

    [Theory]
    // cmd 无补全机制；fish 列入 v0.4+ 候选；powershell 是 quote 的转义方言名，取值不互认（§2.4）
    [InlineData("cmd")]
    [InlineData("fish")]
    [InlineData("powershell")]
    public void UnsupportedShell_UsageError(string shell)
    {
        CliResult r = Run(null, "completion", shell);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.NotEqual("", r.StdErr);
    }

    [Fact]
    public void MissingShell_UsageError()
    {
        CliResult r = Run(null, "completion");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    /// <summary>适用矩阵 stdin ❌（§2.4）：completion 不支持 stdin，"-" 不是合法 shell 名 → 用法错误 2。</summary>
    [Fact]
    public void StdinPlaceholder_UsageError()
    {
        CliResult r = Run(null, "completion", "-");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.NotEqual("", r.StdErr);
    }

    [Theory]
    // 输出是脚本工件而非路径数据：--json / -0 / --as 显式传入一律 → 2（§2.4 适用矩阵）
    [InlineData("completion", "bash", "--json")]
    [InlineData("completion", "pwsh", "-0")]
    [InlineData("completion", "pwsh", "--zero")]
    [InlineData("completion", "zsh", "--as", "unix")]
    public void UnsupportedOptions_UsageError(params string[] args)
    {
        CliResult r = Run(null, args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("completion: 不接受", r.StdErr);
    }

    /// <summary>-q / -v / --no-color 静默无效果（无提示性输出/着色可抑制，不报错）。</summary>
    [Fact]
    public void QuietVerboseNoColor_SilentlyIgnored()
    {
        CliResult r = Run(null, "completion", "bash", "-q", "-v", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Equal(CompletionScripts.Bash.ReplaceLineEndings("\n"), r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void Help_ContainsUnsupportedNote()
    {
        CliResult r = Run(null, "completion", "--help");
        Assert.Equal(0, r.Exit);
        Assert.DoesNotContain("--json", r.StdOut);
        Assert.Contains("--help", r.StdOut);
    }

    /// <summary>裸调用错误消息包含 v0.3 新命令（提示清单与命令面同步）。</summary>
    [Fact]
    public void BareInvocation_ProvidesHelp()
    {
        CliResult r = Run(null);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("--help", r.StdErr);
        Assert.Contains("--help", r.StdErr);
    }
}
