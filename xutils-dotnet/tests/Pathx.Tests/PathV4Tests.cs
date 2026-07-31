using System.Text.Json;
using Pathx;

namespace Pathx.Tests;

/// <summary>
/// v0.4 边界测试强化（设计文档 §7.1 必测清单）：全部预期行为由 §2.1–§2.5/§5 既有词法规则推导，
/// 不引入任何新行为——本类是断言强化而非行为变更。命名对齐既有 PathV2Tests / PathV3Tests 惯例。
/// </summary>
public class UnicodeBoundaryTests
{
    // 代理对（BMP 外码位，UTF-16 各占 2 个 char）与 ZWJ 序列常量
    private const string Grin = "\U0001F600";            // 😀
    private const string Folder = "\U0001F4C1";          // 📁
    private const string Star = "\U0001F31F";            // 🌟
    private const string Family = "\U0001F468\u200D\U0001F469\u200D\U0001F467"; // 👨‍👩‍👧（ZWJ 序列）

    /// <summary>前置断言：这些字面量确实是代理对 / ZWJ 序列（下文断言的前提）。</summary>
    [Fact]
    public void Fixtures_AreSurrogatePairsAndZwjSequence()
    {
        Assert.Equal(2, Grin.Length);                     // 单码位 = 2 个 UTF-16 char
        Assert.Equal(8, Family.Length);                   // 3 个代理对 + 2 个 ZWJ
        Assert.Contains('\u200D', Family);
    }

    /// <summary>emoji 是不透明字符序列：代理对不拆分、不正规化，折叠规则与 ASCII 一致（§5）。</summary>
    [Fact]
    public void Normalize_EmojiComponent_IsOpaque()
    {
        Assert.Equal($"{Grin}/b", PathLexical.Normalize($"{Grin}/a/../b", PathStyle.Auto, '/'));
        Assert.Equal($"{Grin}/{Grin}", PathLexical.Normalize($"{Grin}/./{Grin}/", PathStyle.Auto, '/'));
    }

    /// <summary>extensions 切分仅按 . 字符（§2.2），emoji 组件与 emoji 扩展名均不影响切分。</summary>
    [Fact]
    public void Split_EmojiPathAndExtension()
    {
        SplitResult r = PathLexical.Split($@"C:\{Folder}\file.{Star}.txt", PathStyle.Auto, '\\');
        Assert.Equal("windows", r.Kind);
        Assert.Equal(@"C:\", r.Root);
        Assert.Equal($@"C:\{Folder}", r.Dir);
        Assert.Equal([Folder, $"file.{Star}.txt"], r.Components);
        Assert.Equal($"file.{Star}.txt", r.FileName);
        Assert.Equal($"file.{Star}", r.Stem);
        Assert.Equal("txt", r.Extension);
        Assert.Equal([Star, "txt"], r.Extensions!);
    }

    /// <summary>ZWJ 序列在 basename --strip 下原样保留（Ordinal 后缀匹配，不触碰序列内部）。</summary>
    [Fact]
    public void Basename_ZwjSequence_StripsSuffixOnly()
    {
        BasenameResult r = PathLexical.Basename($"{Family}.txt", PathStyle.Auto, '/', ".txt");
        Assert.Equal(Family, r.Basename);
        Assert.True(r.Stripped);
        Assert.Equal(8, r.Basename.Length); // ZWJ 与代理对均未被拆解
    }

    /// <summary>emoji 路径的 CLI 端到端（人类轨与 JSON 轨均原样回写）。</summary>
    [Fact]
    public void Cli_EmojiPath_RoundTrips()
    {
        CliResult r = CliRunner.Run("", "normalize", $"{Grin}/a/../b");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal($"{Grin}/b\n", r.StdOut);

        CliResult json = CliRunner.Run("", "basename", $"{Family}.txt", "--strip", ".txt", "--json");
        Assert.Equal(ExitCodes.Ok, json.Exit);
        // 机器轨断言绕开转义形态直接比较值：v0.1 起的宽松转义器下 BMP 字符字面输出、
        // BMP 之外的码位（emoji）以 \uXXXX 代理对转义，两者 JSON 语义等价；
        // 机器轨字节形态属 v0.1–v0.3 兼容性红线，不在 v0.4 变更范围内
        using JsonDocument document = JsonDocument.Parse(json.StdOut);
        JsonElement result = document.RootElement.GetProperty("result");
        Assert.Equal(Family, result.GetProperty("basename").GetString());
        Assert.Equal($"{Family}.txt", result.GetProperty("input").GetString());
    }
}

/// <summary>
/// NFC / NFD 显式不做 Unicode 规范化（§7.1）：词法比较是 Ordinal / OrdinalIgnoreCase 码位比较，
/// 与文件系统的规范化行为差异属物理层职责，词法层显式不接管。
/// </summary>
public class NormalizationFormBoundaryTests
{
    private const string Nfc = "caf\u00E9";        // café（é = U+00E9）
    private const string Nfd = "cafe\u0301";      // café（e + U+0301 组合尖音符）

