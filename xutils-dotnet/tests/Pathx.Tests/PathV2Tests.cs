using Pathx;

namespace Pathx.Tests;

/// <summary>
/// v0.2 词法核心的纯函数测试（设计文档 §2.3 isabs / same 词法模式）。
/// 零 I/O，任意平台均可运行任意风格路径用例（§7）。
/// </summary>
public class IsAbsTests
{
    [Theory]
    // 盘符 / UNC / \\?\ 前缀 / Unix 根 → 绝对
    [InlineData(@"C:\proj\a", true, "windows")]
    [InlineData("C:/proj/a", true, "windows")]
    [InlineData(@"\\server\share", true, "unc")]
    [InlineData("//server/share", true, "unc")]
    [InlineData(@"\\?\C:\x", true, "windows")]
    [InlineData(@"\\?\UNC\server\share\x", true, "unc")]
    [InlineData("/a/b", true, "unix")]
    // 盘符相对形式：词法核心把 C: 解释为根 C:\ → 判为绝对（有意区别于 Node.js，§2.3）
    [InlineData("C:foo", true, "windows")]
    // 单前导分隔符在联合解析下拆出根 → 绝对，kind=unix
    [InlineData(@"\foo", true, "unix")]
    // 相对路径
    [InlineData("../x", false, "relative")]
    [InlineData("a/b", false, "relative")]
    [InlineData("main.cpp", false, "relative")]
    public void IsAbs_Auto(string input, bool absolute, string kind)
    {
        IsAbsResult r = PathLexical.IsAbs(input, PathStyle.Auto);
        Assert.Equal(absolute, r.Absolute);
        Assert.Equal(kind, r.Kind);
        Assert.Equal(input, r.Input);
    }

    [Theory]
    // POSIX 规则下 \ 是普通字符：盘符与 UNC 均不成立
    [InlineData(@"C:\a", false, "relative")]
    [InlineData(@"\\server\share", false, "relative")]
    [InlineData("/a", true, "unix")]
    public void IsAbs_AsUnix(string input, bool absolute, string kind)
    {
        IsAbsResult r = PathLexical.IsAbs(input, PathStyle.Unix);
        Assert.Equal(absolute, r.Absolute);
        Assert.Equal(kind, r.Kind);
    }

    [Fact]
    public void IsAbs_Empty_ThrowsInvalidPath()
    {
        PathxException e = Assert.Throws<PathxException>(() => PathLexical.IsAbs("", PathStyle.Auto));
        Assert.Equal("invalid_path", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }
}

/// <summary>same 词法模式的纯函数测试（§2.3 same；大小写策略与 relative 同一原语）。</summary>
public class SameLexicalTests
{
    private const string Base = @"C:\base";

    private static SameResult Same(string a, string b, bool ci = false, PathStyle style = PathStyle.Auto)
        => PathLexical.SameLexical(a, b, style, Base, PathStyle.Auto, '\\', ci);

    [Fact]
    public void WindowsRoot_IgnoresCaseByDefault()
    {
        SameResult r = Same(@"C:\X\a", @"c:\x\a");
        Assert.True(r.Same);
        Assert.True(r.IgnoreCase);
        Assert.Equal("lexical", r.Mode);
        Assert.Equal(@"C:\X\a", r.ResolvedA);
        Assert.Equal(@"c:\x\a", r.ResolvedB);
    }

    [Fact]
    public void UnixRoot_CaseSensitiveByDefault()
    {
        SameResult r = Same("/A", "/a");
        Assert.False(r.Same);
        Assert.False(r.IgnoreCase);
    }

    [Fact]
    public void UnixRoot_CiForcesIgnoreCase()
    {
        SameResult r = Same("/A", "/a", ci: true);
        Assert.True(r.Same);
        Assert.True(r.IgnoreCase);
    }

    [Fact]
    public void RelativeVsAbsolute_SameLocation()
    {
        // 相对路径基于 base 绝对化后与绝对路径同位置
        SameResult r = Same(@"sub\.\x", @"C:\base\sub\x");
        Assert.True(r.Same);
    }

    [Fact]
    public void DotDotFolding_SameLocation()
    {
        SameResult r = Same(@"C:\proj\a\..\config.json", @"C:\proj\config.json");
        Assert.True(r.Same);
    }

