using System.Runtime.InteropServices;
using System.Text;

namespace Whichx;

/// <summary>
/// 文件探测接口：由调用方注入，核心不直接触碰静态文件系统 API（设计文档 §9），
/// 从而可在任意平台单测全部平台规则（含 Unix 执行权限位在 Windows 上的模拟）。
/// </summary>
internal interface IExecutableProbe
{
    /// <summary>返回可用于后续文件访问的目录。不可用时返回 null，跳过并保留 PATH 序号。</summary>
    string? ResolveDirectory(string directory);

    /// <summary>完整路径是否为可执行候选（Windows：常规文件存在；Unix：调用用户可执行的常规文件）。</summary>
    bool IsExecutableFile(string fullPath);
}

/// <summary>
/// 命令解析纯函数核心（设计文档 §2.2 / §5）：
/// 命令名 + PATH 条目列表 + PATHEXT 列表全部由调用方注入，核心内不读环境变量。
/// </summary>
internal static class CommandResolver
{
    /// <summary>PATHEXT 未设置时的 Windows 默认序（设计文档 §5）。</summary>
    internal const string DefaultPathExt = ".COM;.EXE;.BAT;.CMD;.VBS;.VBE;.JS;.JSE;.WSF;.WSH;.MSC";

    /// <summary>
    /// 拆分 PATH 原文为目录项列表：空项跳过（不占序号）；
    /// Windows 按 PATH 语义处理双引号（引号内的 ; 不作分隔符，引号本身剥离），设计文档 §5。
    /// </summary>
    internal static IReadOnlyList<string> SplitPathEntries(string? rawPath, bool isWindows)
    {
        if (string.IsNullOrEmpty(rawPath))
        {
            return [];
        }
        List<string> entries = [];
        if (isWindows)
        {
            var current = new StringBuilder();
            bool inQuotes = false;
            foreach (char c in rawPath)
            {
                if (c == '"')
                {
                    inQuotes = !inQuotes;
                }
                else if (c == ';' && !inQuotes)
                {
                    AddIfNotEmpty(entries, current);
                }
                else
                {
                    current.Append(c);
                }
            }
            AddIfNotEmpty(entries, current);
        }
        else
        {
            foreach (string part in rawPath.Split(':'))
            {
                if (part.Length > 0)
                {
                    entries.Add(part);
                }
            }
        }
        return entries;
    }

    /// <summary>拆分 PATHEXT 原文（保持声明序与声明大小写）；未设置时回退 Windows 默认序（设计文档 §5）。</summary>
    internal static IReadOnlyList<string> ParsePathExt(string? rawPathExt)
    {
        string raw = string.IsNullOrEmpty(rawPathExt) ? DefaultPathExt : rawPathExt;
        List<string> extensions = [];
        foreach (string part in raw.Split(';'))
        {
            string ext = part.Trim();
            if (ext.Length > 0)
            {
                extensions.Add(ext.StartsWith('.') ? ext : "." + ext);
            }
        }
        return extensions;
    }

    /// <summary>
    /// 校验命令名（设计文档 §2.2）：含路径分隔符（/ 或 \）、盘符或平台非法文件名字符，
    /// 或为空串 → invalid_command_name（退出码 3）。whichx 只做 PATH 搜索，不解析路径式调用。
    /// </summary>
    internal static void ValidateCommandName(string name, bool isWindows)
    {
        if (string.IsNullOrEmpty(name))
        {
            throw WhichxException.InvalidCommandName("command name is empty");
        }
        if (name.Contains('/') || name.Contains('\\'))
        {
            throw WhichxException.InvalidCommandName(
                $"command name must not contain path separators: '{name}'");
        }
        if (isWindows)
        {
            if (name.Length >= 2 && name[1] == ':')
            {
                throw WhichxException.InvalidCommandName(
                    $"command name must not contain a drive specifier: '{name}'");
            }
            if (name.IndexOfAny([':', '<', '>', '"', '|', '?', '*']) >= 0 || name.Any(char.IsControl))
            {
                throw WhichxException.InvalidCommandName(
                    $"command name contains invalid characters: '{name}'");
            }
        }
        else if (name.Contains('\0'))
        {
            throw WhichxException.InvalidCommandName(
                $"command name contains invalid characters: '{name}'");
        }
    }

