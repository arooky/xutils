namespace Pathx;

/// <summary>
/// 路径风格转换（设计文档 §2.3 convert）。纯函数、零 I/O：
/// 输入按联合解析规则解释（同 --as auto 的输入规则），转换前先做词法规范化（同 normalize），
/// 输出分隔符由目标风格完全决定（windows → \，unix / wsl → /）。
/// </summary>
public static class PathConvert
{
    /// <summary>目标风格的合法取值（CLI 层 AcceptOnlyFromAmong 与本类共用同一清单）。</summary>
    public const string ToWindowsStyle = "windows";
    public const string ToUnixStyle = "unix";
    public const string ToWslStyle = "wsl";

    /// <summary>按 §2.3 转换规则表做风格转换；不可转换组合抛 unsupported_conversion（退出码 3）。</summary>
    public static ConvertResult Convert(string input, string to, bool preserveCase)
    {
        if (string.IsNullOrEmpty(input))
        {
            throw PathxException.InvalidPath("path is empty");
        }
        var (root, rest) = PathLexical.SplitRoot(input, posix: false);
        List<string> parts = PathLexical.CollapseSegments(rest, root is not null, posix: false);
        string converted = to switch
        {
            ToWindowsStyle => ToWindowsPath(root, parts, preserveCase),
            ToUnixStyle => ToUnixPath(root, parts),
            ToWslStyle => ToWslPath(root, parts, preserveCase),
            // 非法取值由 CLI 层拦截为退出码 2，此分支仅为完整性
            _ => throw PathxException.UnsupportedConversion($"unknown target style '{to}'"),
        };
        return new ConvertResult(input, to, converted);
    }

    /// <summary>--to windows：盘符/UNC/长路径前缀原样保留；/mnt/&lt;x&gt; 还原为盘符；其余 Unix 绝对路径不可转换。</summary>
    private static string ToWindowsPath(string? root, List<string> parts, bool preserveCase)
    {
        if (root is null || IsLongPathPrefix(root) || IsUnc(root) || IsDrive(root))
        {
            return PathLexical.Render(root, parts, '\\'); // 相对路径仅换分隔符；其余结构原样保留
        }
        // Unix 根：仅 /mnt/<x>/... 可还原为盘符（<x> 为单个 ASCII 字母，大小写均识别）
        if (TryMountDrive(parts, out char drive, out List<string> tail))
        {
            char letter = preserveCase ? drive : char.ToUpperInvariant(drive);
            return PathLexical.Render($"{letter}:\\", tail, '\\');
        }
        throw PathxException.UnsupportedConversion(
            "cannot convert unix absolute path to windows style: no drive letter to restore");
    }

    /// <summary>--to unix：盘符保留（大小写不变）、UNC 转 //server/share、\\?\ 前缀不可转换。</summary>
    private static string ToUnixPath(string? root, List<string> parts)
    {
        if (IsLongPathPrefix(root))
        {
            throw PathxException.UnsupportedConversion(
                @"cannot convert \\?\ prefixed path to unix style: the syntax is windows-only");
        }
        return PathLexical.Render(root, parts, '/');
    }

    /// <summary>--to wsl：盘符转 /mnt/&lt;x&gt;（默认小写）；UNC 与 \\?\ 前缀不可转换；Unix 绝对与相对路径原样。</summary>
    private static string ToWslPath(string? root, List<string> parts, bool preserveCase)
    {
        if (IsLongPathPrefix(root))
        {
            throw PathxException.UnsupportedConversion(
                @"cannot convert \\?\ prefixed path to wsl style: the syntax is windows-only");
        }
        if (IsUnc(root))
        {
            throw PathxException.UnsupportedConversion(
                "cannot convert UNC path to wsl style: WSL has no stable /mnt mapping for UNC shares");
        }
        if (IsDrive(root))
        {
            char letter = preserveCase ? root![0] : char.ToLowerInvariant(root![0]);
            string tail = parts.Count == 0 ? "" : "/" + string.Join('/', parts);
            return $"/mnt/{letter}{tail}";
        }
        // Unix 绝对（含已是 wsl 风格的 /mnt/<x>/...）与相对路径：仅换分隔符
        return PathLexical.Render(root, parts, '/');
    }

    /// <summary>WSL 挂载点识别：/mnt/&lt;x&gt;/... 中 &lt;x&gt; 为单个 ASCII 字母。</summary>
    private static bool TryMountDrive(List<string> parts, out char drive, out List<string> tail)
    {
        if (parts.Count >= 2
            && string.Equals(parts[0], "mnt", StringComparison.Ordinal)
            && parts[1].Length == 1
            && char.IsAsciiLetter(parts[1][0]))
        {
            drive = parts[1][0];
            tail = parts.GetRange(2, parts.Count - 2);
            return true;
        }
        drive = '\0';
        tail = [];
        return false;
    }

    private static bool IsLongPathPrefix(string? root)
        => root is not null && root.StartsWith(@"\\?\", StringComparison.Ordinal);

    private static bool IsUnc(string? root)
        => root is not null && root.Length >= 2 && PathLexical.IsSep(root[0]) && PathLexical.IsSep(root[1]);

    private static bool IsDrive(string? root)
        => root is not null && root.Length == 3 && root[1] == ':';
}
