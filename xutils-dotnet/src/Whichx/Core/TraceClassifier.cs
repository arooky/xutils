using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Whichx;

/// <summary>
/// --trace 的文件检查探针（设计文档 §2.3）：与 IExecutableProbe 同一注入模式，
/// 判定逻辑（TraceClassifier）保持纯函数、可用假探针单测；全部操作只读，绝不执行候选。
/// </summary>
public interface IFileInspector
{
    /// <summary>文件是否存在（用于旁置 .shim 文件探测）。</summary>
    bool FileExists(string path);

    /// <summary>文件字节长度；不可访问时返回 -1（App Execution Alias 判定需要精确的 0）。</summary>
    long FileLength(string path);

    /// <summary>是否为重解析点（FileAttributes.ReparsePoint；不可访问时按否处理）。</summary>
    bool IsReparsePoint(string path);

    /// <summary>符号链接的原始目标（FileSystemInfo.LinkTarget，可为相对路径）；非符号链接或不可访问时为 null。</summary>
    string? GetLinkTarget(string path);

    /// <summary>只读文件头部至多 maxBytes 字节（魔数与脚本文本判定用）；不可访问时返回空数组。</summary>
    byte[] ReadHead(string path, int maxBytes);

    /// <summary>
    /// 只读探测文件版本（--probe-version，设计文档 §2.3）：Windows 读 PE VERSIONINFO 资源；
    /// 非 PE / 无版本信息 / 不可访问时返回 null，绝不执行目标命令。
    /// </summary>
    string? FileVersion(string path);

    /// <summary>只读探测文件元数据（--stat，设计文档 §2.7.1）；不可访问时返回 null。</summary>
    (long Size, DateTimeOffset ModifiedUtc)? Stat(string path);

    /// <summary>只读计算文件内容指纹 SHA-256/64（--hash，设计文档 §2.7.2）；不可访问时返回 null。</summary>
    string? ContentHash(string path);
}

/// <summary>真实文件系统探针（I/O 边界，无单测；逻辑全部在 TraceClassifier）。</summary>
internal sealed class SystemFileInspector : IFileInspector
{
    public bool FileExists(string path) => File.Exists(path);

