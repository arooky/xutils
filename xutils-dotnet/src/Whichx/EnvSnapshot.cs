using System.Text.Json;
using System.Text.Json.Serialization;

namespace Whichx;

/// <summary>
/// --env 快照文件模型（设计文档 §2.3）：{ "path": "&lt;PATH 原文&gt;", "pathext": "&lt;可省略&gt;" }。
/// 属性名经 snake_case 策略映射为小写键；读取大小写不敏感（宽容 PowerShell 导出时的大小写差异）。
/// </summary>
public sealed record EnvSnapshotDto(string? Path, string? Pathext);

/// <summary>快照解析专用源生成上下文（AOT 下禁用反射式序列化，conventions §9.1）。</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(EnvSnapshotDto))]
internal sealed partial class EnvSnapshotJsonContext : JsonSerializerContext;

/// <summary>
/// --env 环境快照读取（设计文档 §2.3）：只读的"在那个环境下会解析到什么"查询。
/// 文件不存在 → env_file_not_found（退出码 4）；非 JSON 或缺 path 字段 → invalid_env_file（退出码 3）。
/// </summary>
internal static class EnvSnapshot
{
    /// <summary>读取并校验快照文件（I/O 边界；解析逻辑在纯函数 Parse 中）。</summary>
    internal static EnvSnapshotDto Load(string file)
    {
        if (!File.Exists(file))
        {
            throw WhichxException.EnvFileNotFound(file);
        }
        string text;
        try
        {
            text = File.ReadAllText(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 文件存在但不可读：按格式非法处理（退出码 5 预留未启用，设计文档 §3）
            throw WhichxException.InvalidEnvFile($"cannot read env snapshot file '{file}': {e.Message}");
        }
        return Parse(text, file);
    }

    /// <summary>纯函数解析（供单测）：非 JSON / 非对象 / 缺 path 字段 → invalid_env_file。</summary>
    internal static EnvSnapshotDto Parse(string text, string file)
    {
        EnvSnapshotDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize(text, EnvSnapshotJsonContext.Default.EnvSnapshotDto);
        }
        catch (JsonException)
        {
            throw WhichxException.InvalidEnvFile($"env snapshot file is not valid JSON: '{file}'");
        }
        if (dto?.Path is null)
        {
            throw WhichxException.InvalidEnvFile($"env snapshot file missing 'path' field: '{file}'");
        }
        return dto;
    }
}
