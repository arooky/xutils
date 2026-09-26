using Pathx;

namespace Pathx.Tests;

/// <summary>
/// Core.PathLexical.Join 的词法边界矩阵（设计文档 §2.7 join，v0.5）：
/// 纯函数、零 I/O，全部用例显式指定 style 与 sep，因此断言与运行平台无关
/// （不依赖 auto 的本机分隔符回退）。预期行为由 §2.2 normalize 既有规则推导——
/// join 的**折叠语义**（`.`/`..`/重复分隔符/根之上 `..` 吸收）与 normalize 完全相同，不引入新规则；
/// 但 join 采**结构化组合**而非裸拼接：根恒取自第一段且不再参与后续拆根（§2.7），
/// 首段为「以分隔符结尾的纯根」时与 Normalize(拼接串) 有意分歧（见护栏用例）。
/// 命名对齐既有 PathV2Tests / PathV3Tests / PathV4Tests 惯例。
/// </summary>
public class JoinLexicalTests
{
    /// <summary>便捷调用：与命令层同一条路径（DetectSeparator 由用例显式给定 sep 替代）。</summary>
    private static string Join(char sep, PathStyle style, params string[] segments)
        => PathLexical.Join(segments, style, sep);

    /// <summary>Unix 风格（POSIX 解释：仅 / 是分隔符，不识别盘符 / UNC）。</summary>
    [Theory]
    [InlineData(new[] { "usr", "local", "bin" }, "usr/local/bin")]              // --help 示例 1
    [InlineData(new[] { "a", "b", "../c" }, "a/c")]                             // --help 示例 3：.. 折叠
    [InlineData(new[] { "/a", "/b" }, "/a/b")]                                  // --help 示例 4：后段绝对不重置
    [InlineData(new[] { "a/", "/b" }, "a/b")]                                   // 后段前导分隔符只当普通分隔符
    [InlineData(new[] { "..", "a" }, "../a")]                                   // 前导 .. 无法折叠时保留
    [InlineData(new[] { "a", "..", "b" }, "b")]                                 // 中段 .. 弹出前段
    [InlineData(new[] { "a", "." }, "a")]                                       // 单点段折叠
    [InlineData(new[] { "a", ".." }, ".")]                                      // 全部折叠后无根无段 → "."
    [InlineData(new[] { "/", "a" }, "/a")]                                     // 首段纯根 + 普通组件：根恒取自第一段（同 Node path.posix.join('/','a')、Go filepath.Join("/","a")）
    [InlineData(new[] { "/", "usr", "local", "bin" }, "/usr/local/bin")]        // 最自然的绝对路径拼装形态（裸拼接实现曾误得 //usr/local/bin）
    [InlineData(new[] { "/", "/a" }, "/a")]                                     // 首段纯根 + 后段前导分隔符 → 空组件被吸收，不重置
    [InlineData(new[] { "/", "." }, "/")]                                        // 单点段折叠后仍渲染原根（不升格为 //）
    [InlineData(new[] { "/", "..", ".." }, "/")]                                // 根之上的 .. 全部被根吸收，根形态不被改写
    [InlineData(new[] { "//", "a" }, "//a")]                                    // POSIX 实现定义双斜杠根不被降级为 /（§2.1）
    [InlineData(new[] { "/a", "..", ".." }, "/")]                               // 根之上的 .. 吸收（弹完 a 后第二个 .. 也被根吃掉）
    [InlineData(new[] { "///", "a" }, "/a")]                                    // 三个及以上前导 / 折叠为单根
    [InlineData(new[] { "/a/b", "../../c" }, "/c")]                             // 根内多级折叠
    [InlineData(new[] { "a//", "//b" }, "a/b")]                                 // 重复分隔符合并
    [InlineData(new[] { "dir with space", "子目录", "file.txt" }, "dir with space/子目录/file.txt")]
    public void Join_UnixStyle(string[] segments, string expected)
        => Assert.Equal(expected, Join('/', PathStyle.Unix, segments));