    /// <summary>
    /// 对命令名执行与操作系统一致的 PATH 搜索（设计文档 §2.2 / §5）：
    /// 候选次序 = PATH 目录序优先，同目录内 Windows 按 PATHEXT 声明序；
    /// 无效/不存在目录静默跳过（但保留 PATH 序号）；重复目录导致的重复命中原样保留。
    /// 由当前目录和注入的探针确定可用目录，再拼接文件名。所有附加信息共用这条命中路径。
    /// </summary>
    internal static ResolveResult Resolve(
        string name,
        IReadOnlyList<string> pathEntries,
        IReadOnlyList<string> pathExtensions,
        bool isWindows,
        IExecutableProbe probe,
        string cwd)
    {
        ValidateCommandName(name, isWindows);
        List<ResolveCandidate> candidates = [];
        for (int i = 0; i < pathEntries.Count; i++)
        {
            string? directory = probe.ResolveDirectory(AbsolutizeDirectory(cwd, pathEntries[i], isWindows));
            if (directory is null)
            {
                continue;
            }
            foreach (string fileName in CandidateFileNames(name, pathExtensions, isWindows))
            {
                string fullPath = JoinLexical(directory, fileName, isWindows);
                if (probe.IsExecutableFile(fullPath))
                {
                    candidates.Add(new ResolveCandidate(fullPath, directory, i + 1));
                }
            }
        }
        return new ResolveResult(name, candidates.Count > 0 ? candidates[0].Path : null, [.. candidates]);
    }

    /// <summary>
    /// 同目录内的候选文件名序列（设计文档 §5 命令名匹配规则）：
    /// Windows ① 不含 . → 逐 PATHEXT 扩展尝试（不命中无扩展名同名文件）；
    /// ② 已含 PATHEXT 内扩展名（大小写不敏感）→ 仅精确匹配；
    /// ③ 含 . 但尾段不在 PATHEXT → 先精确匹配、再按 PATHEXT 序追加。
    /// Unix：仅精确名匹配（无 PATHEXT 概念）。
    /// </summary>
    internal static IEnumerable<string> CandidateFileNames(
        string name, IReadOnlyList<string> pathExtensions, bool isWindows)
    {
        if (!isWindows)
        {
            yield return name;
            yield break;
        }
        int dot = name.LastIndexOf('.');
        if (dot < 0)
        {
            foreach (string ext in pathExtensions)
            {
                yield return name + ext;
            }
            yield break;
        }
        string tail = name[dot..];
        if (pathExtensions.Any(e => string.Equals(e, tail, StringComparison.OrdinalIgnoreCase)))
        {
            yield return name;
            yield break;
        }
        yield return name;
        foreach (string ext in pathExtensions)
        {
            yield return name + ext;
        }
    }

    /// <summary>
    /// 相对目录锚定在捕获的 cwd。Unix 的 .. 必须交给系统按实际目录顺序处理，
    /// 例如 link 指向 real/child 时，link/.. 指向 real，不能直接折叠为当前目录。
    /// </summary>
    internal static string AbsolutizeDirectory(string cwd, string directory, bool isWindows)
    {
        if (!PathDiagnostics.IsRelativeEntry(directory, isWindows) || string.IsNullOrEmpty(cwd))
        {
            return directory;
        }
        if (!isWindows && directory.Contains("..", StringComparison.Ordinal))
        {
            string absolute = JoinLexical(cwd, directory, false);
            if (LastUnixParent(absolute) >= 0) return absolute;
        }
        return LexicalAbsolute(cwd, directory, isWindows);
    }

    internal static int LastUnixParent(string absolute) =>
        absolute.EndsWith("/..", StringComparison.Ordinal)
            ? absolute.Length - 3
            : absolute.LastIndexOf("/../", StringComparison.Ordinal);