    /// <summary>前置断言：两者同形但码位不同（本类全部断言的前提）。</summary>
    [Fact]
    public void Fixtures_AreCanonicallyEquivalentButNotOrdinalEqual()
    {
        Assert.NotEqual(Nfc, Nfd, StringComparer.Ordinal);
        Assert.Equal(4, Nfc.Length);
        Assert.Equal(5, Nfd.Length);
    }

    /// <summary>normalize 各自原码位回写，不做任何规范化转换。</summary>
    [Fact]
    public void Normalize_KeepsOriginalCodePoints()
    {
        Assert.Equal($"/a/{Nfc}", PathLexical.Normalize($"/a/./{Nfc}", PathStyle.Unix, '/'));
        Assert.Equal($"/a/{Nfd}", PathLexical.Normalize($"/a/./{Nfd}", PathStyle.Unix, '/'));
    }

    /// <summary>same（词法）判 different：Ordinal 码位比较不含 Unicode 规范化（§2.3）。</summary>
    [Fact]
    public void SameLexical_NfcVersusNfd_IsDifferent()
    {
        SameResult r = PathLexical.SameLexical(
            $"/a/{Nfc}", $"/a/{Nfd}", PathStyle.Unix, "/base", PathStyle.Unix, '/', forceIgnoreCase: false);
        Assert.False(r.Same);
        // --ci 也不改变结论：OrdinalIgnoreCase 仍是码位级比较
        SameResult ci = PathLexical.SameLexical(
            $"/a/{Nfc}", $"/a/{Nfd}", PathStyle.Unix, "/base", PathStyle.Unix, '/', forceIgnoreCase: true);
        Assert.False(ci.Same);
    }

    /// <summary>basename --strip：NFC 后缀不匹配 NFD 末组件（Ordinal，§2.4）。</summary>
    [Fact]
    public void Basename_NfcSuffixDoesNotMatchNfdName()
    {
        BasenameResult mismatch = PathLexical.Basename($"x/{Nfd}", PathStyle.Auto, '/', "\u00E9");
        Assert.Equal(Nfd, mismatch.Basename);
        Assert.False(mismatch.Stripped);
        // 同一 NFD 序列内按码位匹配则成立（组合符本身可作后缀）
        BasenameResult match = PathLexical.Basename($"x/{Nfd}", PathStyle.Auto, '/', "\u0301");
        Assert.Equal("cafe", match.Basename);
        Assert.True(match.Stripped);
    }

    /// <summary>same 的 CLI 端到端：退出码 1（“不同”是合法判定结果，§2.3）。</summary>
    [Fact]
    public void Cli_Same_NfcVersusNfd_ExitsOne()
    {
        CliResult r = CliRunner.Run("", "same", $"/a/{Nfc}", $"/a/{Nfd}", "--as", "unix");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("different\n", r.StdOut);
    }
}

/// <summary>
/// 超长路径（§7.1）：纯词法字符串操作无 MAX_PATH / NT 路径长度上限概念
/// （§1 不触碰文件系统、§7 自建解析不经 Win32 API），结果与短路径同规则，不截断不报错。
/// </summary>
public class LongPathBoundaryTests
{
    /// <summary>>260 字符盘符路径：normalize 与短路径同规则。</summary>
    [Fact]
    public void Normalize_Over260_SameRules()
    {
        string deep = string.Join('\\', Enumerable.Repeat("segment", 50)); // 50 * 8 - 1 = 399 字符
        string input = $@"C:\{deep}";
        Assert.True(input.Length > 260);
        Assert.Equal(input, PathLexical.Normalize(input, PathStyle.Auto, '\\'));

        // 含 .. 折叠后仍 > 260
        string folded = PathLexical.Normalize($@"C:\{deep}\x\..\y", PathStyle.Auto, '\\');
        Assert.Equal($@"C:\{deep}\y", folded);
        Assert.True(folded.Length > 260);
    }

