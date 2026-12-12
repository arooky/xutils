using System.Text.Json;
using System.Text.Json.Serialization;

namespace Runx;

/// <summary>
/// 落盘记录 envelope（设计文档 §2.5）。与终端 <c>--json</c> 同一模型，并带 <c>record_version</c>。
/// 只用于写出；读入走 <see cref="RunRecordFileDto"/>，以便区分缺字段与 JSON null。
/// </summary>
internal sealed record RunRecordDto(
    string Tool,
    string Version,
    string Command,
    int RecordVersion,
    [property: JsonPropertyName("stdout_sha256")] string StdoutSha256,
    [property: JsonPropertyName("stderr_sha256")] string StderrSha256,
    bool Ok,
    RunReport? Result,
    ErrorDto? Error);

/// <summary>读入 <c>run.json</c> 的信封。属性用 <see cref="JsonElement"/>，缺字段保持 Undefined。</summary>
internal sealed class RunRecordFileDto
{
    public JsonElement Tool { get; set; }
    public JsonElement Version { get; set; }
    public JsonElement Command { get; set; }
    public JsonElement RecordVersion { get; set; }
    [JsonPropertyName("stdout_sha256")] public JsonElement StdoutSha256 { get; set; }
    [JsonPropertyName("stderr_sha256")] public JsonElement StderrSha256 { get; set; }
    public JsonElement Ok { get; set; }
    public RunRecordResultDto? Result { get; set; }
    public required ErrorDto? Error { get; set; }
}

/// <summary>
/// 记录中的 result。env 与尾段只用于发现“不该出现的字段”，不得进入错误信息或 show 输出。
/// </summary>
internal sealed class RunRecordResultDto
{
    public JsonElement Command { get; set; }
    public JsonElement Argv { get; set; }
    public JsonElement ExitCode { get; set; }
    public JsonElement DurationMs { get; set; }
    public JsonElement StdoutBytes { get; set; }
    public JsonElement StderrBytes { get; set; }
    public JsonElement OutDir { get; set; }
    public JsonElement TimeoutMs { get; set; }
    public JsonElement TimedOut { get; set; }
    public JsonElement Cancelled { get; set; }
    public JsonElement DryRun { get; set; }
    public ExecutionDetails? Context { get; set; }
    public JsonElement Env { get; set; }
    public JsonElement TailBytes { get; set; }
    public JsonElement StdoutTail { get; set; }
    public JsonElement StderrTail { get; set; }
}

/// <summary>run.json 的格式版本与源生成解析（不读文件系统）。</summary>
internal static class RunRecord
{
    internal const int FormatVersion = 2;
    internal const string FileName = "run.json";
    internal const long MaxBytes = 1_048_576;

    private const string InvalidMessage = "run.json 不是合法的 runx 记录";
    private const string NotRunxMessage = "run.json 不是 runx 记录";
    private const string VersionMessage = "unsupported record version";
    private const string SecretFieldsMessage = "run.json 不得包含 env 或尾段";

    /// <summary>
    /// 把记录 JSON 还原成 <see cref="RunReport"/>。失败一律是 <c>invalid_record</c>，
    /// 异常文本不向外传播，避免把 argv 或其它秘密写进 stderr。
    /// </summary>
    internal static RunReport Parse(string json)
    {
        try { return ParseCore(json); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            throw RunxException.InvalidRecord(InvalidMessage);
        }
    }

    private static RunReport ParseCore(string json)
    {
        RunRecordFileDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize(json, RunxJsonContext.Default.RunRecordFileDto);
        }
        catch (JsonException)
        {
            throw RunxException.InvalidRecord(InvalidMessage);
        }

        if (dto is null)
        {
            throw RunxException.InvalidRecord(InvalidMessage);
        }

        if (!IsString(dto.Tool, JsonOut.ToolName) || !IsString(dto.Command, JsonOut.ToolName))
        {
            throw RunxException.InvalidRecord(NotRunxMessage);
        }

        if (dto.Version.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(dto.Version.GetString()))
        {
            throw RunxException.InvalidRecord(InvalidMessage);
        }

        if (dto.RecordVersion.ValueKind != JsonValueKind.Number || dto.RecordVersion.GetRawText() is not ("1" or "2"))
        {
            throw RunxException.InvalidRecord(VersionMessage);
        }

