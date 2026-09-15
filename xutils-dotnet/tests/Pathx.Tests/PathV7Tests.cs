using Pathx;

namespace Pathx.Tests;

/// <summary>
/// Core.PathLexical.CommonPath 的词法边界矩阵（设计文档 §2.9 commonpath，v0.7）：
/// 纯函数、零 I/O、不读 cwd，全部用例显式指定 style 与 sep。
/// 对标 Python os.path.commonpath：组件前缀而非字符前缀；混用绝对/相对 → invalid_path；
/// 跨根或相对无公共组件 → no_common_path。命名对齐既有 PathV5Tests / PathV6Tests 惯例。
/// </summary>
public class CommonPathLexicalTests
{
    private static string Common(PathStyle style, char sep, params string[] paths)
        => PathLexical.CommonPath(paths, style, sep).Common;

    /// <summary>Unix 根 / 相对路径：--help 示例、组件前缀陷阱、折叠后再比较、纯根。</summary>
    [Theory]
    [InlineData(new[] { "/usr/lib", "/usr/local/lib" }, "/usr")]           // --help 示例 1；不得得到 /usr/l
    [InlineData(new[] { "/usr/lib", "/usr/local" }, "/usr")]               // 边界：组件前缀，不是 /usr/l
    [InlineData(new[] { "/usr/lib/", "/usr/lib" }, "/usr/lib")]            // 尾部分隔符先折叠
    [InlineData(new[] { "/usr", "/usr" }, "/usr")]                         // 相同绝对路径
    [InlineData(new[] { "/", "/usr" }, "/")]                               // 公共到 Unix 根
    [InlineData(new[] { "a/b/c", "a/b/d" }, "a/b")]                        // --help 示例 3 同源
    [InlineData(new[] { ".", "foo/.." }, ".")]                             // 折叠后均无组件 → .
    [InlineData(new[] { "a/b/../c", "a/c/d" }, "a/c")]                     // 先折叠再取前缀
    [InlineData(new[] { "中文/目录/a", "中文/目录/b" }, "中文/目录")]        // Unicode
    [InlineData(new[] { "dir with space/a", "dir with space/b" }, "dir with space")]
    public void CommonPath_UnixAndRelative(string[] paths, string expected)
        => Assert.Equal(expected, Common(PathStyle.Auto, '/', paths));

    /// <summary>Windows 盘符 / UNC：跨盘符与不同 share 无公共目录；输出拼写取第一条。</summary>
    [Theory]
    [InlineData(new[] { @"C:\Users\a", @"C:\Users\b" }, @"C:\Users")]       // --help 示例 2
    [InlineData(new[] { @"\\server\share\a", @"\\server\share\b" }, @"\\server\share")]
    [InlineData(new[] { @"\\?\C:\a\b", @"\\?\C:\a\c" }, @"\\?\C:\a")]
    public void CommonPath_WindowsRoots(string[] paths, string expected)
        => Assert.Equal(expected, Common(PathStyle.Windows, '\\', paths));

    /// <summary>Windows 风格根 OrdinalIgnoreCase，输出拼写取第一条路径的根与公共组件。</summary>
    [Fact]
    public void CommonPath_WindowsSpellingTakenFromFirstPath()
    {
        CommonPathResult r = PathLexical.CommonPath(
            [@"C:\Users\A", @"c:\users\b"], PathStyle.Windows, '\\');
        Assert.Equal(@"C:\Users", r.Common);
        Assert.Equal([@"C:\Users\A", @"c:\users\b"], r.Paths);
    }

    /// <summary>--as unix：仅 '/' 是分隔符，'\' 与盘符都是普通文件名字符。</summary>
    [Fact]
    public void CommonPath_UnixStyleTreatsBackslashAsLiteral()
    {
        Assert.Equal(@"C:\a", Common(PathStyle.Unix, '/', @"C:\a", @"C:\a"));
    }

    /// <summary>--as windows：输出强制 '\'。</summary>
    [Fact]
    public void CommonPath_WindowsStyleForcesBackslash()
        => Assert.Equal(@"a\b", Common(PathStyle.Windows, '\\', "a/b/c", "a/b/d"));

    /// <summary>混用绝对/相对 → invalid_path（退出码 3）。</summary>
    [Fact]
    public void CommonPath_MixAbsoluteAndRelative_ThrowsInvalidPath()
    {
        PathxException e = Assert.Throws<PathxException>(
            () => PathLexical.CommonPath(["/usr", "usr"], PathStyle.Unix, '/'));
        Assert.Equal("invalid_path", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
        Assert.Equal("cannot mix absolute and relative paths", e.Message);
    }

    /// <summary>跨盘符 → no_common_path（退出码 1）。</summary>
    [Fact]
    public void CommonPath_CrossDrive_ThrowsNoCommonPath()
    {
        PathxException e = Assert.Throws<PathxException>(
            () => PathLexical.CommonPath([@"C:\a", @"D:\a"], PathStyle.Windows, '\\'));
        Assert.Equal("no_common_path", e.Code);
        Assert.Equal(ExitCodes.ResultNo, e.ExitCode);
        Assert.Equal("paths have no common directory", e.Message);
    }

    /// <summary>不同 UNC share → no_common_path。</summary>
    [Fact]
    public void CommonPath_DifferentUncShare_ThrowsNoCommonPath()
    {
        PathxException e = Assert.Throws<PathxException>(
            () => PathLexical.CommonPath(
                [@"\\server\share\a", @"\\other\share\b"], PathStyle.Windows, '\\'));
        Assert.Equal("no_common_path", e.Code);
        Assert.Equal(ExitCodes.ResultNo, e.ExitCode);
    }

    /// <summary>相对路径无公共组件（foo vs bar）→ no_common_path。</summary>
    [Fact]
    public void CommonPath_UnrelatedRelative_ThrowsNoCommonPath()
    {
        PathxException e = Assert.Throws<PathxException>(
            () => PathLexical.CommonPath(["foo", "bar"], PathStyle.Auto, '/'));
        Assert.Equal("no_common_path", e.Code);
        Assert.Equal(ExitCodes.ResultNo, e.ExitCode);
    }

    /// <summary>Unix 大小写敏感：/USR 与 /usr 只公共到根。</summary>
    [Fact]
    public void CommonPath_UnixIsCaseSensitive()
        => Assert.Equal("/", Common(PathStyle.Unix, '/', "/USR/lib", "/usr/lib"));

    /// <summary>空路径 → invalid_path。</summary>
    [Fact]
    public void CommonPath_Empty_ThrowsInvalidPath()
    {
        PathxException e = Assert.Throws<PathxException>(
            () => PathLexical.CommonPath(["", "a"], PathStyle.Auto, '/'));
        Assert.Equal("invalid_path", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
        Assert.Equal("path is empty", e.Message);
    }

    /// <summary>paths 字段保留原始输入顺序与拼写。</summary>
    [Fact]
    public void CommonPath_ResultPreservesOriginalPaths()
    {
        CommonPathResult r = PathLexical.CommonPath(
            ["/usr/lib/", "/usr/local/lib"], PathStyle.Auto, '/');
        Assert.Equal(["/usr/lib/", "/usr/local/lib"], r.Paths);
        Assert.Equal("/usr", r.Common);
    }
}
