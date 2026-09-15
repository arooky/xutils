using Pathx;

namespace Pathx.Tests;

/// <summary>
/// Core.PathLexical.Dirname 的词法边界矩阵（设计文档 §2.8 dirname，v0.6）：
/// 纯函数、零 I/O，全部用例显式指定 style 与 sep，因此断言与运行平台无关
/// （不依赖 auto 的本机分隔符回退）。算法与 <c>split</c> 的 dir 计算同源——
/// **先** SplitRoot 拆根 + CollapseSegments 折叠组件（含 `.`/`..`/重复分隔符/尾部空组件吸收），
/// **再**去掉最后一个组件、由 Render 渲染；无组件时输出根或 "."（GNU dirname 行为），
/// 纯根路径不可再上溯（输出根本身）。命名对齐既有 PathV5Tests.JoinLexicalTests 惯例。
/// </summary>
public class DirnameLexicalTests
{
    /// <summary>便捷调用：与命令层同一条路径（DetectSeparator 由用例显式给定 sep 替代）。</summary>
    private static string Dirname(string input, PathStyle style, char sep)
        => PathLexical.Dirname(input, style, sep).Dirname;

    /// <summary>
    /// 相对路径与 Unix 根（auto 联合解析 + '/' 输出分隔符，与 CLI 对正斜杠输入的 DetectSeparator 裁决一致）：
    /// 尾部分隔符先去除、`..` 折叠后再取父目录、无目录部分输出 "."。
    /// </summary>
    [Theory]
    [InlineData("a/b/c", "a/b")]                                  // --help 示例 1：基本多组件
    [InlineData("/", "/")]                                        // Unix 纯根不可上溯
    [InlineData("/foo/bar/", "/foo")]                             // --help 示例 2：尾部分隔符先去除再取父目录
    [InlineData("file.txt", ".")]                                 // --help 示例 3：无目录部分 → "."
    [InlineData("a/b/../c", "a")]                                 // 先折叠（a/b/../c → a/c）再取父目录 → a
    [InlineData("a/b/..", ".")]                                   // 折叠后为单组件 a，无目录部分 → "."
    [InlineData(".", ".")]                                        // 单点折叠后无组件 → "."
    [InlineData("..", ".")]                                       // 前导 .. 为唯一组件，parent 为空 → "."
    [InlineData("/a/b/c", "/a/b")]                                // Unix 根下多级
    [InlineData("中文/目录/文件.txt", "中文/目录")]                 // Unicode 组件
    [InlineData("dir with space/file.txt", "dir with space")]     // 含空格的组件
    public void Dirname_RelativeAndUnixRoot(string input, string expected)
        => Assert.Equal(expected, Dirname(input, PathStyle.Auto, '/'));