        CaptureDigests? digests = null;
        if (dto.RecordVersion.GetInt32() == FormatVersion)
            digests = new CaptureDigests(Digest(dto.StdoutSha256), Digest(dto.StderrSha256));
        else if (dto.StdoutSha256.ValueKind != JsonValueKind.Undefined || dto.StderrSha256.ValueKind != JsonValueKind.Undefined)
            throw RunxException.InvalidRecord(InvalidMessage);

        if (dto.Ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw RunxException.InvalidRecord(InvalidMessage);
        }

        if (dto.Result is not RunRecordResultDto result || result.Context is { IsValid: false })
        {
            throw RunxException.InvalidRecord(InvalidMessage);
        }

        if (IsPresent(result.Env) || IsPresent(result.TailBytes) || IsPresent(result.StdoutTail) || IsPresent(result.StderrTail))
        {
            throw RunxException.InvalidRecord(SecretFieldsMessage);
        }

        if (result.Command.ValueKind != JsonValueKind.String
            || result.Command.GetString() is not string command
            || !TryReadArgv(result.Argv, out string[] argv)
            || argv.Length == 0
            || result.OutDir.ValueKind != JsonValueKind.String
            || result.OutDir.GetString() is not string outDir)
        {
            throw RunxException.InvalidRecord(InvalidMessage);
        }

        if (!TryReadNullableInt(result.ExitCode, out int? exitCode)
            || !TryReadNullableDouble(result.DurationMs, out double? durationMs)
            || !TryReadCount(result.StdoutBytes, out long stdoutBytes)
            || !TryReadCount(result.StderrBytes, out long stderrBytes)
            || !TryReadNullableDouble(result.TimeoutMs, out double? timeoutMs)
            || !TryReadBool(result.TimedOut, out bool timedOut)
            || !TryReadBool(result.Cancelled, out bool cancelled)
            || !TryReadBool(result.DryRun, out bool dryRun)
            || dryRun || timedOut && cancelled
            || (timedOut || cancelled) != (exitCode is null)
            || timedOut && timeoutMs is null)
        {
            throw RunxException.InvalidRecord(InvalidMessage);
        }

        string? expected = timedOut ? "timeout" : cancelled ? "cancelled" : exitCode != 0 ? "nonzero_exit" : null;
        if (dto.Ok.GetBoolean() != (expected is null)
            || (expected is null ? dto.Error is not null : dto.Error?.Code != expected || dto.Error.Message is null))
            throw RunxException.InvalidRecord(InvalidMessage);

        return new RunReport(
            command,
            argv,
            exitCode,
            durationMs,
            stdoutBytes,
            stderrBytes,
            outDir,
            timeoutMs,
            timedOut,
            cancelled,
            DryRun: false) { Digests = digests, Context = result.Context };
    }

    private static bool IsString(JsonElement element, string expected)
        => element.ValueKind == JsonValueKind.String
           && string.Equals(element.GetString(), expected, StringComparison.Ordinal);

    private static string Digest(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.String || element.GetString() is not { Length: 64 } value
            || value.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
            throw RunxException.InvalidRecord("记录缺少有效的捕获摘要");
        return value;
    }

    private static bool IsPresent(JsonElement element)
        => element.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);

    private static bool TryReadArgv(JsonElement element, out string[] argv)
    {
        argv = [];
        if (element.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var items = new List<string>();
        foreach (JsonElement item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not string text)
            {
                return false;
            }

            items.Add(text);
        }

        argv = items.ToArray();
        return true;
    }

    private static bool TryReadNullableInt(JsonElement element, out int? value)
    {
        value = null;
        if (element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (!IsInteger(element) || !element.TryGetInt32(out int parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool TryReadCount(JsonElement element, out long value)
    {
        value = 0;
        if (!IsInteger(element) || element.GetRawText().StartsWith('-') || !element.TryGetInt64(out long parsed) || parsed < 0)
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool TryReadNullableDouble(JsonElement element, out double? value)
    {
        value = null;
        if (element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out double parsed) || !double.IsFinite(parsed) || parsed < 0)
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool TryReadBool(JsonElement element, out bool value)
    {
        value = false;
        if (element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return false;
        }

        value = element.GetBoolean();
        return true;
    }

    private static bool IsInteger(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Number)
        {
            return false;
        }

        string raw = element.GetRawText();
        if (raw.Length == 0)
        {
            return false;
        }

        int start = raw[0] == '-' ? 1 : 0;
        if (start >= raw.Length)
        {
            return false;
        }

        for (int i = start; i < raw.Length; i++)
        {
            if (raw[i] is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }
}