    /// <summary>>260 字符路径的 split / isabs：结构判定不受长度影响。</summary>
    [Fact]
    public void SplitAndIsAbs_Over260()
    {
        string deep = string.Join('\\', Enumerable.Repeat("segment", 50));
        string input = $@"C:\{deep}\file.tar.gz";
        Assert.True(input.Length > 260);

        SplitResult split = PathLexical.Split(input, PathStyle.Auto, '\\');
        Assert.Equal("windows", split.Kind);
        Assert.Equal(@"C:\", split.Root);
        Assert.Equal(51, split.Components.Length);
        Assert.Equal("file.tar.gz", split.FileName);
        Assert.Equal(["tar", "gz"], split.Extensions!);

        IsAbsResult isabs = PathLexical.IsAbs(input, PathStyle.Auto);
        Assert.True(isabs.Absolute);
        Assert.Equal("windows", isabs.Kind);
    }

    /// <summary>>32767 字符路径：线性处理正常返回（仅断言正确性，性能非断言目标）。</summary>
    [Fact]
    public void Normalize_Over32767()
    {
        string huge = new('a', 40000);
        string result = PathLexical.Normalize($"/x/../{huge}", PathStyle.Unix, '/');
        Assert.Equal($"/{huge}", result);
        Assert.Equal(40001, result.Length);
    }

    /// <summary>\\?\ 前缀的超长路径同规则（§5 前缀保留）。</summary>
    [Fact]
    public void Normalize_LongPathPrefix_Over32767()
    {
        string huge = new('b', 40000);
        string result = PathLexical.Normalize($@"\\?\C:\x\..\{huge}", PathStyle.Auto, '\\');
        Assert.Equal($@"\\?\C:\{huge}", result);
    }

    /// <summary>stdin 批处理单记录超长（行协议与 NUL 协议各一，§2.5/§2.6）。</summary>
    [Fact]
    public void Cli_StdinBatch_HugeSingleRecord()
    {
        string huge = new('c', 40000);
        CliResult line = CliRunner.Run($"/x/../{huge}\n", "normalize", "-", "--as", "unix");
        Assert.Equal(ExitCodes.Ok, line.Exit);
        Assert.Equal($"/{huge}\n", line.StdOut);

        CliResult nul = CliRunner.Run($"/x/../{huge}\0", "normalize", "-", "--read0", "--as", "unix");
        Assert.Equal(ExitCodes.Ok, nul.Exit);
        Assert.Equal($"/{huge}\n", nul.StdOut);
    }
}

/// <summary>
/// 仅空白字符组件（§7.1）：空白既不是分隔符也不是空——" " 是合法组件
/// （不同于空字符串 → invalid_path 的既有裁决），原样保留不修剪；
/// Windows API 的尾随空格/点剪裁是物理层行为，词法层不模拟。
/// </summary>
public class WhitespaceComponentBoundaryTests
{
    [Fact]
    public void Normalize_SpaceComponent_IsKept()
    {
        Assert.Equal("a/ /b", PathLexical.Normalize("a/ /b", PathStyle.Auto, '/'));
        Assert.Equal("a/ ", PathLexical.Normalize("a/ /", PathStyle.Auto, '/')); // 尾部分隔符去除，空格组件保留
        Assert.Equal(@"C:\ \x", PathLexical.Normalize(@"C:\ \.\x", PathStyle.Auto, '\\'));
    }

    /// <summary>全角空格（U+3000）同样是普通字符，basename 原样取出。</summary>
    [Fact]
    public void Basename_IdeographicSpace()
    {
        BasenameResult r = PathLexical.Basename("a/\u3000", PathStyle.Auto, '/', null);
        Assert.Equal("\u3000", r.Basename);
        Assert.Null(r.Suffix);
        Assert.Null(r.Stripped);
    }

    /// <summary>split " "：单一相对组件（不是空路径），dir 为 null（§2.2）。</summary>
    [Fact]
    public void Split_SingleSpace()
    {
        SplitResult r = PathLexical.Split(" ", PathStyle.Auto, '/');
        Assert.Equal("relative", r.Kind);
        Assert.Null(r.Root);
        Assert.Null(r.Dir);
        Assert.Equal([" "], r.Components);
        Assert.Equal(" ", r.FileName);
        Assert.Equal(" ", r.Stem);
        Assert.Null(r.Extension);
        Assert.Equal([], r.Extensions!);
    }

