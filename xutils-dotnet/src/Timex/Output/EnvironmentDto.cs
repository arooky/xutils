namespace Timex;

/// <summary>
/// 环境快照 DTO（JSON schema：os_name, os_version, os_arch, processor_count, total_memory_bytes, cwd）。
/// 纯数据载体，不含任何采集副作用；采集逻辑见 Cli/EnvironmentProbe。
/// </summary>
internal sealed record EnvironmentDto(
    string OsName, string OsVersion, string OsArch,
    int ProcessorCount, long TotalMemoryBytes, string Cwd);
