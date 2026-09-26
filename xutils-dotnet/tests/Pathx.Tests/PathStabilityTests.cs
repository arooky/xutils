using Pathx;

namespace Pathx.Tests;

/// <summary>
/// v0.7 稳定化性质测试：只锁定适用域已经写明的不变量。
/// 不要求任意变换之后逐字往返；无分隔符的盘符相对形式（<c>C:foo</c>）保持既定分歧。
/// </summary>
public class PathStabilityTests
{
    /// <summary>
    /// 规范化幂等：同一 style 下再规范化一次不得改变结果。
    /// 覆盖根、尾分隔符、点段、UNC、长路径前缀与 POSIX <c>//</c>；不含“往返等于原串”。
    /// </summary>
    [Theory]
    [InlineData(PathStyle.Auto, "./src/../src/main.cpp")]
    [InlineData(PathStyle.Auto, @"C:\proj\.\a\..\b\")]
    [InlineData(PathStyle.Auto, "foo/bar/")]
    [InlineData(PathStyle.Auto, "/../x")]
    [InlineData(PathStyle.Auto, "../x")]
    [InlineData(PathStyle.Auto, "a/../../b")]
    [InlineData(PathStyle.Auto, @"\\server\share\..\x")]
    [InlineData(PathStyle.Auto, @"\\server\")]
    [InlineData(PathStyle.Auto, @"\\server")]
    [InlineData(PathStyle.Auto, @"\\?\C:\foo\.\bar")]
    [InlineData(PathStyle.Auto, @"\\?\UNC\server\share\a\..")]
    [InlineData(PathStyle.Unix, "//foo/../bar")]
    [InlineData(PathStyle.Unix, "///foo//bar")]
    [InlineData(PathStyle.Unix, @"src\..\lib")]
    [InlineData(PathStyle.Auto, "C:foo")]
    [InlineData(PathStyle.Auto, "C:..")]
    [InlineData(PathStyle.Auto, ".")]
    [InlineData(PathStyle.Auto, "..")]
    [InlineData(PathStyle.Auto, "foo")]
    [InlineData(PathStyle.Auto, "中文/./目录/../文件")]
    [InlineData(PathStyle.Windows, "a//b/./c/")]
    public void Normalize_IsIdempotent(PathStyle style, string input)
    {
        char sep = PathLexical.DetectSeparator(style, '/', input);
        string once = PathLexical.Normalize(input, style, sep);
        char sep2 = PathLexical.DetectSeparator(style, '/', once);
        Assert.Equal(once, PathLexical.Normalize(once, style, sep2));
    }

    /// <summary>
    /// 有分隔符（或 unix 下不是盘符相对形式）时，两条相同路径的 commonpath 等于各自 normalize。
    /// <c>C:foo</c> 无分隔符：normalize 原样返回，结构命令则把 <c>C:</c> 当根 <c>C:\</c>，两者不必相等。
    /// </summary>
    [Theory]
    [InlineData(PathStyle.Auto, "foo/bar/")]
    [InlineData(PathStyle.Auto, "/usr/lib/")]
    [InlineData(PathStyle.Auto, @"\\server\share\a\")]
    [InlineData(PathStyle.Auto, @"\\server\")]
    [InlineData(PathStyle.Unix, "//foo/bar/")]
    [InlineData(PathStyle.Unix, "C:foo")]
    [InlineData(PathStyle.Windows, "a/b/../c")]
    public void CommonPath_OfDuplicate_EqualsNormalize(PathStyle style, string input)
    {
        char sep = PathLexical.DetectSeparator(style, '/', input);
        string normalized = PathLexical.Normalize(input, style, sep);
        Assert.Equal(normalized, PathLexical.CommonPath([input, input], style, sep).Common);
    }

    /// <summary>
    /// <c>C:foo</c> 的既定解释：无分隔符时 normalize 原样；isabs 为绝对；
    /// dirname / commonpath / join 按根 <c>C:\</c> 做结构运算。不改成 Node 的“非绝对”。
    /// </summary>
    [Fact]
    public void DriveRelativeWithoutSeparator_KeepsDocumentedSplit()
    {
        Assert.Equal("C:foo", PathLexical.Normalize("C:foo", PathStyle.Auto, '\\'));
        Assert.Equal("C:..", PathLexical.Normalize("C:..", PathStyle.Auto, '\\'));
        Assert.True(PathLexical.IsAbs("C:foo", PathStyle.Auto).Absolute);

        Assert.Equal(@"C:\", PathLexical.Dirname("C:foo", PathStyle.Auto, '\\').Dirname);
        Assert.Equal(@"C:\", PathLexical.Dirname("C:..", PathStyle.Auto, '\\').Dirname);
        Assert.Equal("foo", PathLexical.Basename("C:foo", PathStyle.Auto, '\\', strip: null).Basename);
        Assert.Equal("..", PathLexical.Basename("C:..", PathStyle.Auto, '\\', strip: null).Basename);

        Assert.Equal(@"C:\foo", PathLexical.CommonPath(["C:foo", "C:foo"], PathStyle.Auto, '\\').Common);
        Assert.Equal(@"C:\foo\bar", PathLexical.Join(["C:foo", "bar"], PathStyle.Windows, '\\'));
    }

    /// <summary>相邻组件的字符串前缀不是组件前缀：<c>/usr/lib</c> 与 <c>/usr/lib64</c> 只公共到 <c>/usr</c>。</summary>
    [Theory]
    [InlineData("/usr/lib", "/usr/lib64", "/usr")]
    [InlineData("/usr/lib", "/usr/lib/extra", "/usr/lib")]
    [InlineData("/usr/local/bin", "/usr/local/lib", "/usr/local")]
    public void CommonPath_ComponentBoundaryNotStringPrefix(string a, string b, string expected)
        => Assert.Equal(expected, PathLexical.CommonPath([a, b], PathStyle.Unix, '/').Common);

    [Fact]
    public void CommonPath_WindowsComponentBoundaryNotStringPrefix()
        => Assert.Equal(@"C:\", PathLexical.CommonPath([@"C:\Proj\a", @"C:\ProjSrc\a"], PathStyle.Windows, '\\').Common);

    /// <summary>is-under 同样按组件：<c>/usr/lib64</c> 不在 <c>/usr/lib</c> 之下。</summary>
    [Theory]
    [InlineData("/usr/lib64", "/usr/lib", false)]
    [InlineData("/usr/lib/extra", "/usr/lib", true)]
    [InlineData("/usr/lib", "/usr/lib64", false)]
    public void IsUnder_ComponentBoundaryNotStringPrefix(string target, string basePath, bool expected)
    {
        bool under = PathLexical.IsUnder(
            target, basePath, orSelf: false, PathStyle.Unix, "/cwd", PathStyle.Unix, '/').IsUnder;
        Assert.Equal(expected, under);
    }

    /// <summary>POSIX <c>//</c> 不是 Windows 风格根；UNC 与 <c>\\?\</c> 仍是。</summary>
    [Fact]
    public void PosixDoubleSlashRoot_IsUnixNotWindowsStyle()
    {
        Assert.False(PathLexical.IsWindowsStyleRoot("//"));
        Assert.True(PathLexical.IsWindowsStyleRoot(@"\\server"));
        Assert.True(PathLexical.IsWindowsStyleRoot(@"\\?\C:\"));
        Assert.True(PathLexical.IsWindowsStyleRoot(@"C:\"));
    }

    /// <summary>
    /// <c>--as unix</c> 下 <c>//Foo</c> 与 <c>//foo</c> 大小写敏感。
    /// 修之前 IsWindowsStyleRoot("//") 为 true，commonpath 会得到 <c>//Foo</c>、same 会判相同。
    /// </summary>
    [Fact]
    public void PosixDoubleSlashRoot_IsCaseSensitive()
    {
        Assert.Equal("//", PathLexical.CommonPath(["//Foo/a", "//foo/b"], PathStyle.Unix, '/').Common);
        Assert.Equal("//Foo", PathLexical.CommonPath(["//Foo/a", "//Foo/b"], PathStyle.Unix, '/').Common);

        SameResult different = PathLexical.SameLexical(
            "//Foo/a", "//foo/a", PathStyle.Unix, "/cwd", PathStyle.Unix, '/', forceIgnoreCase: false);
        Assert.False(different.Same);
        Assert.False(different.IgnoreCase);

        SameResult forced = PathLexical.SameLexical(
            "//Foo/a", "//foo/a", PathStyle.Unix, "/cwd", PathStyle.Unix, '/', forceIgnoreCase: true);
        Assert.True(forced.Same);
        Assert.True(forced.IgnoreCase);

        Assert.Equal("../foo/a", PathLexical.Relative(
            "//Foo", "//foo/a", PathStyle.Unix, "/cwd", PathStyle.Unix, '/'));

        Assert.False(PathLexical.IsUnder(
            "//foo/x", "//Foo", orSelf: false, PathStyle.Unix, "/cwd", PathStyle.Unix, '/').IsUnder);
        Assert.True(PathLexical.IsUnder(
            "//Foo/x", "//Foo", orSelf: false, PathStyle.Unix, "/cwd", PathStyle.Unix, '/').IsUnder);
    }

    /// <summary>联合解析下的 UNC 与长路径前缀仍忽略大小写，不受 <c>//</c> 排除波及。</summary>
    [Fact]
    public void UncAndLongPathPrefix_RemainCaseInsensitive()
    {
        Assert.Equal("//Server/Share", PathLexical.CommonPath(
            ["//Server/Share/A", "//server/share/b"], PathStyle.Auto, '/').Common);

        SameResult unc = PathLexical.SameLexical(
            @"\\Server\Share\A", @"\\server\share\a", PathStyle.Auto, @"C:\cwd", PathStyle.Auto, '\\', forceIgnoreCase: false);
        Assert.True(unc.Same);
        Assert.True(unc.IgnoreCase);

        SameResult prefixed = PathLexical.SameLexical(
            @"\\?\C:\Foo", @"\\?\c:\foo", PathStyle.Auto, @"C:\cwd", PathStyle.Auto, '\\', forceIgnoreCase: false);
        Assert.True(prefixed.Same);

        SameResult bareServer = PathLexical.SameLexical(
            @"\\server", @"\\server\", PathStyle.Auto, @"C:\cwd", PathStyle.Auto, '\\', forceIgnoreCase: false);
        Assert.True(bareServer.Same);
        Assert.Equal(@"\\server", bareServer.ResolvedA);
        Assert.Equal(@"\\server\", bareServer.ResolvedB);
    }
}
