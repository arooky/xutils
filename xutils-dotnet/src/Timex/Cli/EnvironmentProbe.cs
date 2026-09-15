using System.Runtime.InteropServices;

namespace Timex;

/// <summary>
/// 进程环境快照采集（设计文档 §4.2：每次调用捕获一次，不逐轮重读）。
/// 含环境读取副作用（Environment/RuntimeInformation/GC），故归 Cli 层而非 Core/（Core 仅纯函数）。
/// 对齐 Whichx/Cli/ToolEnvironment.cs 的分层裁决。
/// </summary>
internal static class EnvironmentProbe
{
    /// <summary>
    /// 尽力捕获环境快照（供 JSON 轨 result.environment 输出）；任何异常降级为 null，绝不影响计时主流程
    /// （如 Environment.CurrentDirectory 在工作目录已被删除时抛 DirectoryNotFoundException，
    /// 若不兜底会让已成功的计时以非契约退出码崩溃）。
    /// </summary>
    internal static EnvironmentDto? TryCapture()
    {
        try
        {
            return new EnvironmentDto(
                OsName: RuntimeInformation.OSDescription,
                OsVersion: Environment.OSVersion.Version.ToString(),
                OsArch: RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(),
                ProcessorCount: Environment.ProcessorCount,
                // GC 可见总可用内存（近似物理内存，受 cgroup/Job Object 影响；信息性字段，非精确物理内存）
                TotalMemoryBytes: GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
                Cwd: Environment.CurrentDirectory);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }
}
