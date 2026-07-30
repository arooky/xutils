using Pathx;

namespace Pathx.Tests;

/// <summary>
/// PathLexical 词法规则测试（docs/tools/pathx.md §2.1/§2.2 与 §7 必测用例）。
/// 纯函数测试：任意平台都必须得到同样结果。
/// </summary>
public class PathLexicalTests
{
    // ---- 相对路径折叠 ----

    [Theory]
    [InlineData("./src/../src/main.cpp", "src/main.cpp")]
    [InlineData("a/b/c", "a/b/c")]
    [InlineData("a//b///c", "a/b/c")]
    [InlineData("a/./b/./c", "a/b/c")]
    [InlineData("a/b/../c", "a/c")]
    [InlineData(".", ".")]
    [InlineData("./.", ".")]
    [InlineData("a/..", ".")]
    public void Normalize_RelativePaths(string input, string expected)
        => Assert.Equal(expected, PathLexical.Normalize(input));

    // ---- 前导 .. 保留（相对路径无法折叠时） ----

    [Theory]
    [InlineData("../x", "../x")]
    [InlineData("../../x", "../../x")]
    [InlineData("..", "..")]
    [InlineData("a/../../x", "../x")]
    public void Normalize_LeadingParentDirsPreserved(string input, string expected)
        => Assert.Equal(expected, PathLexical.Normalize(input));

    // ---- 盘符路径 ----

