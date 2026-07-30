using Pathx;

namespace Pathx.Tests;

/// <summary>
/// v0.3 词法核心的纯函数测试之一：basename（设计文档 §2.4 basename）。
/// 零 I/O，任意平台均可运行任意风格路径用例（§7）。
/// </summary>
public class BasenameTests
{
    private static BasenameResult Basename(string input, string? strip = null,
        PathStyle style = PathStyle.Auto, char sep = '/')
        => PathLexical.Basename(input, style, sep, strip);

    [Theory]
    // 常规提取与尾分隔符剥离（对齐 GNU：a/b/ → b）
    [InlineData("a/b", "b")]
    [InlineData("a/b/", "b")]
    [InlineData("a/b//", "b")]
    [InlineData(@"C:\proj\main.cpp", "main.cpp")]
    [InlineData(@"C:\proj\src\", "src")]
    // 不做规范化：. 与 .. 按字面返回（需要折叠先接 normalize）
    [InlineData("a/b/..", "..")]
    [InlineData("a/.", ".")]
    // 无分隔符输入整体即末组件
    [InlineData("main.cpp", "main.cpp")]
    public void Extract_Auto(string input, string expected)
    {
        BasenameResult r = Basename(input);
        Assert.Equal(expected, r.Basename);
        Assert.Equal(input, r.Input);
        // 未传 --strip：suffix / stripped 均为 null（不适用字段为 null 的既有语义）
        Assert.Null(r.Suffix);
        Assert.Null(r.Stripped);
    }

    [Theory]
    // 匹配移除（Ordinal）；链式后缀整段匹配也可一次移除
    [InlineData("src/archive.tar.gz", ".gz", "archive.tar", true)]
    [InlineData("a.tar.gz", ".tar.gz", "a", true)]
    // 整名相等不移除（GNU：basename .txt .txt → .txt）
    [InlineData(".txt", ".txt", ".txt", false)]
    // 不匹配原样返回（非错误）
    [InlineData("x.txt", ".md", "x.txt", false)]
    // Ordinal 大小写敏感：.TXT 不匹配 .txt
    [InlineData(@"C:\proj\Main.TXT", ".txt", "Main.TXT", false)]
    // suffix 含分隔符 → 永不匹配末组件 → 原样返回
    [InlineData("a/b.txt", "/b.txt", "b.txt", false)]
    public void Strip_OrdinalRules(string input, string strip, string expected, bool stripped)
    {
        BasenameResult r = Basename(input, strip);
        Assert.Equal(expected, r.Basename);
        Assert.Equal(strip, r.Suffix);
        Assert.Equal(stripped, r.Stripped);
    }

    [Theory]
    // 根路径（无组件）→ 输出根本身，输出跟随分隔符风格
    [InlineData("/", '/', "/")]
    [InlineData(@"C:\", '\\', @"C:\")]
    [InlineData("C:/", '\\', @"C:\")]
    [InlineData(@"\\server\share", '\\', @"\\server\share")]
    public void Root_ReturnsRootItself(string input, char sep, string expected)
    {
        BasenameResult r = Basename(input, sep: sep);
        Assert.Equal(expected, r.Basename);
    }

    [Fact]
    public void Root_StripDoesNotApply()
    {
        // --strip 对根输出不生效（stripped=false，§2.4）
        BasenameResult r = Basename("/", strip: "/");
        Assert.Equal("/", r.Basename);
        Assert.False(r.Stripped);
    }

    [Fact]
    public void AsUnix_WindowsPathIsSingleComponent()
    {
        // POSIX 规则下 \ 是普通字符：整体是单一组件，后缀移除仍生效
        BasenameResult r = Basename(@"C:\a\b.txt", ".txt", PathStyle.Unix);
        Assert.Equal(@"C:\a\b", r.Basename);
        Assert.True(r.Stripped);
    }

    [Fact]
    public void Empty_ThrowsInvalidPath()
    {
        PathxException e = Assert.Throws<PathxException>(() => Basename(""));
        Assert.Equal("invalid_path", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    [Fact]
    public void EmptyStrip_ThrowsInvalidPath()
    {
        // CLI 层空 --strip 是用法错误（退出码 2，§2.4）；纯函数防御内部误用：
        // 空后缀会产生 Stripped=true 但名字不变的混淆状态，直接抛 invalid_path（3）
        PathxException e = Assert.Throws<PathxException>(() => Basename("a/b.txt", ""));
        Assert.Equal("invalid_path", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }
}

/// <summary>
/// v0.3 词法核心的纯函数测试之二：relative --base 回退阈（设计文档 §2.4 relative）。
/// </summary>
public class RelativeWithBaseTests
{
    private const string Cwd = @"C:\base";

    private static RelativeResult Relative(string from, string to, string? thresholdBase,
        PathStyle style = PathStyle.Auto, char sep = '\\')
        => PathLexical.RelativeWithBase(from, to, thresholdBase, style, Cwd, PathStyle.Auto, sep);

    [Fact]
    public void NoBase_MatchesV1ContractWithNullFields()
    {
        // --base 缺省：行为与 v0.1 逐字一致，schema 新字段均为 null（§2.4）
        RelativeResult r = Relative(@"D:\Project\src", @"D:\Project\tests", null);
        Assert.Equal(@"..\tests", r.Relative);
        Assert.Null(r.Base);
        Assert.Null(r.FellBackToAbsolute);
    }

    [Fact]
    public void ToUnderBase_OutputsRelative()
    {
        RelativeResult r = Relative(@"D:\proj\src", @"D:\proj\docs", @"D:\proj");
        Assert.Equal(@"..\docs", r.Relative);
        Assert.Equal(@"D:\proj", r.Base);
        Assert.False(r.FellBackToAbsolute);
    }

    [Fact]
    public void ToOutsideBase_FallsBackToAbsolute()
    {
        // 回退是合法结果非错误：relative 字段承载 to 的绝对化+规范化形态
        RelativeResult r = Relative(@"D:\proj\src", @"D:\other\lib", @"D:\proj");
        Assert.Equal(@"D:\other\lib", r.Relative);
        Assert.Equal(@"D:\proj", r.Base);
        Assert.True(r.FellBackToAbsolute);
    }

    [Fact]
    public void ToEqualsBase_CountsAsUnder()
    {
        // to 等于 base 自身也算“在 base 下”（§2.4）
        RelativeResult r = Relative(@"D:\proj\src", @"D:\proj", @"D:\proj");
        Assert.Equal("..", r.Relative);
        Assert.False(r.FellBackToAbsolute);
    }

    [Fact]
    public void SameNamePrefix_IsNotUnder()
    {
        // D:\proj2 不在 base D:\proj 下：逐组件比较而非字符串前缀
        RelativeResult r = Relative(@"D:\proj\src", @"D:\proj2\x", @"D:\proj");
        Assert.Equal(@"D:\proj2\x", r.Relative);
        Assert.True(r.FellBackToAbsolute);
    }

    [Fact]
    public void WindowsRoot_UnderCheckIgnoresCase()
    {
        // Windows 风格根 OrdinalIgnoreCase（与 relative 既有比较原语同源）
        RelativeResult r = Relative(@"D:\proj\src", @"D:\PROJ\x", @"d:\proj");
        Assert.Equal(@"..\x", r.Relative);
        Assert.False(r.FellBackToAbsolute);
    }

    [Fact]
    public void UnixRoot_UnderCheckCaseSensitive()
    {
        RelativeResult r = Relative("/a/b", "/A/x", "/a", PathStyle.Auto, '/');
        Assert.Equal("/A/x", r.Relative);
        Assert.True(r.FellBackToAbsolute);
    }

    [Fact]
    public void ToAndBaseCrossRoot_FallsBack()
    {
        // to 与 base 不同根 → 必不在 base 下 → 回退（退出码 0，非错误）
        RelativeResult r = Relative(@"D:\a", @"E:\x", @"D:\proj");
        Assert.Equal(@"E:\x", r.Relative);
        Assert.True(r.FellBackToAbsolute);
    }

    [Fact]
    public void FromToCrossRoot_ToUnderBase_StillThrowsNoRelativePath()
    {
        // --base 不改变既有跨根错误契约（退出码 1）
        PathxException e = Assert.Throws<PathxException>(
            () => Relative(@"C:\a", @"D:\proj\x", @"D:\proj"));
        Assert.Equal("no_relative_path", e.Code);
        Assert.Equal(ExitCodes.ResultNo, e.ExitCode);
    }

    [Fact]
    public void EmptyBase_ThrowsInvalidPath()
    {
        PathxException e = Assert.Throws<PathxException>(
            () => Relative(@"C:\a", @"C:\b", ""));
        Assert.Equal("invalid_path", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    [Fact]
    public void RelativeBase_AbsolutizedAgainstCwd()
    {
        // base 为相对路径 → 先基于 cwd（C:\base）绝对化
        RelativeResult r = Relative(@"C:\base\rel\src", @"C:\base\rel\docs", "rel");
        Assert.Equal(@"..\docs", r.Relative);
        Assert.Equal(@"C:\base\rel", r.Base);
        Assert.False(r.FellBackToAbsolute);
    }

    [Fact]
    public void BaseIsNormalized_InResult()
    {
        // base 输出为绝对化+规范化形态
        RelativeResult r = Relative(@"D:\proj\src", @"D:\proj\docs", @"D:\proj\x\..");
        Assert.Equal(@"D:\proj", r.Base);
        Assert.Equal(@"..\docs", r.Relative);
    }
}