    [Fact]
    public void SeparatorStyleDifference_DoesNotAffectIdentity()
    {
        Assert.True(Same("C:/x/y", @"C:\x\y").Same);
    }

    [Fact]
    public void DifferentDrives_AreDifferentNotError()
    {
        SameResult r = Same(@"C:\x", @"D:\x");
        Assert.False(r.Same);
    }

    [Fact]
    public void MixedRootStyles_AreDifferentNotError()
    {
        // C:\x vs /x：不同风格根 → 合法判定“不同”，不报错
        SameResult r = Same(@"C:\x", "/x");
        Assert.False(r.Same);
    }

    [Fact]
    public void PrefixOnly_IsDifferent()
    {
        Assert.False(Same(@"C:\a", @"C:\a\b").Same);
    }

    [Theory]
    [InlineData("", "b")]
    [InlineData("a", "")]
    public void EmptyOperand_ThrowsInvalidPath(string a, string b)
    {
        PathxException e = Assert.Throws<PathxException>(() => Same(a, b));
        Assert.Equal("invalid_path", e.Code);
    }
}

/// <summary>convert 的纯函数测试（§2.3 转换规则表逐行覆盖）。</summary>
public class PathConvertTests
{
    [Theory]
    // 盘符
    [InlineData(@"C:\x", "windows", @"C:\x")]
    [InlineData("C:/x", "windows", @"C:\x")]
    [InlineData(@"C:\x", "unix", "C:/x")]
    [InlineData(@"c:\x", "unix", "c:/x")]
    [InlineData(@"C:\Users\User\Project", "wsl", "/mnt/c/Users/User/Project")]
    [InlineData("C:", "wsl", "/mnt/c")]
    // WSL 挂载点
    [InlineData("/mnt/d/data", "windows", @"D:\data")]
    [InlineData("/mnt/C/x", "windows", @"C:\x")]
    [InlineData("/mnt/c", "windows", @"C:\")]
    [InlineData("/mnt/d/data", "unix", "/mnt/d/data")]
    [InlineData("/mnt/d/data", "wsl", "/mnt/d/data")]
    // UNC
    [InlineData(@"\\server\share\x", "windows", @"\\server\share\x")]
    [InlineData(@"\\server\share\x", "unix", "//server/share/x")]
    // \\?\ 前缀
    [InlineData(@"\\?\C:\x", "windows", @"\\?\C:\x")]
    // Unix 绝对（非挂载）
    [InlineData("/a/b", "unix", "/a/b")]
    [InlineData("/a/b", "wsl", "/a/b")]
    // 相对路径：仅换分隔符（wsl 不报错）
    [InlineData(@"a\b", "windows", @"a\b")]
    [InlineData(@"a\b", "unix", "a/b")]
    [InlineData(@"a\b", "wsl", "a/b")]
    // 先规范化再转换
    [InlineData(@"C:\a\..\b", "wsl", "/mnt/c/b")]
    public void Convert_RuleTable(string input, string to, string expected)
        => Assert.Equal(expected, PathConvert.Convert(input, to, preserveCase: false).Converted);

    [Theory]
    [InlineData(@"D:\x", "wsl", "/mnt/D/x")]
    [InlineData("/mnt/d/x", "windows", @"d:\x")]
    // --to unix 下 --preserve-case 静默无效果（盘符本就原样保留）
    [InlineData(@"D:\x", "unix", "D:/x")]
    public void Convert_PreserveCase(string input, string to, string expected)
        => Assert.Equal(expected, PathConvert.Convert(input, to, preserveCase: true).Converted);

    [Theory]
    // Unix 绝对路径无盘符可还原
    [InlineData("/a/b", "windows")]
    [InlineData("/mnt", "windows")]
    [InlineData("/mnt/", "windows")]
    [InlineData("/mnt/xy", "windows")]
    // UNC → wsl
    [InlineData(@"\\server\share\x", "wsl")]
    // \\?\ → unix / wsl
    [InlineData(@"\\?\C:\x", "unix")]
    [InlineData(@"\\?\C:\x", "wsl")]
    [InlineData(@"\\?\UNC\server\share", "unix")]
    public void Convert_Unsupported(string input, string to)
    {
        PathxException e = Assert.Throws<PathxException>(() => PathConvert.Convert(input, to, false));
        Assert.Equal("unsupported_conversion", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    [Fact]
    public void Convert_Empty_ThrowsInvalidPath()
    {
        PathxException e = Assert.Throws<PathxException>(() => PathConvert.Convert("", "wsl", false));
        Assert.Equal("invalid_path", e.Code);
    }

    [Fact]
    public void Convert_ResultCarriesInputAndTarget()
    {
        ConvertResult r = PathConvert.Convert(@"C:\x", "wsl", false);
        Assert.Equal(@"C:\x", r.Input);
        Assert.Equal("wsl", r.To);
    }
}

/// <summary>uri 的纯函数测试（§2.3 uri；RFC 8089 + RFC 3986）。</summary>
public class PathUriTests
{
    private const string Base = @"C:\base";

    private static string Encode(string input)
        => PathUri.Encode(input, Base, PathStyle.Auto).Uri!;

    private static string Decode(string input) => PathUri.Decode(input).Path!;

    [Theory]
    [InlineData(@"D:\x", "file:///D:/x")]
    [InlineData(@"d:\x", "file:///d:/x")]
    [InlineData(@"D:\a b.txt", "file:///D:/a%20b.txt")]
    [InlineData(@"D:\测试\a b.txt", "file:///D:/%E6%B5%8B%E8%AF%95/a%20b.txt")]
    [InlineData(@"\\server\share\x", "file://server/share/x")]
    [InlineData(@"\\?\UNC\server\share\x", "file://server/share/x")]
    [InlineData(@"\\?\C:\x", "file:///C:/x")]
    [InlineData("/a/b", "file:///a/b")]
    [InlineData(@"C:\a\..\b", "file:///C:/b")]
    public void Encode_Golden(string input, string expected) => Assert.Equal(expected, Encode(input));

    [Fact]
    public void Encode_Relative_IsAbsolutizedAgainstBase()
        => Assert.Equal("file:///C:/base/x", Encode("x"));

    [Fact]
    public void Encode_UsesUppercaseHexAndPercent20()
    {
        // 空格 → %20（不用 +）；十六进制大写
        string uri = Encode(@"D:\a b\c#d");
        Assert.Contains("a%20b", uri);
        Assert.Contains("%23", uri);
        Assert.DoesNotContain("+", uri);
    }

    [Fact]
    public void Encode_Empty_ThrowsInvalidPath()
    {
        PathxException e = Assert.Throws<PathxException>(() => PathUri.Encode("", Base, PathStyle.Auto));
        Assert.Equal("invalid_path", e.Code);
    }

    [Fact]
    public void Encode_ResultSchema_PathIsNull()
    {
        UriResult r = PathUri.Encode(@"D:\x", Base, PathStyle.Auto);
        Assert.Equal("encode", r.Direction);
        Assert.Null(r.Path);
        Assert.NotNull(r.Uri);
    }

    [Theory]
    [InlineData("file:///D:/a%20b.txt", @"D:\a b.txt")]
    [InlineData("file:///D:/x", @"D:\x")]
    [InlineData("FILE:///D:/x", @"D:\x")]                       // scheme 大小写不敏感
    [InlineData("file:/D:/x", @"D:\x")]                          // RFC 8089 单斜杠形式
    [InlineData("file:///d|/x", @"d:\x")]                        // 古体竖线形式
    [InlineData("file://localhost/D:/x", @"D:\x")]
    [InlineData("file://server/share/x", @"\\server\share\x")]
    [InlineData("file:///a/b", "/a/b")]
    [InlineData("file:///%E6%B5%8B%E8%AF%95/a", "/测试/a")]
    [InlineData("file:///D:/a%2Fb", @"D:\a/b")]                  // %2F 逐段解码后不退化为分隔符
    public void Decode_Golden(string input, string expected) => Assert.Equal(expected, Decode(input));

    [Theory]
    [InlineData("http://x")]
    [InlineData("relative/path")]
    public void Decode_NotFileUri(string input)
    {
        PathxException e = Assert.Throws<PathxException>(() => PathUri.Decode(input));
        Assert.Equal("not_file_uri", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    [Theory]
    [InlineData("file:///a%ZZb")]        // 非法十六进制
    [InlineData("file:///a%E6")]         // 截断的 UTF-8 序列
    [InlineData("file:///a%9Fb")]        // 非法 UTF-8 起始字节
    [InlineData("file:///a%00b")]        // 解码后含 NUL
    [InlineData("file:///a?x=1")]        // 含 query
    [InlineData("file:///a#frag")]       // 含 fragment
    [InlineData("file:x")]               // 非绝对形式
    public void Decode_InvalidUri(string input)
    {
        PathxException e = Assert.Throws<PathxException>(() => PathUri.Decode(input));
        Assert.Equal("invalid_uri", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    [Fact]
    public void Decode_Empty_ThrowsInvalidPath()
    {
        PathxException e = Assert.Throws<PathxException>(() => PathUri.Decode(""));
        Assert.Equal("invalid_path", e.Code);
    }

    [Fact]
    public void Decode_ResultSchema_UriIsNull()
    {
        UriResult r = PathUri.Decode("file:///D:/x");
        Assert.Equal("decode", r.Direction);
        Assert.Null(r.Uri);
        Assert.NotNull(r.Path);
    }

    [Theory]
    [InlineData(@"D:\测试\a b.txt")]
    [InlineData(@"\\server\share\x")]
    [InlineData("/a/b")]
    public void EncodeThenDecode_RoundTrips(string path)
        => Assert.Equal(path, Decode(Encode(path)));
}

/// <summary>quote 的纯函数测试（§2.3 转义规则表与 auto 探测顺序）。</summary>
public class PathQuoteTests
{
    [Theory]
    // bash 默认：单引号包裹，内嵌 ' → '\''
    [InlineData("/tmp/plain", PathQuote.Bash, false, "/tmp/plain")]
    [InlineData("/tmp/a b", PathQuote.Bash, false, "'/tmp/a b'")]
    [InlineData("/tmp/a b's file", PathQuote.Bash, false, @"'/tmp/a b'\''s file'")]
    [InlineData("", PathQuote.Bash, false, "''")]
    // bash --raw：非安全字符逐个前置 \
    [InlineData("a b", PathQuote.Bash, true, @"a\ b")]
    [InlineData("/tmp/plain", PathQuote.Bash, true, "/tmp/plain")]
    [InlineData("", PathQuote.Bash, true, "")]
    // powershell 默认：单引号包裹，内嵌 ' 双写
    [InlineData(@"D:\Program Files\App", PathQuote.PowerShell, false, @"'D:\Program Files\App'")]
    [InlineData(@"D:\plain", PathQuote.PowerShell, false, @"D:\plain")]
    [InlineData("it's", PathQuote.PowerShell, false, "'it''s'")]
    [InlineData("", PathQuote.PowerShell, false, "''")]
    // powershell --raw：元字符逐个前置反引号
    [InlineData("a b", PathQuote.PowerShell, true, "a` b")]
    [InlineData("a$b", PathQuote.PowerShell, true, "a`$b")]
    // powershell 默认：管道/重定向/通配符必须触发引用（评审修复：防粘贴即执行注入）
    [InlineData(@"C:\logs\error.txt|Get-Process", PathQuote.PowerShell, false, @"'C:\logs\error.txt|Get-Process'")]
    [InlineData("a<b", PathQuote.PowerShell, false, "'a<b'")]
    [InlineData("a>b", PathQuote.PowerShell, false, "'a>b'")]
    [InlineData("a*b", PathQuote.PowerShell, false, "'a*b'")]
    [InlineData("a?b", PathQuote.PowerShell, false, "'a?b'")]
    // powershell --raw：新增五元字符同样前置反引号
    [InlineData("a|b", PathQuote.PowerShell, true, "a`|b")]
    [InlineData("a<b>c", PathQuote.PowerShell, true, "a`<b`>c")]
    [InlineData("a*b?c", PathQuote.PowerShell, true, "a`*b`?c")]
    // cmd：双引号包裹，" → ""，% → %%
    [InlineData("%PATH%", PathQuote.Cmd, false, "\"%%PATH%%\"")]
    // cmd：! 触发引用（评审修复：cmd /V:ON delayed expansion 下裸 !VAR! 会被展开）
    [InlineData("!PATH!", PathQuote.Cmd, false, "\"!PATH!\"")]
    [InlineData(@"D:\a b", PathQuote.Cmd, false, "\"D:\\a b\"")]
    [InlineData(@"D:\plain", PathQuote.Cmd, false, @"D:\plain")]
    [InlineData("", PathQuote.Cmd, false, "\"\"")]
    // Unicode 不转义不编码，仅按引号规则包裹
    [InlineData("/tmp/测试 🚀", PathQuote.Bash, false, "'/tmp/测试 🚀'")]
    [InlineData("/tmp/测试", PathQuote.Bash, false, "'/tmp/测试'")]
    public void Quote_RuleTable(string input, string shell, bool raw, string expected)
        => Assert.Equal(expected, PathQuote.Quote(input, shell, raw).Quoted);

    [Theory]
    [InlineData(PathQuote.Bash)]
    [InlineData(PathQuote.PowerShell)]
    public void Quote_Newline_SafeInSingleQuotes(string shell)
    {
        string quoted = PathQuote.Quote("a\nb", shell, raw: false).Quoted;
        Assert.Equal("'a\nb'", quoted);
    }

    [Theory]
    [InlineData("a\nb")]
    [InlineData("a\rb")]
    public void Quote_Cmd_Newline_Unquotable(string input)
    {
        PathxException e = Assert.Throws<PathxException>(() => PathQuote.Quote(input, PathQuote.Cmd, false));
        Assert.Equal("unquotable", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    /// <summary>
    /// --raw 下换行/回车不可安全逐字符转义（\ 与反引号前置换行分别是 bash 与 PowerShell
    /// 的续行符，换行会被吞掉）→ unquotable，退出码 3（评审修复，§2.3）。
    /// </summary>
    [Theory]
    [InlineData("a\nb", PathQuote.Bash)]
    [InlineData("a\rb", PathQuote.Bash)]
    [InlineData("a\nb", PathQuote.PowerShell)]
    [InlineData("a\rb", PathQuote.PowerShell)]
    public void Quote_Raw_Newline_Unquotable(string input, string shell)
    {
        PathxException e = Assert.Throws<PathxException>(() => PathQuote.Quote(input, shell, raw: true));
        Assert.Equal("unquotable", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    [Fact]
    public void Quote_ResultSchema()
    {
        QuoteResult r = PathQuote.Quote("a b", PathQuote.Bash, raw: true);
        Assert.Equal("a b", r.Input);
        Assert.Equal(PathQuote.Bash, r.Shell);
        Assert.True(r.Raw);
    }

    [Theory]
    // 1) Windows + PSModulePath 非空 → powershell
    [InlineData(@"C:\Modules", null, true, PathQuote.PowerShell)]
    [InlineData(@"C:\Modules", "/bin/bash", true, PathQuote.PowerShell)]
    // 2) SHELL 文件名整体匹配已知 POSIX shell 清单 → bash
    [InlineData(null, "/bin/bash", false, PathQuote.Bash)]
    [InlineData(null, "/bin/zsh", false, PathQuote.Bash)]
    [InlineData(null, "/bin/dash", false, PathQuote.Bash)]
    [InlineData(null, "/bin/sh", false, PathQuote.Bash)]
    // 非 Windows 平台上 PSModulePath 不参与判定（第 1 条要求平台为 Windows）
    [InlineData("/usr/share/powershell", "/bin/bash", false, PathQuote.Bash)]
    // SHELL 不匹配已知 shell → 继续回退
    [InlineData(null, "/usr/bin/fish", false, PathQuote.Bash)]
    [InlineData(null, "/usr/bin/fish", true, PathQuote.PowerShell)]
    // 3) 回退：Windows → powershell，其他 → bash
    [InlineData(null, null, true, PathQuote.PowerShell)]
    [InlineData(null, null, false, PathQuote.Bash)]
    [InlineData("", "", true, PathQuote.PowerShell)]
    public void DetectShell_Order(string? psModulePath, string? shellEnv, bool isWindows, string expected)
        => Assert.Equal(expected, PathQuote.DetectShell(psModulePath, shellEnv, isWindows));
}
