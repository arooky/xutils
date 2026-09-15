namespace Whichx;

/// <summary>
/// 进程环境快照（设计文档 §9：进程启动时读取一次，不逐查询重读）；
/// 核心纯函数所需的 PATH 条目、PATHEXT 列表与文件探测接口由此统一注入。
/// 含环境读取副作用（Environment/OperatingSystem），故归 Cli 层而非 Core/（Core 仅纯函数）。
/// </summary>
internal sealed record ToolEnvironment(
    bool IsWindows,
    bool PathIsSet,
    IReadOnlyList<string> PathEntries,
    IReadOnlyList<string> ResolvedPathEntries,
    IReadOnlyList<string> PathExtensions,
    IExecutableProbe Probe,
    IFileInspector Inspector,
    string Cwd,
    bool FromSnapshot)
{
    /// <summary>
    /// 命令树装配专用桩环境：不读进程 PATH/PATHEXT，供 Program.BuildRootCommand() 无参重载（命令面守护测试）使用。
    /// 守护测试只遍历命令树结构、不 invoke action，故各字段取最小有效值即可；
    /// 两个探针沿用真实实现的无状态实例（构造无副作用），平台判定按当前操作系统以免语义自相矛盾。
    /// </summary>
    internal static ToolEnvironment Stub { get; } = new(
        OperatingSystem.IsWindows(),
        PathIsSet: false,
        PathEntries: [],
        ResolvedPathEntries: [],
        PathExtensions: [],
        new SystemExecutableProbe(),
        new SystemFileInspector(),
        Cwd: "",
        FromSnapshot: false);

    /// <summary>
    /// 读取当前进程环境：PATH 拆分、PATHEXT 按实际声明序（Unix 忽略，设计文档 §5）。
    /// Windows 目录项含环境变量占位符（如 %SystemRoot%\System32）时在此展开一次（设计文档 §2.2）：
    /// PathEntries 保留原样（path 诊断的显示与重复判定），ResolvedPathEntries 为展开后条目（探测用）；
    /// 展开发生在捕获阶段，核心纯函数仍不读环境变量；未定义的变量保持字面原样。
    /// </summary>
    internal static ToolEnvironment Capture()
    {
        bool isWindows = OperatingSystem.IsWindows();
        string? rawPath = Environment.GetEnvironmentVariable("PATH");
        IReadOnlyList<string> entries = CommandResolver.SplitPathEntries(rawPath, isWindows);
        return new ToolEnvironment(
            isWindows,
            PathIsSet: !string.IsNullOrEmpty(rawPath),
            entries,
            ResolvedPathEntries: isWindows
                ? [.. entries.Select(Environment.ExpandEnvironmentVariables)]
                : entries,
            isWindows
                ? CommandResolver.ParsePathExt(Environment.GetEnvironmentVariable("PATHEXT"))
                : [],
            new SystemExecutableProbe(),
            new SystemFileInspector(),
            Cwd: Environment.CurrentDirectory,
            FromSnapshot: false);
    }

    /// <summary>
    /// --env：以快照的 path / pathext 构造替换环境（设计文档 §2.3）。
    /// pathext 省略时沿用当前进程值；占位符展开仍按当前进程环境（快照仅含 path/pathext 两字段，
    /// 其余变量无从替换，取当前环境为最佳近似）；探针与平台规则不变。
    /// </summary>
    internal ToolEnvironment WithSnapshot(EnvSnapshotDto snapshot)
    {
        IReadOnlyList<string> entries = CommandResolver.SplitPathEntries(snapshot.Path, IsWindows);
        return this with
        {
            PathIsSet = !string.IsNullOrEmpty(snapshot.Path),
            PathEntries = entries,
            ResolvedPathEntries = IsWindows
                ? [.. entries.Select(Environment.ExpandEnvironmentVariables)]
                : entries,
            PathExtensions = snapshot.Pathext is null || !IsWindows
                ? PathExtensions
                : CommandResolver.ParsePathExt(snapshot.Pathext),
            FromSnapshot = true,
        };
    }
}
