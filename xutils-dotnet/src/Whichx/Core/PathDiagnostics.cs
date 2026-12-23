namespace Whichx;

/// <summary>
/// PATH 诊断纯函数核心（设计文档 §2.2 path）：缺失目录与重复目录检查。
/// PATH 条目列表与文件探测接口由调用方注入，核心内不读环境变量。
/// </summary>
internal static class PathDiagnostics
{
    /// <summary>
    /// 对 PATH 目录项做健康检查：存在性探测 + 纯词法重复判定。
    /// duplicate_of 指向首次出现项的序号（1-based）；两个计数恒为全量统计。
    /// </summary>
    internal static PathReportResult Analyze(
        IReadOnlyList<string> entries, bool isWindows, IExecutableProbe probe)
        => Analyze(entries, entries, isWindows, probe);

    /// <summary>
    /// 同上，但存在性探测改用 probeTargets（与 entries 逐项对应）：
    /// 显示与重复判定保持原样条目（纯词法，设计文档 §2.2），
    /// 存在性按展开环境变量占位符后的实际目录探测（与 resolve 同款展开）。
    /// </summary>
    internal static PathReportResult Analyze(
        IReadOnlyList<string> entries,
        IReadOnlyList<string> probeTargets,
        bool isWindows,
        IExecutableProbe probe,
        string cwd = "")
    {
        var report = new List<PathEntry>(entries.Count);
        var firstSeen = new Dictionary<string, int>(StringComparer.Ordinal);
        int missing = 0;
        int duplicates = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            string directory = entries[i];
            bool exists = DirectoryExists(probeTargets[i], cwd, isWindows, probe);
            if (!exists)
            {
                missing++;
            }
            string normalized = NormalizeForComparison(directory, isWindows);
            int? duplicateOf = null;
            if (firstSeen.TryGetValue(normalized, out int firstIndex))
            {
                duplicateOf = firstIndex;
                duplicates++;
            }
            else
            {
                firstSeen[normalized] = i + 1;
            }
            report.Add(new PathEntry(i + 1, directory, exists, duplicateOf));
        }
        return new PathReportResult(isWindows ? ";" : ":", [.. report], missing, duplicates);
    }

    /// <summary>
    /// 重复判定的纯词法规范化（设计文档 §2.2）：去尾部分隔符（整项皆为分隔符时保留一个，如根 "/"）；
    /// Windows 额外忽略大小写与 / \ 差异；不解析符号链接、不展开环境变量。
    /// 双引号已在 PATH 拆分阶段剥离（CommandResolver.SplitPathEntries）。
    /// </summary>
    internal static string NormalizeForComparison(string entry, bool isWindows)
    {
        string s = isWindows ? entry.Replace('/', '\\') : entry;
        char separator = isWindows ? '\\' : '/';
        string trimmed = s.TrimEnd(separator);
        if (trimmed.Length == 0)
        {
            trimmed = s[..1];
        }
        else if (isWindows && trimmed.Length == 2 && trimmed[1] == ':' && trimmed.Length < s.Length)
        {
            // 盘符特例：`C:`（盘符当前目录）与 `C:\`（盘根）语义不同，去尾归一化不得使其同值
            trimmed += '\\';
        }
        // 大小写折叠等价于 OrdinalIgnoreCase 比较（InvariantGlobalization 下无文化差异）
        return isWindows ? trimmed.ToUpperInvariant() : trimmed;
    }

    // Unix 搜索与诊断使用相同的工作目录和探针。Windows 的目录检查仍由系统处理盘符相对项。
    internal static bool DirectoryExists(string entry, string cwd, bool isWindows, IExecutableProbe probe)
    {
        string directory = isWindows ? entry : CommandResolver.AbsolutizeDirectory(cwd, entry, false);
        return probe.ResolveDirectory(directory) is not null;
    }

    /// <summary>
    /// 相对目录项判定（纯词法，设计文档 §2.2：相对项按当前工作目录解释，-v 时提示）：
    /// Unix 以 / 开头为绝对；Windows 仅 UNC（\\）与带盘符根（如 C:\、C:/）为绝对，
    /// 盘符相对（C:foo）与根相对（\foo）依赖当前状态，一律视为相对。
    /// </summary>
    internal static bool IsRelativeEntry(string entry, bool isWindows)
    {
        if (entry.Length == 0)
        {
            return true;
        }
        if (!isWindows)
        {
            return entry[0] != '/';
        }
        if (entry.Length >= 2 && (entry[0] is '\\' or '/') && (entry[1] is '\\' or '/'))
        {
            return false;   // UNC 路径
        }
        return !(entry.Length >= 3 && char.IsAsciiLetter(entry[0]) && entry[1] == ':' && (entry[2] is '\\' or '/'));
    }
}
