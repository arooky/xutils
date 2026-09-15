namespace Whichx;

/// <summary>
/// resolve --why 的纯函数核心（设计文档 §2.8）：遮蔽分类与查找范围声明。
/// 只消费已有候选的 path / directory / path_index，零 I/O、不读环境。
/// </summary>
internal static class ShadowClassifier
{
    internal const string KindLaterPathDirectory = "later_path_directory";
    internal const string KindLaterPathext = "later_pathext";
    internal const string KindDuplicatePathEntry = "duplicate_path_entry";

    internal const string ScopeProcessPath = "process_path";
    internal const string ScopeEnvSnapshot = "env_snapshot";

    /// <summary>
    /// 非首项相对 Selected 的遮蔽原因（§2.8.3 优先级：词法同路径 → 同目录 PATHEXT → 更后 PATH 目录）。
    /// </summary>
    internal static ShadowDto Classify(ResolveCandidate selected, ResolveCandidate other, bool isWindows)
    {
        StringComparison pathCmp = isWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(selected.Path, other.Path, pathCmp))
        {
            return new ShadowDto(KindDuplicatePathEntry, By: 1);
        }
        if (PathDiagnostics.NormalizeForComparison(selected.Directory, isWindows)
            == PathDiagnostics.NormalizeForComparison(other.Directory, isWindows))
        {
            return new ShadowDto(KindLaterPathext, By: 1);
        }
        return new ShadowDto(KindLaterPathDirectory, By: 1);
    }

    /// <summary>命中时的选中原因；未命中返回 null（§2.8.4）。</summary>
    internal static SelectionDto? SelectionOf(ResolveCandidate[] candidates, bool isWindows)
    {
        if (candidates.Length == 0)
        {
            return null;
        }
        string ext = Path.GetExtension(candidates[0].Path);
        return new SelectionDto(
            candidates[0].PathIndex,
            isWindows && ext.Length > 0 ? ext : null);
    }

    /// <summary>查找范围：本进程 PATH 或 --env 快照；skipped 为故意未搜索的域（§2.8.4）。</summary>
    internal static LookupDto Lookup(bool fromSnapshot, bool isWindows)
    {
        string[] skipped = isWindows
            ? ["cwd", "app_paths", "shell_aliases", "shell_functions", "shell_builtins", "shell_hash", "empty_path_entries"]
            : ["cwd", "shell_aliases", "shell_functions", "shell_builtins", "shell_hash", "empty_path_entries"];
        return new LookupDto(fromSnapshot ? ScopeEnvSnapshot : ScopeProcessPath, skipped);
    }

    internal static string HumanKind(string kind) => kind switch
    {
        KindDuplicatePathEntry => "duplicate PATH entry",
        KindLaterPathext => "same directory, later PATHEXT",
        KindLaterPathDirectory => "later PATH directory",
        _ => kind,
    };

    internal static string HumanSelection(SelectionDto selection)
        => selection.Extension is string ext
            ? $"PATH[{selection.PathIndex:00}], PATHEXT {ext}"
            : $"PATH[{selection.PathIndex:00}]";

    internal static string HumanScope(string scope) => scope switch
    {
        ScopeEnvSnapshot => "env snapshot PATH",
        _ => "this-process PATH",
    };

    internal static string HumanSkipped(IReadOnlyList<string> skipped)
        => string.Join(", ", skipped.Select(TokenToHuman));

    private static string TokenToHuman(string token) => token switch
    {
        "cwd" => "cwd",
        "app_paths" => "App Paths",
        "shell_aliases" => "aliases",
        "shell_functions" => "functions",
        "shell_builtins" => "builtins",
        "shell_hash" => "shell hash",
        "empty_path_entries" => "empty PATH entries",
        _ => token,
    };
}