    /// <summary>isabs " "：相对（退出码 1），与空字符串（退出码 3）显式区分。</summary>
    [Fact]
    public void IsAbs_SingleSpace_IsRelative()
    {
        IsAbsResult r = PathLexical.IsAbs(" ", PathStyle.Auto);
        Assert.False(r.Absolute);
        Assert.Equal("relative", r.Kind);

        CliResult cli = CliRunner.Run("", "isabs", " ");
        Assert.Equal(ExitCodes.ResultNo, cli.Exit);
        Assert.Equal("false\n", cli.StdOut);

        // 对照：空字符串是 invalid_path（退出码 3，既有裁决）
        CliResult empty = CliRunner.Run("", "isabs", "");
        Assert.Equal(ExitCodes.InvalidInput, empty.Exit);
    }
}

/// <summary>
/// UNC 边界补充（§7.1）：既有拆根规则（SplitUncRoot：share 缺失时 server 单独成根）、
/// 根之上 .. 吸收（§2.2）、分隔符风格不影响 same 同一性（§2.3）。
/// </summary>
public class UncBoundaryTests
{
    /// <summary>\\server（无 share）：kind=unc、root=\\server、组件为空。</summary>
    [Fact]
    public void ServerWithoutShare_IsRootItself()
    {
        SplitResult split = PathLexical.Split(@"\\server", PathStyle.Auto, '\\');
        Assert.Equal("unc", split.Kind);
        Assert.Equal(@"\\server", split.Root);
        Assert.Null(split.Dir);
        Assert.Equal([], split.Components);
        Assert.Null(split.FileName);
        Assert.Null(split.Stem);
        Assert.Null(split.Extension);
        Assert.Null(split.Extensions);

        IsAbsResult isabs = PathLexical.IsAbs(@"\\server", PathStyle.Auto);
        Assert.True(isabs.Absolute);
        Assert.Equal("unc", isabs.Kind);

        Assert.Equal(@"\\server", PathLexical.Normalize(@"\\server", PathStyle.Auto, '\\'));
        // 尾随分隔符形态：share 缺失时 SplitUncRoot 把 "server\" 整体作根，根路径不去尾分隔符
        // （§2.2“去除尾部分隔符（根路径除外）”的既有例外）——v0.1 词法核心行为，此处仅固定现状
        Assert.Equal(@"\\server\", PathLexical.Normalize(@"\\server\", PathStyle.Auto, '\\'));
    }

    /// <summary>\\server\share 恰为根：无组件，根之上的 .. 被吸收。</summary>
    [Fact]
    public void ServerShare_IsExactlyRoot()
    {
        SplitResult split = PathLexical.Split(@"\\server\share", PathStyle.Auto, '\\');
        Assert.Equal("unc", split.Kind);
        Assert.Equal(@"\\server\share", split.Root);
        Assert.Equal([], split.Components);
        Assert.Null(split.FileName);

        Assert.Equal(@"\\server\share", PathLexical.Normalize(@"\\server\share\", PathStyle.Auto, '\\'));
        Assert.Equal(@"\\server\share\x", PathLexical.Normalize(@"\\server\share\..\..\x", PathStyle.Auto, '\\'));
    }

    /// <summary>正斜杠 UNC：分隔符风格不影响 same 同一性；convert --to windows 还原反斜杠形态。</summary>
    [Fact]
    public void ForwardSlashUnc_SameAndConvert()
    {
        SameResult same = PathLexical.SameLexical(
            "//server/share/x", @"\\server\share\x",
            PathStyle.Auto, @"C:\base", PathStyle.Auto, '\\', forceIgnoreCase: false);
        Assert.True(same.Same);
        Assert.True(same.IgnoreCase); // 两侧均为 Windows 风格根 → 默认忽略大小写（§2.3）

        ConvertResult converted = PathConvert.Convert(
            "//server/share/x", PathConvert.ToWindowsStyle, preserveCase: false);
        Assert.Equal(@"\\server\share\x", converted.Converted);
    }

    /// <summary>\\?\UNC\server\share：前缀原样保留，kind=unc（§5 前缀保留）。</summary>
    [Fact]
    public void LongPathUncPrefix_IsAbsAndSplit()
    {
        IsAbsResult isabs = PathLexical.IsAbs(@"\\?\UNC\server\share", PathStyle.Auto);
        Assert.True(isabs.Absolute);
        Assert.Equal("unc", isabs.Kind);

        SplitResult root = PathLexical.Split(@"\\?\UNC\server\share", PathStyle.Auto, '\\');
        Assert.Equal("unc", root.Kind);
        Assert.Equal(@"\\?\UNC\server\share", root.Root);
        Assert.Equal([], root.Components);

        // 带组件时前缀仍原样（即使输出风格为 /，长路径前缀语法固定反斜杠）
        SplitResult withParts = PathLexical.Split(@"\\?\UNC\server\share\a\b.txt", PathStyle.Auto, '/');
        Assert.Equal(@"\\?\UNC\server\share", withParts.Root);
        Assert.Equal(["a", "b.txt"], withParts.Components);
        Assert.Equal("b.txt", withParts.FileName);
    }

    /// <summary>POSIX 解释下 //server/share 是实现定义的 // 根，与 UNC 判定无关（§2.1）。</summary>
    [Fact]
    public void PosixInterpretation_DoubleSlashRoot()
    {
        SplitResult r = PathLexical.Split("//server/share", PathStyle.Unix, '/');
        Assert.Equal("unix", r.Kind);
        Assert.Equal("//", r.Root);
        Assert.Equal(["server", "share"], r.Components);
    }
}

/// <summary>
/// 盘符相对形式交叉验证（§7.1）：v0.1 既定行为把 C: 解释为根 C:\（§2.3 isabs 裁决记录）；
/// normalize 另受“无分隔符输入原样输出”的既有规则约束（§2.1 显式声明），两条规则并存。
/// </summary>
public class DriveRelativeBoundaryTests
{
    [Fact]
    public void Split_DriveRelative_TreatsDriveAsRoot()
    {
        SplitResult r = PathLexical.Split("C:foo", PathStyle.Auto, '\\');
        Assert.Equal("windows", r.Kind);
        Assert.Equal(@"C:\", r.Root);
        Assert.Equal(@"C:\", r.Dir); // 单一组件的 dir 即根
        Assert.Equal(["foo"], r.Components);
        Assert.Equal("foo", r.FileName);
    }

    /// <summary>normalize "C:foo"：无分隔符 → 原样输出（§2.1 显式规则，优先于根渲染）。</summary>
    [Fact]
    public void Normalize_DriveRelative_NoSeparator_ReturnsAsIs()
    {
        Assert.Equal("C:foo", PathLexical.Normalize("C:foo", PathStyle.Auto, '\\'));
        // 一旦出现分隔符即按根 C:\ 渲染
        Assert.Equal(@"C:\foo\b", PathLexical.Normalize(@"C:foo\.\b", PathStyle.Auto, '\\'));
    }

    /// <summary>absolute "C:foo"：已带根（C:\）→ 仅规范化，不拼接 base。</summary>
    [Fact]
    public void Absolute_DriveRelative_IgnoresBase()
    {
        string r = PathLexical.Absolute("C:foo", PathStyle.Auto, @"D:\ignored", PathStyle.Auto, '\\');
        Assert.Equal(@"C:\foo", r);
    }

    /// <summary>isabs "C:foo" → true/windows（既有 v0.2 裁决，此处交叉复核）。</summary>
    [Fact]
    public void IsAbs_DriveRelative_IsAbsolute()
    {
        IsAbsResult r = PathLexical.IsAbs("C:foo", PathStyle.Auto);
        Assert.True(r.Absolute);
        Assert.Equal("windows", r.Kind);
    }

    /// <summary>--as unix 下 C:foo 是单一相对组件（POSIX 不识别盘符，§2.1）。</summary>
    [Fact]
    public void PosixInterpretation_DriveRelative_IsRelative()
    {
        IsAbsResult r = PathLexical.IsAbs("C:foo", PathStyle.Unix);
        Assert.False(r.Absolute);
        Assert.Equal("relative", r.Kind);
    }

    /// <summary>CLI 端到端交叉：split / normalize / absolute / isabs 结论一致（§7.1）。</summary>
    [Fact]
    public void Cli_DriveRelative_CrossCommands()
    {
        CliResult split = CliRunner.Run("", "split", "C:foo", "--json", "--as", "windows");
        Assert.Equal(ExitCodes.Ok, split.Exit);
        Assert.Contains("\"root\":\"C:\\\\\"", split.StdOut);

        CliResult normalize = CliRunner.Run("", "normalize", "C:foo");
        Assert.Equal(ExitCodes.Ok, normalize.Exit);
        Assert.Equal("C:foo\n", normalize.StdOut);

        CliResult isabs = CliRunner.Run("", "isabs", "C:foo");
        Assert.Equal(ExitCodes.Ok, isabs.Exit);
        Assert.Equal("true\n", isabs.StdOut);
    }
}

/// <summary>
/// 控制字符路径（§7.1）：词法层透明传递；uri 按 RFC 3986 百分号编码（\t → %09）；
/// quote 按各 shell 引用规则（非换行/回车控制符不触发 unquotable）。
/// </summary>
public class ControlCharBoundaryTests
{
    private const string Tab = "\t";
    private const string Esc = "\u001B";

    [Fact]
    public void Normalize_ControlChars_ArePassedThrough()
    {
        Assert.Equal($"a/{Tab}b/c", PathLexical.Normalize($"a/{Tab}b/./c", PathStyle.Auto, '/'));
        Assert.Equal($"/x/{Esc}", PathLexical.Normalize($"/x/y/../{Esc}", PathStyle.Unix, '/'));
        // 控制字符不是分隔符，也不构成空组件
        SplitResult split = PathLexical.Split($"a/{Esc}", PathStyle.Auto, '/');
        Assert.Equal([$"a", Esc], split.Components);
        Assert.Equal(Esc, split.FileName);
    }

    /// <summary>uri：\t 与 ESC 均非 unreserved 字符 → 百分号编码（RFC 3986，§2.3）。</summary>
    [Fact]
    public void Uri_ControlChars_ArePercentEncoded()
    {
        UriResult tab = PathUri.Encode($@"C:\a{Tab}b", @"C:\base", PathStyle.Auto);
        Assert.Equal("file:///C:/a%09b", tab.Uri);

        UriResult esc = PathUri.Encode($@"C:\a{Esc}b", @"C:\base", PathStyle.Auto);
        Assert.Equal("file:///C:/a%1Bb", esc.Uri);

        // 反向解码回原控制字符（往返一致）
        UriResult back = PathUri.Decode("file:///C:/a%09b");
        Assert.Equal($@"C:\a{Tab}b", back.Path);
    }

    /// <summary>quote：控制字符触发引用包裹，但非换行/回车不触发 unquotable（§2.3）。</summary>
    [Fact]
    public void Quote_ControlChars_AreQuotedNotRejected()
    {
        Assert.Equal($"'a{Tab}b'", PathQuote.Quote($"a{Tab}b", PathQuote.Bash, raw: false).Quoted);
        Assert.Equal($"'a{Esc}b'", PathQuote.Quote($"a{Esc}b", PathQuote.PowerShell, raw: false).Quoted);
        Assert.Equal($"\"a{Esc}b\"", PathQuote.Quote($"a{Esc}b", PathQuote.Cmd, raw: false).Quoted);
        // raw 模式：bash 逐字符转义（控制字符前置反斜杠），powershell 保留原样
        Assert.Equal($"a\\{Tab}b", PathQuote.Quote($"a{Tab}b", PathQuote.Bash, raw: true).Quoted);
        Assert.Equal($"a{Esc}b", PathQuote.Quote($"a{Esc}b", PathQuote.PowerShell, raw: true).Quoted);
    }

    /// <summary>对照：换行/回车才触发 unquotable（退出码 3，§2.3 既有裁决）。</summary>
    [Fact]
    public void Quote_NewlineStillUnquotable()
    {
        PathxException cmd = Assert.Throws<PathxException>(
            () => PathQuote.Quote("a\nb", PathQuote.Cmd, raw: false));
        Assert.Equal(ExitCodes.InvalidInput, cmd.ExitCode);

        PathxException bashRaw = Assert.Throws<PathxException>(
            () => PathQuote.Quote("a\rb", PathQuote.Bash, raw: true));
        Assert.Equal(ExitCodes.InvalidInput, bashRaw.ExitCode);
    }

    /// <summary>CLI 端到端：含 \t 的路径经 uri 与 quote 的机器轨输出（JSON 转义可字节级断言）。</summary>
    [Fact]
    public void Cli_ControlChars_MachineTrack()
    {
        CliResult uri = CliRunner.Run("", "uri", $@"C:\a{Tab}b", "--json");
        Assert.Equal(ExitCodes.Ok, uri.Exit);
        Assert.Contains("\"uri\":\"file:///C:/a%09b\"", uri.StdOut);

        CliResult quote = CliRunner.Run("", "quote", $"a{Tab}b", "--shell", "bash", "--json");
        Assert.Equal(ExitCodes.Ok, quote.Exit);
        Assert.Contains("\"quoted\":\"'a\\tb'\"", quote.StdOut);
    }
}