    public long FileLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (IOException) { return -1; }
        catch (UnauthorizedAccessException) { return -1; }
    }

    public bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public string? GetLinkTarget(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public byte[] ReadHead(string path, int maxBytes)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] buffer = new byte[maxBytes];
            int total = 0;
            int read;
            while (total < maxBytes && (read = stream.Read(buffer, total, maxBytes - total)) > 0)
            {
                total += read;
            }
            return buffer[..total];
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    public string? FileVersion(string path)
    {
        try
        {
            // FileVersionInfo 为只读解析 PE 版本资源（非反射，AOT 兼容，由 IsAotCompatible 构建验证）；
            // 非 PE 文件不抛异常而是返回空信息，空串归一为 null
            string? version = FileVersionInfo.GetVersionInfo(path).FileVersion;
            return string.IsNullOrEmpty(version) ? null : version;
        }
        catch (FileNotFoundException) { return null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public (long Size, DateTimeOffset ModifiedUtc)? Stat(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return (info.Length, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public string? ContentHash(string path)
    {
        try
        {
            // 流式读取，恒定 80KB 缓冲；FileShare.ReadWrite 不锁定正在被写入的候选（设计文档 §2.7.2）
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 81920);
            byte[] hash = SHA256.HashData(fs);
            return Convert.ToHexStringLower(hash[..8]);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}

/// <summary>
/// --trace 类型判定（设计文档 §2.3）：binary / symlink / shim / script / unknown。
/// 判定手段限于读文件头、重解析点元数据与文本内容（旁置 .shim 文件），绝不执行候选。
/// Windows 判定序：符号链接 → App Execution Alias（0 字节重解析点）→ Scoop shim（旁置 .shim 文件）
/// → .cmd/.bat 脚本转发 → MZ 魔数；Unix：符号链接 → shebang 脚本 → ELF/Mach-O 魔数；余为 unknown。
/// </summary>
public static class TraceClassifier
{
    /// <summary>符号链接逐跳追踪上限（环由 visited 集防护，超长链在此截断）。</summary>
    private const int MaxSymlinkHops = 8;

    /// <summary>文本/魔数判定的读取上限（shim 声明与脚本转发行均在文件头部）。</summary>
    private const int HeadBytes = 4096;

    public static TraceDto Classify(string path, bool isWindows, IFileInspector fs)
    {
        // 1) 符号链接：LinkTarget 非空即判定（App Execution Alias 的重解析点标签非符号链接，LinkTarget 为 null）
        string? linkTarget = fs.GetLinkTarget(path);
        if (linkTarget is not null)
        {
            return ClassifySymlink(path, linkTarget, isWindows, fs);
        }
        if (isWindows)
        {
            // 2) App Execution Alias：0 字节重解析点（IO_REPARSE_TAG_APPEXECLINK），目标无法只读解析 → target=null
            if (fs.IsReparsePoint(path) && fs.FileLength(path) == 0)
            {
                return new TraceDto("shim", null, []);
            }
            // 3) Scoop shim：旁置同名 .shim 文件以 "path = <目标>" 行声明真实目标
            string sidecar = Path.ChangeExtension(path, ".shim");
            if (!sidecar.Equals(path, StringComparison.OrdinalIgnoreCase) && fs.FileExists(sidecar))
            {
                string? target = ParseScoopShim(HeadText(fs, sidecar));
                return new TraceDto("shim", target, target is null ? [] : [path, target]);
            }
            // 4) .cmd / .bat 脚本转发：启发式提取含 %* 的转发行首个可执行 token
            string extension = Path.GetExtension(path);
            if (extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".bat", StringComparison.OrdinalIgnoreCase))
            {
                string? target = ParseCmdForward(HeadText(fs, path), Path.GetDirectoryName(path) ?? "");
                return new TraceDto("script", target, target is null ? [] : [path, target]);
            }
        }
        byte[] head = fs.ReadHead(path, HeadBytes);
        if (IsBinaryMagic(head, isWindows))
        {
            return new TraceDto("binary", null, []);
        }
        if (!isWindows && head.Length >= 2 && head[0] == (byte)'#' && head[1] == (byte)'!')
        {
            // Unix shebang 脚本：启发式提取 exec 转发行目标（无 exec 行 → target=null，仍判定为 script）
            string? target = ParseShebangForward(DecodeText(head));
            return new TraceDto("script", target, target is null ? [] : [path, target]);
        }
        return new TraceDto("unknown", null, []);
    }

    /// <summary>
    /// 符号链接逐跳追踪：相对目标按当前文件所在目录解析为绝对路径；
    /// target 为直接目标（第一跳），chain 为完整链（首元素为候选自身）；
    /// 环（visited 集命中）与超长链（MaxSymlinkHops）终止追踪，已走过的链原样输出。
    /// </summary>
    private static TraceDto ClassifySymlink(string path, string firstTarget, bool isWindows, IFileInspector fs)
    {
        var visited = new HashSet<string>(isWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
        {
            path,
        };
        List<string> chain = [path];
        string current = path;
        string? directTarget = null;
        string? raw = firstTarget;
        for (int hop = 0; raw is not null && hop < MaxSymlinkHops; hop++)
        {
            string resolved;
            try
            {
                resolved = Path.GetFullPath(raw, Path.GetDirectoryName(current) ?? current);
            }
            catch (ArgumentException)
            {
                break; // 目标含非法字符：终止追踪，保留已解析的链
            }
            directTarget ??= resolved;
            if (!visited.Add(resolved))
            {
                break; // 链上出现环：终止追踪
            }
            chain.Add(resolved);
            current = resolved;
            raw = fs.GetLinkTarget(current);
        }
        return new TraceDto("symlink", directTarget, [.. chain]);
    }

    /// <summary>解析 Scoop .shim 文件的 "path = <目标>" 行（目标可被双引号包裹）；无该行 → null。</summary>
    internal static string? ParseScoopShim(string text)
    {
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r').Trim();
            int eq = line.IndexOf('=');
            if (eq > 0 && line[..eq].Trim().Equals("path", StringComparison.OrdinalIgnoreCase))
            {
                string value = line[(eq + 1)..].Trim().Trim('"');
                return value.Length == 0 ? null : value;
            }
        }
        return null;
    }

    /// <summary>
    /// 只提取含 %* 的直接调用或 call 目标。跳过注释、标签和回显，
    /// %~dp0 按脚本目录展开，不执行命令或展开其他变量。
    /// </summary>
    internal static string? ParseCmdForward(string text, string scriptDirectory)
    {
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r').Trim().TrimStart('@').Trim();
            if (!line.Contains("%*") || line.StartsWith(':'))
            {
                continue;
            }
            if (StartsWithWord(line, "rem") || StartsWithWord(line, "echo"))
            {
                continue;
            }
            if (StartsWithWord(line, "call"))
            {
                line = line[4..].TrimStart();
            }
            string? token = FirstToken(line);
            if (token is null || token.StartsWith(':') || token.Contains("%*"))
            {
                return null;
            }
            string prefix = scriptDirectory.Length == 0 || scriptDirectory.EndsWith('\\')
                ? scriptDirectory
                : scriptDirectory + '\\';
            return ReplaceIgnoreCase(token, "%~dp0", prefix);
        }
        return null;
    }

    private static bool StartsWithWord(string line, string word)
        => line.StartsWith(word, StringComparison.OrdinalIgnoreCase)
            && (line.Length == word.Length || line[word.Length] is ' ' or '\t');

    /// <summary>只提取 exec 后的简单命令名，不解释 Shell 语法或执行脚本。</summary>
    internal static string? ParseShebangForward(string text)
    {
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.StartsWith("exec ", StringComparison.Ordinal) || line.StartsWith("exec\t", StringComparison.Ordinal))
            {
                string? token = FirstToken(line[5..].TrimStart(), allowSingleQuote: true);
                return token is null || token.StartsWith('-') ? null : token;
            }
        }
        return null;
    }

    /// <summary>只认完整引号词或无空白的简单词，拼接引号时不报告部分路径。</summary>
    private static string? FirstToken(string line, bool allowSingleQuote = false)
    {
        if (line.Length == 0)
        {
            return null;
        }
        if (line[0] == '"' || (allowSingleQuote && line[0] == '\''))
        {
            int close = line.IndexOf(line[0], 1);
            return close > 1 && (close == line.Length - 1 || line[close + 1] is ' ' or '\t')
                ? line[1..close] : null;
        }
        int space = line.IndexOfAny([' ', '\t']);
        string token = space < 0 ? line : line[..space];
        return token.Length == 0 || token.Contains('"') || (allowSingleQuote && token.Contains('\''))
            ? null : token;
    }

    /// <summary>可执行魔数判定：Windows 为 PE 的 MZ；Unix 为 ELF 与 Mach-O（含 fat binary）。</summary>
    private static bool IsBinaryMagic(byte[] head, bool isWindows)
    {
        if (isWindows)
        {
            return head.Length >= 2 && head[0] == (byte)'M' && head[1] == (byte)'Z';
        }
        if (head.Length >= 4)
        {
            if (head[0] == 0x7F && head[1] == (byte)'E' && head[2] == (byte)'L' && head[3] == (byte)'F')
            {
                return true;
            }
            uint magic = (uint)(head[0] << 24 | head[1] << 16 | head[2] << 8 | head[3]);
            // Mach-O：feedface/feedfacf 及其反序，cafebabe 为 universal binary
            return magic is 0xFEEDFACE or 0xFEEDFACF or 0xCEFAEDFE or 0xCFFAEDFE or 0xCAFEBABE;
        }
        return false;
    }

    /// <summary>读取文件头并解码为文本（UTF-8 宽容解码，shim 声明与脚本转发行均为 ASCII 兼容内容）。</summary>
    private static string HeadText(IFileInspector fs, string path) => DecodeText(fs.ReadHead(path, HeadBytes));

    private static string DecodeText(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    /// <summary>大小写不敏感的子串替换（%~dp0 在批处理中大小写均合法）。</summary>
    private static string ReplaceIgnoreCase(string text, string oldValue, string newValue)
        => text.Replace(oldValue, newValue, StringComparison.OrdinalIgnoreCase);
}