    /// <summary>把相对路径接到 cwd 上。cwd 与 relative 都由调用方传入，本方法不读环境。</summary>
    internal static string LexicalAbsolute(string cwd, string relative, bool isWindows)
    {
        (string prefix, List<string> parts) = SplitBase(cwd, isWindows);
        string body = relative;
        if (isWindows && body.Length >= 2 && char.IsAsciiLetter(body[0]) && body[1] == ':')
        {
            // 盘符相对（C:foo）：同盘沿用 cwd，异盘没有另一盘的 cwd，落到该盘根
            bool sameDrive = prefix.Length >= 2 && prefix[1] == ':'
                && char.ToUpperInvariant(prefix[0]) == char.ToUpperInvariant(body[0]);
            if (!sameDrive)
            {
                prefix = body[..2];
                parts.Clear();
            }
            body = body[2..];
        }
        else if (body.Length > 0 && (body[0] == '/' || (isWindows && body[0] == '\\')))
        {
            parts.Clear();
            body = isWindows ? body.TrimStart('\\', '/') : body.TrimStart('/');
        }

        foreach (string segment in body.Split(Separators(isWindows)))
        {
            if (segment.Length == 0 || segment == ".")
            {
                continue;
            }
            if (segment == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }
                continue;
            }
            parts.Add(segment);
        }
        return JoinBase(prefix, parts, isWindows);
    }

    private static (string Prefix, List<string> Parts) SplitBase(string cwd, bool isWindows)
    {
        var parts = new List<string>();
        if (isWindows && cwd.Length >= 2 && char.IsAsciiLetter(cwd[0]) && cwd[1] == ':')
        {
            AddSegments(parts, cwd[2..], isWindows: true);
            return (cwd[..2], parts);
        }
        if (isWindows && cwd.Length >= 2 && cwd[0] is '\\' or '/' && cwd[1] is '\\' or '/')
        {
            string[] segs = cwd.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length >= 2)
            {
                for (int i = 2; i < segs.Length; i++)
                {
                    parts.Add(segs[i]);
                }
                return (@"\\" + segs[0] + @"\" + segs[1], parts);
            }
        }
        if (!isWindows)
        {
            AddSegments(parts, cwd.TrimStart('/'), isWindows: false);
            return ("/", parts);
        }
        AddSegments(parts, cwd, isWindows: true);
        return ("", parts);
    }

    /// <summary>Windows 认 <c>\</c> 与 <c>/</c>；Unix 只认 <c>/</c>，反斜杠是文件名字符。</summary>
    private static char[] Separators(bool isWindows) => isWindows ? ['\\', '/'] : ['/'];

    private static void AddSegments(List<string> parts, string path, bool isWindows)
    {
        foreach (string segment in path.Split(Separators(isWindows), StringSplitOptions.RemoveEmptyEntries))
        {
            parts.Add(segment);
        }
    }

    private static string JoinBase(string prefix, List<string> parts, bool isWindows)
    {
        char sep = isWindows ? '\\' : '/';
        if (prefix == "/")
        {
            return parts.Count == 0 ? "/" : "/" + string.Join('/', parts);
        }
        if (prefix.Length == 2 && prefix[1] == ':')
        {
            return parts.Count == 0 ? prefix + "\\" : prefix + "\\" + string.Join('\\', parts);
        }
        if (prefix.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return parts.Count == 0 ? prefix : prefix + "\\" + string.Join('\\', parts);
        }
        if (prefix.Length == 0)
        {
            return string.Join(sep, parts);
        }
        return parts.Count == 0 ? prefix : prefix.TrimEnd(sep) + sep + string.Join(sep, parts);
    }

    /// <summary>
    /// 词法拼接目录与文件名：目录已带本平台尾分隔符时不重复追加；不做风格转换（设计文档 §5）。
    /// Unix 只把 <c>/</c> 当尾分隔符，尾反斜杠属于目录名。
    /// </summary>
    internal static string JoinLexical(string directory, string fileName, bool isWindows)
    {
        char separator = isWindows ? '\\' : '/';
        bool trailing = directory.Length > 0
            && (directory[^1] == '/' || (isWindows && directory[^1] == '\\'));
        return trailing ? directory + fileName : directory + separator + fileName;
    }

    private static void AddIfNotEmpty(List<string> entries, StringBuilder current)
    {
        if (current.Length > 0)
        {
            entries.Add(current.ToString());
        }
        current.Clear();
    }
}

/// <summary>
/// 真实文件系统探测：探测失败（如无权限）按不存在处理（设计文档 §2.2，v0.1 不报退出码 5）。
/// </summary>
internal sealed partial class SystemExecutableProbe : IExecutableProbe
{
    private const int XOk = 1;

    [LibraryImport("libc", EntryPoint = "access", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Access(string path, int mode);

    [LibraryImport("libc", EntryPoint = "realpath", StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr RealPath(string path, IntPtr resolved);

    [LibraryImport("libc", EntryPoint = "free")]
    private static partial void FreePath(IntPtr path);

    public string? ResolveDirectory(string directory)
    {
        int start = OperatingSystem.IsWindows() ? -1 : CommandResolver.LastUnixParent(directory);
        if (start >= 0)
        {
            // .NET 文件 API 会先折叠 ..。先验证原路径的可达性，再只解析截至最后一个 .. 的
            // 前缀。其余目录保留原名，末段文件链接也仍可供 --trace 检查。
            if (directory.Contains('\0') || Access(directory, 0) != 0) return null;
            string? resolved = ResolveParentPrefix(directory, start + 3);
            if (resolved is null) return null;
            directory = resolved;
        }
        return Directory.Exists(directory) ? directory : null;
    }

    private static readonly UTF8Encoding StrictPath = new(false, true);

    private static unsafe string? ResolveParentPrefix(string path, int end)
    {
        IntPtr pointer = RealPath(path[..end], IntPtr.Zero);
        if (pointer == IntPtr.Zero) return null;
        try
        {
            string parent = StrictPath.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)pointer));
            // 后缀没有 ..，可安全折叠多余的分隔符和点，保留链接目录及文件名。
            return end == path.Length ? parent : CommandResolver.LexicalAbsolute(
                parent, path[end..].TrimStart('/'), isWindows: false);
        }
        catch (DecoderFallbackException)
        {
            // 不用替换字符拼出可能指向另一个文件的路径。
            return null;
        }
        finally { FreePath(pointer); }
    }

    public bool IsExecutableFile(string fullPath)
    {
        if (!File.Exists(fullPath))
        {
            return false;
        }
        if (OperatingSystem.IsWindows())
        {
            return true;
        }
        try
        {
            // Unix：先跟随链接确认普通文件，避免把有 x 位的 FIFO 等交给 trace/hash 阻塞读取。
            // 由系统按调用者身份判断权限，避免其他用户的执行位造成误命中。
            return RegularFileProbe.IsRegularFile(fullPath) && Access(fullPath, XOk) == 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