    /// <summary>Windows 风格（联合解析 + 输出强制 \）：盘符根、UNC、长路径前缀。</summary>
    [Theory]
    [InlineData(new[] { @"C:\", "Users", "alice" }, @"C:\Users\alice")]         // --help 示例 2
    [InlineData(new[] { @"C:\", @"..\x" }, @"C:\x")]                            // 根之上 .. 吸收
    [InlineData(new[] { @"C:\Proj", "Src", @"..\Lib" }, @"C:\Proj\Lib")]        // 盘符根 + 中段 ..
    [InlineData(new[] { @"\\server", "share" }, @"\\server\share")]             // UNC：server-only 段 + share 段
    [InlineData(new[] { @"\\server\share", "docs", "a.txt" }, @"\\server\share\docs\a.txt")]
    [InlineData(new[] { @"\\server\share", "..", "..", "x" }, @"\\server\share\x")] // share 根之上 .. 吸收
    [InlineData(new[] { @"\\?\C:\", "x" }, @"\\?\C:\x")]                        // 长路径前缀原样保留
    [InlineData(new[] { @"\\?\", "a" }, @"\\?\a")]                              // 退化长路径前缀：根拆一次即定，后段不触发重新拆根
    [InlineData(new[] { "/", "a" }, @"\a")]                                     // 单分隔符根在 windows 风格渲染为 \，绝不被误拆成 UNC(server=a)
    [InlineData(new[] { @"\", @"?\" }, @"\?")]                                  // 两段合成不出 \\?\ 中间串（join 绝不裸崩，§3 退出码宪法）
    [InlineData(new[] { "C:/a", "b" }, @"C:\a\b")]                              // 正斜杠盘符输入 → 反斜杠输出
    [InlineData(new[] { "a", "b" }, @"a\b")]                                    // 相对段
    public void Join_WindowsStyle(string[] segments, string expected)
        => Assert.Equal(expected, Join('\\', PathStyle.Windows, segments));

    /// <summary>
    /// 盘符相对形式（v0.1 既定裁决：C: 解释为根 C:\，§2.3 isabs）——join 各命令一致，
    /// 拼接结果直接落在盘符根下。
    /// </summary>
    [Theory]
    [InlineData(new[] { "C:", "x" }, @"C:\x")]
    [InlineData(new[] { "C:", "x", "..", "y" }, @"C:\y")]
    public void Join_DriveRelativeFirstSegment(string[] segments, string expected)
        => Assert.Equal(expected, Join('\\', PathStyle.Auto, segments));

    /// <summary>
    /// unix 风格下不识别盘符 / UNC（§2.1）：`C:` 与 `\` 都是普通文件名字符，
    /// 与 Windows 风格形成对照。
    /// </summary>
    [Theory]
    [InlineData(new[] { "C:", "x" }, "C:/x")]
    [InlineData(new[] { @"a\b", "c" }, @"a\b/c")]
    [InlineData(new[] { @"\\server", "share" }, @"\\server/share")]              // unix 不识别 UNC：\ 是普通文件名字符
    public void Join_UnixStyleTreatsBackslashAndDriveAsLiteral(string[] segments, string expected)
        => Assert.Equal(expected, Join('/', PathStyle.Unix, segments));

    /// <summary>
    /// 混合分隔符（auto 联合解析）：/ 与 \ 均为分隔符，输出统一为给定 sep；
    /// 分隔符风格不影响折叠语义。
    /// </summary>
    [Theory]
    [InlineData(new[] { "a/b", @"c\d" }, '/', "a/b/c/d")]
    [InlineData(new[] { "a/b", @"c\d" }, '\\', @"a\b\c\d")]
    [InlineData(new[] { @"C:\a", "b/c" }, '/', "C:/a/b/c")]
    [InlineData(new[] { @"C:\a", "b/c" }, '\\', @"C:\a\b\c")]
    public void Join_AutoStyleMixedSeparators(string[] segments, char sep, string expected)
        => Assert.Equal(expected, Join(sep, PathStyle.Auto, segments));

    /// <summary>根来自第一段：后续段的前导分隔符不重置整条路径（显式区别于 Python os.path.join，§2.7）。</summary>
    [Theory]
    [InlineData(new[] { "/a", "/b", "/c" }, '/', "/a/b/c")]
    [InlineData(new[] { @"C:\a", @"D:\b" }, '\\', @"C:\a\D:\b")]  // 后段盘符只当普通组件（`D:` 非分隔符，原样保留）
    [InlineData(new[] { "a", "/b" }, '/', "a/b")]                   // 相对第一段 + 绝对后段
    public void Join_RootComesFromFirstSegment(string[] segments, char sep, string expected)
        => Assert.Equal(expected, Join(sep, PathStyle.Auto, segments));

    /// <summary>
    /// 复用证明（§7 v0.5 实现要点）：join 的**折叠语义**与 normalize 完全相同——首段不是
    /// 「以分隔符结尾的纯根」时，手工插入同一分隔符后 normalize 与 Join 逐字一致。
    /// 首段为纯根时两者有意分歧，见下一条护栏 Join_PureRootFirstSegment_RootIsNeverResplit。
    /// </summary>
    [Theory]
    [InlineData(new[] { "usr", "local", "bin" }, PathStyle.Unix, '/')]
    [InlineData(new[] { @"C:\", @"..\x" }, PathStyle.Windows, '\\')]
    [InlineData(new[] { "a/b", @"c\d" }, PathStyle.Auto, '\\')]
    [InlineData(new[] { @"\\server", "share" }, PathStyle.Windows, '\\')]
    public void Join_EqualsNormalizeOfConcatenation(string[] segments, PathStyle style, char sep)
        => Assert.Equal(
            PathLexical.Normalize(string.Join(sep, segments), style, sep),
            PathLexical.Join(segments, style, sep));

    /// <summary>
    /// 结构化组合的核心护栏（§2.7「结果的根来自第一个段」）：首段是**以分隔符结尾的纯根**时，
    /// 根一经 SplitRoot 拆出就不再参与后续词法解析；而「插入分隔符后整体 Normalize」的朴素实现会让
    /// 根尾分隔符与插入分隔符凑成双前导分隔符而被**重新拆根**——`/`+`a` 得 `//a`、windows 风格下
    /// 甚至误拆成 UNC（server=a）、`//`+`a` 被降级为 `/a`。本用例同时钉住契约值与朴素实现的错误值，
    /// 使任何回退到裸拼接的改动必然红（对齐 Node path.posix.join / Go filepath.Join）。
    /// </summary>
    [Theory]
    [InlineData(new[] { "/", "a" }, PathStyle.Unix, '/', "/a", "//a")]
    [InlineData(new[] { "/", "usr", "local", "bin" }, PathStyle.Unix, '/', "/usr/local/bin", "//usr/local/bin")]
    [InlineData(new[] { "//", "a" }, PathStyle.Unix, '/', "//a", "/a")]
    [InlineData(new[] { "/", "." }, PathStyle.Unix, '/', "/", "//")]
    [InlineData(new[] { "/", "a" }, PathStyle.Windows, '\\', @"\a", @"\\a")]
    public void Join_PureRootFirstSegment_RootIsNeverResplit(
        string[] segments, PathStyle style, char sep, string expected, string naiveConcat)
    {
        Assert.Equal(expected, PathLexical.Join(segments, style, sep));
        // 朴素实现（裸拼接 + 重新规范化）在这些形态上的实际结果，与契约值必然不同
        Assert.Equal(naiveConcat, PathLexical.Normalize(string.Join(sep, segments), style, sep));
        Assert.NotEqual(expected, naiveConcat);
    }

    /// <summary>
    /// 空段 → invalid_path（退出码 3 的可区分信号，由命令层映射，§2.7）；
    /// 异常携带 code 与退出码，供 CLI 层与 JSON envelope 复用。
    /// 首/末/中段三种位置都要拦下（InlineData 单参形参需显式 object[] 包装）。
    /// </summary>
    [Theory]
    [InlineData(new object[] { new[] { "", "b" } })]
    [InlineData(new object[] { new[] { "a", "" } })]
    [InlineData(new object[] { new[] { "a", "", "b" } })]
    public void Join_EmptySegment_ThrowsInvalidPath(string[] segments)
    {
        PathxException e = Assert.Throws<PathxException>(
            () => PathLexical.Join(segments, PathStyle.Unix, '/'));
        Assert.Equal("invalid_path", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
        Assert.Equal("path segment is empty", e.Message);
    }

    /// <summary>
    /// style/sep 不变式（S9）：输出分隔符由 style 固定（windows ⇒ '\'、unix ⇒ '/'），
    /// 调用方传入的 sep 仅在 auto 下生效（与 DetectSeparator 裁决同源）——
    /// 矛盾组合不会静默传播到渲染层。
    /// </summary>
    [Theory]
    [InlineData(PathStyle.Unix, '\\', "a/b")]
    [InlineData(PathStyle.Unix, '/', "a/b")]
    [InlineData(PathStyle.Windows, '/', @"a\b")]
    [InlineData(PathStyle.Windows, '\\', @"a\b")]
    [InlineData(PathStyle.Auto, '/', "a/b")]
    [InlineData(PathStyle.Auto, '\\', @"a\b")]
    public void Join_OutputSeparatorIsFixedByStyle(PathStyle style, char sep, string expected)
        => Assert.Equal(expected, PathLexical.Join(["a", "b"], style, sep));

    /// <summary>
    /// “至少 2 段”是用法约束（退出码 2，由 CLI 层拦截），纯函数不校验段数：
    /// 单段调用等价于对该段做规范化，不抛异常。
    /// </summary>
    [Fact]
    public void Join_SingleSegment_IsNormalizedWithoutThrowing()
    {
        Assert.Equal("a/b", PathLexical.Join(["a/./b"], PathStyle.Unix, '/'));
        Assert.Equal(@"C:\x", PathLexical.Join([@"C:\..\x"], PathStyle.Windows, '\\'));
    }

    /// <summary>auto 分隔符判定扫描顺序：全部段按位置从左到右取首个分隔符；均无分隔符时回退本机风格（§2.7/§2.1）。</summary>
    [Fact]
    public void DetectSeparator_ScansAllSegmentsLeftToRight()
    {
        Assert.Equal('/', PathLexical.DetectSeparator(PathStyle.Auto, '\\', "a", "b/c"));
        Assert.Equal('\\', PathLexical.DetectSeparator(PathStyle.Auto, '/', @"a\b", "c/d"));
        Assert.Equal('/', PathLexical.DetectSeparator(PathStyle.Auto, '\\', "a", "b", "c/d"));
        // 全部段均无分隔符 → 回退给定的本机分隔符（用例显式给定，避免依赖运行平台）
        Assert.Equal('\\', PathLexical.DetectSeparator(PathStyle.Auto, '\\', "a", "b"));
        Assert.Equal('/', PathLexical.DetectSeparator(PathStyle.Auto, '/', "a", "b"));
        // 强制风格忽略输入分隔符
        Assert.Equal('\\', PathLexical.DetectSeparator(PathStyle.Windows, '/', "a/b", "c"));
        Assert.Equal('/', PathLexical.DetectSeparator(PathStyle.Unix, '\\', @"a\b", "c"));
    }

    /// <summary>段数越多规则不变（可变参语义）：8 段含 . / .. / 重复分隔符的混合拼接。</summary>
    [Fact]
    public void Join_ManySegments_SameRules()
    {
        string[] segments = ["usr", "local/", "/bin", ".", "sbin", "..", "lib", "x86_64"];
        Assert.Equal("usr/local/bin/lib/x86_64", PathLexical.Join(segments, PathStyle.Unix, '/'));
    }
}

/// <summary>
/// CanonicalRootKey 比较键的核心级边界（设计文档 §2.3 v0.5 UNC 裁决、§7.1 必测清单）：
/// RootsEqual 是 CanonicalRootKey 的唯一调用方，经它断言比较键行为；
/// **裸** server-only UNC 根剥尾分隔符同键，POSIX `//` / Unix `/` / 盘符 / 带 share UNC 不受波及；
/// `\\?\` 长路径前缀形态（含退化 `\\?\` 与 `\\?\UNC\<server>`）**显式排除**在归一之外（§2.3 裁决边界）。
/// </summary>
public class CanonicalRootKeyTests
{
    /// <summary>v0.5 裁决核心：`\\server` 与 `\\server\` 拆根后尾分隔符形态不同，但比较键相同。</summary>
    [Theory]
    [InlineData(@"\\server", @"\\server\")]
    [InlineData(@"\\server\", @"\\server")]
    [InlineData(@"\\SERVER", @"\\server\")]        // Windows 风格根忽略大小写叠加尾分隔符归一
    [InlineData("//server", @"\\server\")]         // 分隔符风格无关（既有规则叠加）
    public void ServerOnlyUncRoot_TrailingSeparator_SameKey(string a, string b)
        => Assert.True(PathLexical.RootsEqual(a, b));

    /// <summary>
    /// POSIX `//` 陷阱护栏：剥尾只命中“双前导分隔符 + 恰一个组件 + 尾分隔符”。
    /// 恰好两个字符的 `//` 不满足长度条件，不会被收成空串；它也不是 Windows 风格根
    /// （<see cref="PathLexical.IsWindowsStyleRoot"/>），组件比较走 Ordinal（§2.3）。
    /// </summary>
    [Theory]
    [InlineData("//", "/")]            // 双斜杠根 ≠ 单斜杠根（键 "//" 不被清空）
    [InlineData("//", "")]             // 键 "//" 不与空串相等
    [InlineData("/", "")]              // 单斜杠根键保持 "/"
    public void PosixRoots_KeySpaceNotDisturbed(string a, string b)
        => Assert.False(PathLexical.RootsEqual(a, b));

    /// <summary>键空间不塌缩：各形态根自身同一，互不意外相等。</summary>
    [Theory]
    [InlineData("//")]
    [InlineData("/")]
    [InlineData(@"C:\")]
    [InlineData(@"\\server")]
    [InlineData(@"\\server\")]
    [InlineData(@"\\server\share")]
    [InlineData(@"\\?\C:\")]
    public void RootEqualsItself(string root)
        => Assert.True(PathLexical.RootsEqual(root, root));

    /// <summary>既有根等价关系不变：不同 server / 不同 share / server-only vs 带 share / 盘符 vs UNC 均为不等。</summary>
    [Theory]
    [InlineData(@"\\server", @"\\other")]
    [InlineData(@"\\server\", @"\\other\")]
    [InlineData(@"\\server", @"\\server\share")]   // server-only 根与带 share 根不同键（尾分隔符归一不跨形态）
    [InlineData(@"\\server\share", @"\\server\other")]
    [InlineData(@"C:\", @"D:\")]
    [InlineData(@"C:\", @"\\server")]
    public void DifferentRoots_RemainUnequal(string a, string b)
        => Assert.False(PathLexical.RootsEqual(a, b));

    /// <summary>
    /// 带 share 的 UNC 根不受波及：既有大小写/分隔符风格无关同键行为不变。
    /// 注：`\\server\share\` 经 SplitUncRoot 拆根后尾分隔符落在 share 之后并入 remainder，
    /// 根恒为 `\\server\share` 形态（尾分隔符只可能出现在 server-only 根上，见 SplitRoot_BytesUnchanged）。
    /// </summary>
    [Theory]
    [InlineData(@"\\server\share", @"\\SERVER\Share")]   // 既有：Windows 风格根忽略大小写
    [InlineData(@"\\server\share", "//server/share")]     // 既有：分隔符风格无关
    [InlineData(@"\\server\share", @"\\server\share")]    // 自身同一
    public void UncWithShareRoot_Unchanged(string a, string b)
        => Assert.True(PathLexical.RootsEqual(a, b));

    /// <summary>拆根行为不变（只改比较键的外科约束）：server-only UNC 根的尾分隔符仍并入 root。</summary>
    [Theory]
    [InlineData(@"\\server", @"\\server", "")]
    [InlineData(@"\\server\", @"\\server\", "")]
    [InlineData(@"\\server\share\x", @"\\server\share", @"x")]
    public void SplitRoot_BytesUnchanged(string input, string expectedRoot, string expectedRemainder)
    {
        var (root, remainder) = PathLexical.SplitRoot(input);
        Assert.Equal(expectedRoot, root);
        Assert.Equal(expectedRemainder, remainder);
    }

    /// <summary>同一性端到端（纯函数层）：same 词法模式对 server-only UNC 尾分隔符对判定 same，resolved 形态各自保留。</summary>
    [Fact]
    public void SameLexical_ServerOnlyUncTrailingSeparator_IsSame()
    {
        SameResult r = PathLexical.SameLexical(
            @"\\server", @"\\server\", PathStyle.Auto, @"C:\cwd", PathStyle.Auto, '\\', forceIgnoreCase: false);
        Assert.True(r.Same);
        Assert.True(r.IgnoreCase);                    // 两侧均 Windows 风格根 → 默认忽略大小写
        Assert.Equal(@"\\server", r.ResolvedA);       // 既定裁决：same=true 但 resolved 形态可不同（§7.1）
        Assert.Equal(@"\\server\", r.ResolvedB);
    }

    /// <summary>相对化端到端（纯函数层）：尾分隔符对不再抛 no_relative_path，同根无组件 → "."。</summary>
    [Theory]
    [InlineData(@"\\server", @"\\server\", ".")]
    [InlineData(@"\\server\", @"\\server", ".")]
    public void Relative_ServerOnlyUncTrailingSeparatorPair_Computes(string from, string to, string expected)
        => Assert.Equal(expected,
            PathLexical.Relative(from, to, PathStyle.Auto, @"C:\cwd", PathStyle.Auto, '\\'));

    /// <summary>
    /// 回归护栏：`\\server\a` 拆根为 server+share 形式的完整 UNC 根（既有 SplitUncRoot 行为，v0.5 不触碰），
    /// 与 server-only 根或其它 share 级根均跨根 → 仍抛 no_relative_path（尾分隔符归一不跨根形态）。
    /// </summary>
    [Theory]
    [InlineData(@"\\server\a", @"\\server\b")]   // 不同 share 级根
    [InlineData(@"\\server", @"\\server\x")]     // server-only 根 vs share 级根
    [InlineData(@"\\server\", @"\\server\x")]    // 尾分隔符形式 vs share 级根
    public void Relative_ShareLevelRoots_StillThrowsNoRelativePath(string from, string to)
    {
        PathxException e = Assert.Throws<PathxException>(
            () => PathLexical.Relative(from, to, PathStyle.Auto, @"C:\cwd", PathStyle.Auto, '\\'));
        Assert.Equal("no_relative_path", e.Code);
        Assert.Equal(ExitCodes.ResultNo, e.ExitCode);
    }

    /// <summary>--base under 判定端到端（纯函数层）：base `\\server` 与 to `\\server\` 尾分隔符对同根 → 在下方，不回退。</summary>
    [Fact]
    public void RelativeWithBase_ServerOnlyUncTrailingSeparatorPair_UnderNotFallback()
    {
        RelativeResult r = PathLexical.RelativeWithBase(
            @"\\server", @"\\server\", @"\\server", PathStyle.Auto, @"C:\cwd", PathStyle.Auto, '\\');
        Assert.Equal(".", r.Relative);
        Assert.Equal(@"\\server", r.Base);
        Assert.False(r.FellBackToAbsolute);
    }

    /// <summary>--base 跨根回退端到端：to `\\server\x` 是 share 级根，与 base 不同根 → 回退绝对形态（§2.4 既有规则）。</summary>
    [Fact]
    public void RelativeWithBase_ServerOnlyVsShareLevelRoot_FallsBack()
    {
        RelativeResult r = PathLexical.RelativeWithBase(
            @"\\server", @"\\server\x", @"\\server", PathStyle.Auto, @"C:\cwd", PathStyle.Auto, '\\');
        Assert.Equal(@"\\server\x", r.Relative);
        Assert.True(r.FellBackToAbsolute);
    }

    /// <summary>
    /// §2.3 v0.5 裁决边界护栏：尾分隔符归一**只**覆盖裸 server-only UNC 根，任何 `\\?\` 长路径
    /// 前缀形态显式排除、原样返回键。若无排除，退化 `\\?\`（键 `//?/`）会被剥成 `//?` 而与
    /// UNC 根 `\\?`（server="?"）撞键，把 same/relative 从 v0.4 的 different 静默翻成 same。
    /// </summary>
    [Theory]
    [InlineData(@"\\?", @"\\?\")]                        // 退化长路径前缀 vs server="?" 的 UNC 根
    [InlineData(@"\\?\UNC\server", @"\\?\UNC\server\")]  // \\?\UNC\ 前缀形态
    [InlineData(@"\\?\UNC\SERVER\", @"\\?\UNC\server")]  // 排除剥尾不掩盖大小写归一：尾分隔符差异仍在
    public void LongPathPrefixRoots_ExcludedFromTrailingSeparatorUnification(string a, string b)
        => Assert.False(PathLexical.RootsEqual(a, b));

    /// <summary>
    /// 异体拼写护栏：正斜杠裸 server-only UNC 根 `//?` 与 `//?\` 不以 `\\?\` 开头，
    /// 不受长路径前缀排除波及，剥尾归一后同键 → RootsEqual = true。
    /// </summary>
    [Fact]
    public void ForwardSlashQuestionUnc_NotExcluded_RootsEqual()
        => Assert.True(PathLexical.RootsEqual("//?", @"//?\"));

    /// <summary>排除剥尾不波及既有键归一：`\\?\` 前缀根仍做分隔符统一 + Windows 风格忽略大小写。</summary>
    [Theory]
    [InlineData(@"\\?\C:\", @"\\?\c:\")]                            // 忽略大小写
    [InlineData(@"\\?\C:\", @"\\?\C:\")]                            // 自身同一
    [InlineData(@"\\?\UNC\server\share", @"\\?\UNC\SERVER\Share")]   // 前缀 UNC 的大小写归一不变
    public void LongPathPrefixRoots_ExistingKeyUnificationUnchanged(string a, string b)
        => Assert.True(PathLexical.RootsEqual(a, b));

    /// <summary>端到端（纯函数层）：`\\?` 与 `\\?\` 判定 different（保持 v0.4 行为，不被剥尾翻转）。</summary>
    [Fact]
    public void SameLexical_LongPathPrefixVsUncQuestionRoot_IsDifferent()
        => Assert.False(PathLexical.SameLexical(
            @"\\?", @"\\?\", PathStyle.Auto, @"C:\cwd", PathStyle.Auto, '\\', forceIgnoreCase: false).Same);

    /// <summary>端到端（纯函数层）：relative 同样保持 v0.4 行为——跨根 → no_relative_path（退出码 1）。</summary>
    [Fact]
    public void Relative_LongPathPrefixVsUncQuestionRoot_StillThrowsNoRelativePath()
    {
        PathxException e = Assert.Throws<PathxException>(
            () => PathLexical.Relative(@"\\?", @"\\?\", PathStyle.Auto, @"C:\cwd", PathStyle.Auto, '\\'));
        Assert.Equal("no_relative_path", e.Code);
        Assert.Equal(ExitCodes.ResultNo, e.ExitCode);
    }
}