    [Theory]
    [InlineData(@"C:\proj\.\a\..\b\", @"C:\proj\b")]
    [InlineData(@"C:\..\x", @"C:\x")]         // 根之上的 .. 吸收
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"C:\a\..", @"C:\")]
    [InlineData(@"c:\A\b", @"c:\A\b")]        // 盘符大小写原样保留
    [InlineData("C:/a/./b", "C:/a/b")]        // 正斜杠风格跟随输入
    public void Normalize_DriveLetterPaths(string input, string expected)
        => Assert.Equal(expected, PathLexical.Normalize(input));

    // ---- Unix 根 ----

    [Theory]
    [InlineData("/..", "/")]                  // 根之上的 .. 吸收
    [InlineData("/a/../b", "/b")]
    [InlineData("/", "/")]
    [InlineData("//a///b/", "//a/b")]       // 恰两个前导分隔符：UNC/POSIX 实现定义根，保留
    [InlineData("///a/b", "/a/b")]           // 三个及以上：折叠为单根（POSIX 惯例）
    public void Normalize_UnixRootPaths(string input, string expected)
        => Assert.Equal(expected, PathLexical.Normalize(input));

    // ---- UNC ----

    [Theory]
    [InlineData(@"\\server\share\a\..\b", @"\\server\share\b")]
    [InlineData(@"\\server\share", @"\\server\share")]
    [InlineData(@"\\server\share\", @"\\server\share")]
    [InlineData(@"\\server\share\..\x", @"\\server\share\x")]  // share 根之上的 .. 吸收
    public void Normalize_UncPaths(string input, string expected)
        => Assert.Equal(expected, PathLexical.Normalize(input));

    // ---- 长路径前缀 \\?\（前缀语法固定反斜杠，原样保留） ----

    [Theory]
    [InlineData(@"\\?\C:\a\.\b", @"\\?\C:\a\b")]
    [InlineData(@"\\?\C:\", @"\\?\C:\")]
    [InlineData(@"\\?\UNC\server\share\a\..\b", @"\\?\UNC\server\share\b")]
    public void Normalize_LongPathPrefix(string input, string expected)
        => Assert.Equal(expected, PathLexical.Normalize(input));

    // ---- 分隔符风格：跟随输入首个分隔符 ----

    [Theory]
    [InlineData(@"a\b/c", @"a\b\c")]          // 首个是反斜杠 → 全反斜杠
    [InlineData(@"a/b\c", "a/b/c")]           // 首个是正斜杠 → 全正斜杠
    [InlineData("abc", "abc")]                // 无分隔符
    public void Normalize_SeparatorStyleFollowsInput(string input, string expected)
        => Assert.Equal(expected, PathLexical.Normalize(input));

    // ---- Unicode 与空格段名 ----

    [Theory]
    [InlineData("文档/./图片/../视频", "文档/视频")]
    [InlineData(@"C:\用户\arooky", @"C:\用户\arooky")]
    [InlineData(@"C:\Program Files\.\App", @"C:\Program Files\App")]  // 空格路径
    [InlineData("a b/../c d", "c d")]
    public void Normalize_UnicodeAndSpaceSegments(string input, string expected)
        => Assert.Equal(expected, PathLexical.Normalize(input));

    // ---- 错误：空输入 ----

    [Fact]
    public void Normalize_EmptyInput_ThrowsInvalidPath()
    {
        var e = Assert.Throws<PathxException>(() => PathLexical.Normalize(""));
        Assert.Equal("invalid_path", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    // ---- 内部构件：根拆分 ----

    [Theory]
    [InlineData(@"C:\a\b", @"C:\", @"a\b")]
    [InlineData("C:rel", @"C:\", "rel")]      // 无分隔符盘符按带根处理
    [InlineData("/a/b", "/", "a/b")]
    [InlineData(@"\\server\share\x", @"\\server\share", "x")]
    [InlineData("a/b", null, "a/b")]
    public void SplitRoot_Cases(string input, string? expectedRoot, string expectedRest)
    {
        var (root, rest) = PathLexical.SplitRoot(input);
        Assert.Equal(expectedRoot, root);
        Assert.Equal(expectedRest, rest);
    }

    // ---- --as 三模式：windows 强制 \，unix 按 POSIX 规则解释并强制 /（§2.1） ----

    [Theory]
    [InlineData("C:/proj/./a/../b", @"C:\proj\b")]      // §2.1 示例
    [InlineData("/foo/./bar", @"\foo\bar")]              // unix 根输出转 \
    [InlineData("a/b/../c", @"a\c")]
    public void Normalize_AsWindows_ForcesBackslash(string input, string expected)
        => Assert.Equal(expected, PathLexical.Normalize(input, PathStyle.Windows, '\\'));

    [Theory]
    [InlineData(@"src\..\lib", @"src\..\lib")]           // §2.1 示例：\ 是普通字符，单一组件原样输出
    [InlineData(@"a\b/c/../d", @"a\b/d")]                // \ 不折叠，/ 正常折叠
    [InlineData(@"C:\a", @"C:\a")]                       // 不识别盘符：单一相对组件原样输出
    [InlineData(@"C:\x/../y", "y")]                      // "C:\x" 是普通组件，被 .. 弹出
    [InlineData("/a/../b", "/b")]
    public void Normalize_AsUnix_PosixRules(string input, string expected)
        => Assert.Equal(expected, PathLexical.Normalize(input, PathStyle.Unix, '/'));

    // ---- 输出分隔符判定：按显式输入顺序取首个分隔符，全无则回退 ----

    [Theory]
    [InlineData(PathStyle.Windows, '\\')]
    [InlineData(PathStyle.Unix, '/')]
    public void DetectSeparator_ForcedModes(PathStyle style, char expected)
        => Assert.Equal(expected, PathLexical.DetectSeparator(style, '/', "a/b", @"c\d"));

    [Fact]
    public void DetectSeparator_Auto_FirstSeparatorInOrder()
    {
        Assert.Equal('/', PathLexical.DetectSeparator(PathStyle.Auto, '\\', "a/b", @"c\d"));
        Assert.Equal('\\', PathLexical.DetectSeparator(PathStyle.Auto, '/', "abc", @"c\d"));  // 首个输入无分隔符则看下一个
        Assert.Equal('\\', PathLexical.DetectSeparator(PathStyle.Auto, '\\', "abc", "def"));  // 全无 → 回退
        Assert.Equal('/', PathLexical.DetectSeparator(PathStyle.Auto, '/', "abc", null));     // null 输入跳过
    }

    // ---- absolute：词法拼接与规范化 ----

    [Theory]
    [InlineData(@"src\Program.cs", @"D:\Project", @"D:\Project\src\Program.cs")]
    [InlineData("../config", @"D:\Project\src", @"D:\Project\config")]        // .. 弹出 base 末段
    [InlineData(@"..\..\..\x", @"C:\a\b", @"C:\x")]                           // base 根之上的 .. 吸收
    [InlineData(@"D:\data\..\logs", @"C:\ignored", @"D:\logs")]               // 已带根仅规范化
    [InlineData(".", @"C:\proj", @"C:\proj")]
    public void Absolute_AutoStyle(string path, string basePath, string expected)
        => Assert.Equal(expected,
            PathLexical.Absolute(path, PathStyle.Auto, basePath, PathStyle.Auto, '\\'));

    [Fact]
    public void Absolute_UnixStyle_NativeBaseKeepsDriveWithSlashOutput()
    {
        // §2.1 示例：Windows 下 cwd=C:\proj，--as unix → C:/proj/foo（盘符保留，分隔符 /）
        string result = PathLexical.Absolute("foo", PathStyle.Unix, @"C:\proj", PathStyle.Auto, '/');
        Assert.Equal("C:/proj/foo", result);
    }

    [Fact]
    public void Absolute_RelativeBase_StaysRelative()
        // base 本身是相对路径时结果保持相对（纯词法拼接）
        => Assert.Equal("a/b/c",
            PathLexical.Absolute("c", PathStyle.Auto, "a/b", PathStyle.Auto, '/'));

    [Fact]
    public void Absolute_EmptyBase_ThrowsInvalidPath()
        => Assert.Throws<PathxException>(
            () => PathLexical.Absolute("x", PathStyle.Auto, "", PathStyle.Auto, '/'));

    // ---- relative：先绝对化再词法比较 ----

    [Theory]
    [InlineData(@"D:\Project\src", @"D:\Project\tests", @"..\tests")]
    [InlineData(@"D:\Project", @"D:\Project\src\main.cpp", @"src\main.cpp")]
    [InlineData(@"D:\Project\src", @"D:\Project\src", ".")]                   // 相同路径 → .
    [InlineData(@"c:\A\b", @"C:\a\B\x", "x")]                                 // 盘符与组件忽略大小写（Windows 风格根）
    [InlineData(@"\\server\share\a", @"\\SERVER\share\b", @"..\b")]           // UNC 根忽略大小写
    public void Relative_WindowsStyleRoots(string from, string to, string expected)
        => Assert.Equal(expected,
            PathLexical.Relative(from, to, PathStyle.Auto, @"C:\cwd", PathStyle.Auto, '\\'));

    [Theory]
    [InlineData("/a/b", "/a/c/d", "../c/d")]
    [InlineData("/a/B", "/a/b/x", "../b/x")]                                  // Unix 根大小写敏感：B ≠ b
    public void Relative_UnixRoots(string from, string to, string expected)
        => Assert.Equal(expected,
            PathLexical.Relative(from, to, PathStyle.Auto, "/cwd", PathStyle.Unix, '/'));

    [Fact]
    public void Relative_RelativeInputs_AbsolutizedAgainstBase()
        // 相对输入先基于 base 绝对化再比较
        => Assert.Equal(@"..\tests",
            PathLexical.Relative("src", "tests", PathStyle.Auto, @"D:\Project", PathStyle.Auto, '\\'));

    [Theory]
    [InlineData(@"C:\a", @"D:\b")]                       // 跨盘符
    [InlineData(@"\\server1\share\a", @"\\server2\share\a")]  // 不同 UNC 根
    [InlineData(@"C:\a", "/unix/a")]                     // 盘符 vs Unix 根
    public void Relative_DifferentRoots_ThrowsNoRelativePath(string from, string to)
    {
        var e = Assert.Throws<PathxException>(
            () => PathLexical.Relative(from, to, PathStyle.Auto, @"C:\cwd", PathStyle.Auto, '\\'));
        Assert.Equal("no_relative_path", e.Code);
        Assert.Equal(ExitCodes.ResultNo, e.ExitCode);
    }

    // ---- split：结构拆分 ----

    [Fact]
    public void Split_WindowsPath_FullStructure()
    {
        SplitResult r = PathLexical.Split(@"D:\Project\src\main.cpp", PathStyle.Auto, '\\');
        Assert.Equal("windows", r.Kind);
        Assert.Equal(@"D:\", r.Root);
        Assert.Equal(@"D:\Project\src", r.Dir);
        Assert.Equal(["Project", "src", "main.cpp"], r.Components);
        Assert.Equal("main.cpp", r.FileName);
        Assert.Equal("main", r.Stem);
        Assert.Equal("cpp", r.Extension);
        Assert.NotNull(r.Extensions);
        Assert.Equal(["cpp"], r.Extensions);
    }

    [Fact]
    public void Split_RelativeSingleComponent()
    {
        SplitResult r = PathLexical.Split("archive.tar.gz", PathStyle.Auto, '/');
        Assert.Equal("relative", r.Kind);
        Assert.Null(r.Root);
        Assert.Null(r.Dir);
        Assert.Equal(["archive.tar.gz"], r.Components);
        Assert.Equal("archive.tar.gz", r.FileName);
        Assert.Equal("archive.tar", r.Stem);
        Assert.Equal("gz", r.Extension);
        Assert.NotNull(r.Extensions);
        Assert.Equal(["tar", "gz"], r.Extensions);
    }

    [Fact]
    public void Split_DriveRoot_FileNameFieldsNull()
    {
        // file_name 为 null（根路径）→ extension 与 extensions 均为 null（§2.2 边界用例 8）
        SplitResult r = PathLexical.Split(@"C:\", PathStyle.Auto, '\\');
        Assert.Equal("windows", r.Kind);
        Assert.Equal(@"C:\", r.Root);
        Assert.Null(r.Dir);
        Assert.Empty(r.Components);
        Assert.Null(r.FileName);
        Assert.Null(r.Stem);
        Assert.Null(r.Extension);
        Assert.Null(r.Extensions);
    }

    [Theory]
    [InlineData(@"\\server\share\x", "unc")]
    [InlineData(@"\\?\C:\x", "windows")]
    [InlineData(@"\\?\UNC\server\share\x", "unc")]
    [InlineData("/etc/hosts", "unix")]
    [InlineData("a/b", "relative")]
    public void Split_KindClassification(string input, string expectedKind)
        => Assert.Equal(expectedKind, PathLexical.Split(input, PathStyle.Auto, '/').Kind);

    [Fact]
    public void Split_AsWindows_DoesNotChangeKind()
    {
        // §2.1：--as windows 下 /foo 仍为 kind=unix，仅输出分隔符变为 \
        SplitResult r = PathLexical.Split("/foo", PathStyle.Windows, '\\');
        Assert.Equal("unix", r.Kind);
        Assert.Equal(@"\", r.Root);
        Assert.Equal(@"\", r.Dir);
        Assert.Equal("foo", r.FileName);
    }

    [Fact]
    public void Split_AsUnix_DriveLetterIsRelativeComponent()
    {
        // §2.1：unix 解释下 C:\a 是单一相对组件
        SplitResult r = PathLexical.Split(@"C:\a", PathStyle.Unix, '/');
        Assert.Equal("relative", r.Kind);
        Assert.Null(r.Root);
        Assert.Equal([@"C:\a"], r.Components);
        Assert.Equal(@"C:\a", r.FileName);
    }

    [Fact]
    public void Split_TrailingSeparator_Folded()
    {
        // 与 normalize 相同的词法折叠：尾部分隔符不产生空组件
        SplitResult r = PathLexical.Split(@"D:\Project\src\", PathStyle.Auto, '\\');
        Assert.Equal("src", r.FileName);
        Assert.Equal(@"D:\Project", r.Dir);
        Assert.Equal(["Project", "src"], r.Components);
    }

    // ---- extensions[] 切分规则的 8 个边界用例（§2.2，对标 pathlib .suffixes） ----

    [Theory]
    [InlineData("a.tar.gz", "a.tar", "gz", new[] { "tar", "gz" })]            // 1. 多扩展名
    [InlineData("main.cpp", "main", "cpp", new[] { "cpp" })]                  // 2. 单扩展名
    [InlineData("Makefile", "Makefile", null, new string[0])]                 // 3. 无 .
    [InlineData(".gitignore", ".gitignore", null, new string[0])]             // 4. 隐藏文件
    [InlineData(".tar.gz", ".tar", "gz", new[] { "gz" })]                     // 5. 以 . 开头：前导点剥离后切分
    [InlineData("a.", "a.", null, new string[0])]                             // 6a. 以 . 结尾
    [InlineData("a.tar.", "a.tar.", null, new string[0])]                     // 6b. 以 . 结尾（多段）
    [InlineData("a..b", "a.", "b", new[] { "", "b" })]                        // 7. 连续点按字面切分产生空段
    public void SplitExtensions_BoundaryCases(
        string fileName, string expectedStem, string? expectedExt, string[] expectedExts)
    {
        var (stem, ext, exts) = PathLexical.SplitExtensions(fileName);
        Assert.Equal(expectedStem, stem);
        Assert.Equal(expectedExt, ext);
        Assert.Equal(expectedExts, exts);
    }

    [Fact]
    public void SplitExtensions_NullFileName_AllNull()
    {
        // 8. file_name 为 null（如根路径）→ 全部为 null
        var (stem, ext, exts) = PathLexical.SplitExtensions(null);
        Assert.Null(stem);
        Assert.Null(ext);
        Assert.Null(exts);
    }
}
