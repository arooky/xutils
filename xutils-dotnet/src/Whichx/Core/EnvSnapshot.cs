using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Whichx;

/// <summary>
/// --env 快照文件模型（设计文档 §2.3）：{ "path": "&lt;PATH 原文&gt;", "pathext": "&lt;可省略&gt;" }。
/// 属性名经 snake_case 策略映射为小写键；读取大小写不敏感（宽容 PowerShell 导出时的大小写差异）。
/// </summary>
public sealed record EnvSnapshotDto(string? Path, string? Pathext);

// 快照解析专用源生成上下文 EnvSnapshotJsonContext 位于 Output/JsonOut.cs（序列化工件归 Output 层）。

/// <summary>
/// --env 环境快照读取（设计文档 §2.3）：只读的"在那个环境下会解析到什么"查询。
/// 文件不存在、路径是目录、空路径或平台非法路径 → env_file_not_found（退出码 4）。
/// 非普通文件、超过 8 MiB、非 JSON、缺 path，或 BOM 选定编码下的畸形/截断字节 → invalid_env_file（退出码 3）。
/// 按 BOM 识别与 File.ReadAllText 相同的兼容编码，但使用严格解码器，不把非法字节替换成 U+FFFD。
/// 无 BOM 视为 UTF-8。带 BOM 的 UTF-16（含 Windows PowerShell ConvertTo-Json 重定向）与 UTF-32 仍可读。
/// </summary>
internal static partial class EnvSnapshot
{
    internal const int MaxBytes = 8 * 1024 * 1024;

    // 严格解码器。不要改回 StreamReader：它按 BOM 换上的是带替换回退的静态 Encoding，非法字节会变成 U+FFFD。
    private static readonly UTF8Encoding Utf8Strict =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly UnicodeEncoding Utf16LeStrict =
        new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);

    private static readonly UnicodeEncoding Utf16BeStrict =
        new(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);

    private static readonly UTF32Encoding Utf32LeStrict =
        new(bigEndian: false, byteOrderMark: false, throwOnInvalidCharacters: true);

    private static readonly UTF32Encoding Utf32BeStrict =
        new(bigEndian: true, byteOrderMark: false, throwOnInvalidCharacters: true);

    /// <summary>
    /// 读取并校验快照文件（I/O 边界；解析逻辑在纯函数 Parse 中）。
    /// 空路径与平台非法路径在此收成 env_file_not_found，不把探测异常泄漏到进程外。
    /// </summary>
    internal static EnvSnapshotDto Load(string file)
    {
        ReadOnlyMemory<byte> bytes;
        try
        {
            using var input = RegularFileProbe.OpenSnapshot(file);
            bytes = ReadBytes(input, file);
        }
        catch (WhichxException)
        {
            throw;
        }
        catch (Exception e) when (IsAbsentEnvPath(e))
        {
            // v0.6.3 之前 File.Exists 对空路径和平台非法路径返回 false，对外是退出码 4。
            // 类型探测会抛 ArgumentException / PathTooLongException，在边界收回，避免退出码 1 且 stdout 为空。
            throw WhichxException.EnvFileNotFound(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 文件存在但不可读：按格式非法处理（退出码 5 预留未启用，设计文档 §3）
            throw WhichxException.InvalidEnvFile($"cannot read env snapshot file '{file}': {e.Message}");
        }

        string text;
        try
        {
            text = Decode(bytes.Span);
        }
        catch (DecoderFallbackException)
        {
            // 诊断不含正文，避免把坏字节或替换字符写出去。
            throw WhichxException.InvalidEnvFile($"env snapshot file has invalid encoding: '{file}'");
        }

        return Parse(text, file);
    }

    // 按实际读取的字节数判断是否超限。大小可能在打开后变化，不能按声明长度分配或提前当成 EOF。
    internal static ReadOnlyMemory<byte> ReadBytes(Stream input, string file)
    {
        var buffer = new ArrayBufferWriter<byte>(4096);
        while (buffer.WrittenCount < MaxBytes)
        {
            Span<byte> free = buffer.GetSpan(1);
            int read = input.Read(free[..Math.Min(free.Length, MaxBytes - buffer.WrittenCount)]);
            if (read == 0) return buffer.WrittenMemory;
            buffer.Advance(read);
        }
        if (input.ReadByte() != -1)
            throw WhichxException.InvalidEnvFile($"env snapshot exceeds 8 MiB: '{file}'");
        return buffer.WrittenMemory;
    }

    /// <summary>
    /// 不存在，或路径本身被平台拒绝。后者包括空字符串、NUL、Win32 非法名、
    /// Unix EINVAL/ENAMETOOLONG，以及运行时路径长度上限。不可读文件不走这里。
    /// </summary>
    private static bool IsAbsentEnvPath(Exception exception)
        => exception is FileNotFoundException
            or DirectoryNotFoundException
            or ArgumentException
            or PathTooLongException;

    /// <summary>
    /// 按 BOM 选择编码并严格解码。BOM 不进入正文。
    /// 探测顺序与 StreamReader 一致：UTF-16 BE、UTF-32 LE / UTF-16 LE、UTF-8、UTF-32 BE，其余为 UTF-8。
    /// </summary>
    internal static string Decode(ReadOnlySpan<byte> bytes)
    {
        Encoding encoding;
        int bomLength;
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            encoding = Utf16BeStrict;
            bomLength = 2;
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            // FF FE 00 00 是 UTF-32 LE，必须先于 UTF-16 LE 判定（与 StreamReader 相同）。
            if (bytes.Length >= 4 && bytes[2] == 0x00 && bytes[3] == 0x00)
            {
                encoding = Utf32LeStrict;
                bomLength = 4;
            }
            else
            {
                encoding = Utf16LeStrict;
                bomLength = 2;
            }
        }
        else if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            encoding = Utf8Strict;
            bomLength = 3;
        }
        else if (bytes.Length >= 4
            && bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)
        {
            encoding = Utf32BeStrict;
            bomLength = 4;
        }
        else
        {
            encoding = Utf8Strict;
            bomLength = 0;
        }

        return encoding.GetString(bytes[bomLength..]);
    }

    /// <summary>非 JSON、非对象、缺 path 或重复已识别字段 → invalid_env_file。</summary>
    internal static EnvSnapshotDto Parse(string text, string file)
    {
        EnvSnapshotDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize(text, EnvSnapshotJsonContext.Default.EnvSnapshotDto);
        }
        catch (JsonException error) when (string.Equals(error.Path, "$.path", StringComparison.OrdinalIgnoreCase))
        {
            // 不回显输入正文，也不拼接目录数组。原始分隔符、空项等信息可能已经丢失。
            throw WhichxException.InvalidEnvFile(
                "--env 的 path 只能出现一次。请提供 PATH 原始字符串，不能直接使用 driftx 快照的目录数组。");
        }
        catch (JsonException error) when (string.Equals(error.Path, "$.pathext", StringComparison.OrdinalIgnoreCase))
        {
            throw WhichxException.InvalidEnvFile(
                "--env 的 pathext 最多出现一次。请提供 PATHEXT 原始字符串，或省略该字段。");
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