    /// <summary>
    /// Windows 风格根（盘符 / UNC / \\?\ 长路径前缀）：auto 联合解析 + '\' 输出分隔符。
    /// 纯根不可上溯（输出根本身）；UNC 根为 server+share，share 之下才可上溯；
    /// 盘符大小写原样保留；\\?\ 前缀原样保留（NormalizeRootSeparators 不改写其反斜杠）。
    /// </summary>
    [Theory]
    [InlineData(@"C:\", @"C:\")]                                  // 盘符纯根不可上溯
    [InlineData(@"c:\foo\bar", @"c:\foo")]                        // 盘符小写原样保留
    [InlineData(@"C:\Users\alice", @"C:\Users")]                  // 盘符根下多级
    [InlineData(@"\\server\share", @"\\server\share")]            // UNC 纯根（server+share）不可上溯
    [InlineData(@"\\server\share\dir\file", @"\\server\share\dir")]  // UNC 根下多级
    [InlineData(@"\\server\share\file", @"\\server\share")]       // UNC 根下单组件 → 回到 UNC 根
    [InlineData(@"\\?\C:\a\b.txt", @"\\?\C:\a")]                  // \\?\ 长路径前缀原样保留
    [InlineData(@"\\?\C:\", @"\\?\C:\")]                          // \\?\ 盘符纯根不可上溯
    public void Dirname_WindowsRoots(string input, string expected)
        => Assert.Equal(expected, Dirname(input, PathStyle.Auto, '\\'));

    /// <summary>
    /// --as unix：仅 '/' 是分隔符，'\' 是普通文件名字符，不识别盘符 / UNC（§2.1）。
    /// 因此含 '\' 而无 '/' 的输入整体为单一组件 → 无目录部分 → "."。
    /// </summary>
    [Theory]
    [InlineData(@"a/b\c", "a")]                                   // '/' 分出 a 与 b\c 两组件，父目录为 a（\ 是普通字符）
    [InlineData(@"C:\a\b.txt", ".")]                              // 无 '/'：整体单一组件 → "."
    [InlineData(@"\\server\share\x", ".")]                        // unix 不识别 UNC：整体单一组件 → "."
    public void Dirname_UnixStyleTreatsBackslashAsLiteral(string input, string expected)
        => Assert.Equal(expected, Dirname(input, PathStyle.Unix, '/'));

    /// <summary>
    /// --as windows：输出强制 '\'（style/sep 不变式，同 join）——正斜杠输入的父目录以反斜杠渲染。
    /// </summary>
    [Theory]
    [InlineData("a/b/c", @"a\b")]
    [InlineData("/foo/bar", @"\foo")]                             // 单分隔符根在 windows 风格渲染为 \，绝不误拆成 UNC
    public void Dirname_WindowsStyleForcesBackslash(string input, string expected)
        => Assert.Equal(expected, Dirname(input, PathStyle.Windows, '\\'));

    /// <summary>
    /// 空输入 → invalid_path（退出码 3 的可区分信号，由命令层映射，§2.8）；
    /// 异常携带 code 与退出码，供 CLI 层与 JSON envelope 复用。
    /// </summary>
    [Fact]
    public void Dirname_Empty_ThrowsInvalidPath()
    {
        PathxException e = Assert.Throws<PathxException>(
            () => PathLexical.Dirname("", PathStyle.Auto, '/'));
        Assert.Equal("invalid_path", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
        Assert.Equal("path is empty", e.Message);
    }
}

/// <summary>
/// Core.PathLexical.IsUnder 的词法边界矩阵（设计文档 §2.8 is-under，v0.6）：
/// 对 base 与 target 各自 AbsoluteParts（绝对化 + 词法规范化）后逐组件前缀比较——
/// 根必须相同（跨根直接 false），组件按 Windows 风格根 OrdinalIgnoreCase / Unix 根 Ordinal 比较；
/// 默认严格子目录语义（自身不算 under），orSelf=true 时含自身。全部用例的 base/target 均为绝对路径，
/// 故 cwd 不参与计算（AbsoluteParts 拆出根后即返回），显式给定固定 cwd 与 sep 以保证断言与运行平台无关。
/// 对标 Python PurePath.is_relative_to（自身返回 True 的差异由 --or-self 显式表达）。
/// </summary>
public class IsUnderLexicalTests
{
    /// <summary>固定 cwd：所有用例均为绝对路径，AbsoluteParts 拆出根后即返回，cwd 不被查询（平台无关）。</summary>
    private const string Cwd = @"C:\cwd";

    /// <summary>便捷调用：与命令层同一条路径（DetectSeparator 由用例显式给定 sep 替代；sep 只影响 resolved 渲染，不影响判定布尔）。</summary>
    private static bool IsUnder(string target, string basePath, bool orSelf, PathStyle style, char sep)
        => PathLexical.IsUnder(target, basePath, orSelf, style, Cwd, PathStyle.Auto, sep).IsUnder;

    /// <summary>
    /// Unix 根下的包含判定（auto + '/'）：肯定 / 否定 / 前缀陷阱 / 自身严格语义 / --or-self / Unicode。
    /// </summary>
    [Theory]
    [InlineData("/usr/local/bin", "/usr", false, true)]           // 基本肯定：target 在 base 之下
    [InlineData("/usr/local", "/usr", false, true)]               // 直接子目录
    [InlineData("/etc/passwd", "/usr", false, false)]             // 基本否定：不同子树
    [InlineData("/usr2/foo", "/usr", false, false)]               // 前缀陷阱：/usr2 不是 /usr 的子路径（逐组件比较而非字符串前缀）
    [InlineData("/usr", "/usr", false, false)]                    // 自身（默认严格子目录语义）→ false
    [InlineData("/usr", "/usr", true, true)]                      // 自身 + --or-self → true
    [InlineData("/usr", "/usr/local", false, false)]              // base 比 target 深 → false
    [InlineData("/中文 目录/文件.txt", "/中文 目录", false, true)]   // Unicode + 空格组件
    [InlineData("/dir with space/sub/x.txt", "/dir with space", false, true)]  // 含空格组件
    [InlineData("/中文/文件", "/其他", false, false)]              // Unicode 否定
    public void IsUnder_UnixRoots(string target, string basePath, bool orSelf, bool expected)
        => Assert.Equal(expected, IsUnder(target, basePath, orSelf, PathStyle.Auto, '/'));

    /// <summary>
    /// Windows 风格根（盘符 / UNC / \\?\）：根忽略大小写、跨根为 false、同根子路径为 true；
    /// \\?\ 前缀根与裸盘符根不同根（CanonicalRootKey 排除项，§2.3）。
    /// </summary>
    [Theory]
    [InlineData(@"c:\proj\src", @"C:\Proj", false, true)]         // 盘符根 + 组件均忽略大小写
    [InlineData(@"C:\Proj", @"C:\Proj", false, false)]            // 自身严格 → false
    [InlineData(@"C:\Proj", @"C:\Proj", true, true)]              // 自身 + --or-self → true
    [InlineData(@"D:\x", @"C:\", false, false)]                   // 跨盘符根 → false
    [InlineData(@"C:\ProjSrc", @"C:\Proj", false, false)]         // 前缀陷阱：ProjSrc 不是 Proj 的子路径
    [InlineData(@"\\server\share\dir", @"\\server\share", false, true)]     // UNC 同根子路径
    [InlineData(@"\\other\share\x", @"\\server\share", false, false)]       // UNC 跨根（不同 server）
    [InlineData(@"\\server\other\x", @"\\server\share", false, false)]      // UNC 跨根（不同 share）
    [InlineData(@"\\?\C:\foo\bar", @"\\?\C:\foo", false, true)]   // \\?\ 前缀同根子路径
    [InlineData(@"C:\foo\bar", @"\\?\C:\foo", false, false)]      // \\?\ 前缀根 vs 裸盘符根 → 不同根
    public void IsUnder_WindowsRoots(string target, string basePath, bool orSelf, bool expected)
        => Assert.Equal(expected, IsUnder(target, basePath, orSelf, PathStyle.Auto, '\\'));

    /// <summary>
    /// 归一化后比较：target 含 `..` 时先折叠再判定（与 relative --base 的 under 判定同源，§2.8）。
    /// </summary>
    [Theory]
    [InlineData("/a/../a/b", "/a", false, true)]                  // /a/../a/b 折叠为 /a/b，在 /a 下 → true
    [InlineData("/a/b/..", "/a", false, false)]                   // /a/b/.. 折叠为 /a，等于 base 且非 or-self → false
    [InlineData("/a/b/..", "/a", true, true)]                     // 同上 + --or-self → true
    public void IsUnder_NormalizesBeforeCompare(string target, string basePath, bool orSelf, bool expected)
        => Assert.Equal(expected, IsUnder(target, basePath, orSelf, PathStyle.Auto, '/'));

    /// <summary>
    /// 结果模型端到端：input / base 保留原始形态，resolved_input / resolved_base 为各自归一化后的绝对形态
    /// （§2.8 result schema）；or_self 透传。
    /// </summary>
    [Fact]
    public void IsUnder_ResultCarriesResolvedAbsoluteForms()
    {
        IsUnderResult r = PathLexical.IsUnder(
            "/usr/local/../bin", "/usr", orSelf: false, PathStyle.Auto, Cwd, PathStyle.Auto, '/');
        Assert.True(r.IsUnder);
        Assert.Equal("/usr/local/../bin", r.Input);   // input 保留原始形态
        Assert.Equal("/usr", r.Base);
        Assert.False(r.OrSelf);
        Assert.Equal("/usr/bin", r.ResolvedInput);     // 折叠 .. 后的绝对形态
        Assert.Equal("/usr", r.ResolvedBase);
    }

    /// <summary>
    /// 空 base 或空 target → invalid_path（退出码 3 的可区分信号，由命令层映射，§2.8）；
    /// 实现先校验 base 再校验 target，两者消息不同以便定位。
    /// </summary>
    [Fact]
    public void IsUnder_EmptyTargetOrBase_ThrowsInvalidPath()
    {
        PathxException emptyTarget = Assert.Throws<PathxException>(
            () => PathLexical.IsUnder("", "/usr", orSelf: false, PathStyle.Auto, Cwd, PathStyle.Auto, '/'));
        Assert.Equal("invalid_path", emptyTarget.Code);
        Assert.Equal(ExitCodes.InvalidInput, emptyTarget.ExitCode);
        Assert.Equal("path is empty", emptyTarget.Message);

        PathxException emptyBase = Assert.Throws<PathxException>(
            () => PathLexical.IsUnder("/usr/lib", "", orSelf: false, PathStyle.Auto, Cwd, PathStyle.Auto, '/'));
        Assert.Equal("invalid_path", emptyBase.Code);
        Assert.Equal("base path is empty", emptyBase.Message);
    }
}
