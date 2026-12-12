using System.Text;
using System.Text.Json;

namespace Runx;

internal sealed record ComparisonInputs(string? Drift, string? Before, string? After)
{
    internal ComparisonDiagnostics Summarize(RunReport left, RunReport right)
    {
        DriftSummary? drift = Drift is null ? null : Read(Drift, "Driftx", ParseDrift);
        ResolutionSummary? resolution = null;
        if (Before is not null && After is not null)
        {
            var a = Read(Before, "前次 Whichx", root => ParseLookup(root, left));
            var b = Read(After, "后次 Whichx", root => ParseLookup(root, right));
            resolution = new(a.Side, b.Side, left.Argv[0] == right.Argv[0] ? a.Selected != b.Selected : null);
        }
        return new(drift, resolution);
    }

    // 只读报告文件本身。既不展开报告给出的路径，也不把解析异常或路径拼入诊断。
    private static T Read<T>(string path, string label, Func<JsonElement, T> parse)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || path.Contains('\0')) throw new JsonException();
            using var input = RecordInput.Open(path, strict: true);
            long length = input.Length;
            if (length is <= 0 or > RunRecord.MaxBytes) throw new JsonException();
            byte[] bytes = new byte[(int)length];
            input.ReadExactly(bytes);
            if (input.Length != length) throw new JsonException();
            var payload = bytes.AsMemory(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0);
            _ = new UTF8Encoding(false, true).GetCharCount(payload.Span);
            using var doc = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
            return parse(doc.RootElement);
        }
        catch (FileNotFoundException)
        {
            throw new RunxException("report_not_found", $"找不到{label}报告", ExitCodes.NotFound);
        }
        catch (UnauthorizedAccessException)
        {
            throw new RunxException("permission_denied", $"无权读取{label}报告", ExitCodes.PermissionDenied);
        }
        catch (Exception e) when (e is RunxException or JsonException or InvalidOperationException or KeyNotFoundException
            or ArgumentException or FormatException or EndOfStreamException or PathTooLongException)
        {
            throw new RunxException("invalid_report", $"{label}报告无效，请核对单份 JSON、命令和 1 MiB 上限", ExitCodes.InvalidInput);
        }
    }

    private static void Check(bool valid)
    {
        if (!valid) throw new JsonException();
    }

    private static string Text(JsonElement obj, string name)
    {
        string? value = obj.GetProperty(name).GetString();
        return string.IsNullOrEmpty(value) ? throw new JsonException() : value;
    }

    private static (JsonElement Result, bool Ok) Envelope(JsonElement root, string tool, string command, string negative)
    {
        Check(Text(root, "tool") == tool && Text(root, "command") == command);
        _ = Text(root, "version");
        bool ok = root.GetProperty("ok").GetBoolean();
        var error = root.GetProperty("error");
        if (ok) Check(error.ValueKind == JsonValueKind.Null);
        else
        {
            Check(Text(error, "code") == negative);
            _ = Text(error, "message");
        }
        return (root.GetProperty("result"), ok);
    }

    private static (ResolutionSide Side, string? Selected) ParseLookup(JsonElement root, RunReport record)
    {
        var (result, found) = Envelope(root, "whichx", "resolve", "not_found");
        Check(Text(result, "command") == record.Argv[0]);
        string? selected = result.GetProperty("selected").GetString();
        var candidates = result.GetProperty("candidates");
        int count = candidates.GetArrayLength();
        Check(found == (selected is not null) && found == (count > 0));
        int? index = null;
        foreach (var candidate in candidates.EnumerateArray())
        {
            string path = Text(candidate, "path");
            _ = Text(candidate, "directory");
            int position = candidate.GetProperty("path_index").GetInt32();
            Check(position > 0);
            if (index is null)
            {
                Check(path == selected && !candidate.TryGetProperty("shadow", out _));
                index = position;
            }
        }
        if (result.TryGetProperty("selection", out var selection))
            Check(found && selection.GetProperty("path_index").GetInt32() == index);
        bool? match = selected is not null && record.Context?.ExecutablePath is string recorded
            ? selected == recorded : null;
        return (new(found, count, index, match), selected);
    }

    private static string[] Scope(JsonElement result, string key)
    {
        if (key != "scope" && !result.TryGetProperty(key, out _)) return [];
        var array = result.GetProperty(key);
        Check(array.GetArrayLength() is >= 1 and <= 3);
        var scope = new List<string>();
        string[] allowed = ["path", "tools", "env"];
        int previous = -1;
        foreach (var item in array.EnumerateArray())
        {
            int index = Array.IndexOf(allowed, item.GetString());
            Check(index > previous);
            scope.Add(allowed[index]);
            previous = index;
        }
        return scope.ToArray();
    }

    private static int StringCount(JsonElement path, string key)
    {
        var items = path.GetProperty(key);
        foreach (var item in items.EnumerateArray()) Check(item.ValueKind == JsonValueKind.String);
        return items.GetArrayLength();
    }

    private static int ChangeCount(JsonElement result, string key, bool stateOnly = false)
    {
        var changes = result.GetProperty(key);
        foreach (var change in changes.EnumerateArray())
        {
            _ = Text(change, "name");
            string kind = Text(change, "change");
            Check(kind is "changed" or "only_left" or "only_right");
            string? left = change.GetProperty("left").GetString();
            string? right = change.GetProperty("right").GetString();
            Check((kind != "only_left" || right is null) && (kind != "only_right" || left is null));
            if (stateOnly) Check(IsState(left) && IsState(right));
        }
        return changes.GetArrayLength();

        static bool IsState(string? value) => value is null or "unset" or "empty" or "nonempty";
    }

    private static DriftSummary ParseDrift(JsonElement root)
    {
        var (result, identical) = Envelope(root, "driftx", "diff", "not_identical");
        _ = Text(result, "left");
        _ = Text(result, "right");
        Check(result.GetProperty("identical").GetBoolean() == identical);
        string[] scope = Scope(result, "scope");
        string[] gaps = Scope(result, "scope_gaps");
        string[] mismatch = Scope(result, "scope_mismatch");
        Check(gaps.All(scope.Contains) && mismatch.All(gaps.Contains));
        bool os = result.GetProperty("os_changed").GetBoolean();
        bool arch = result.GetProperty("arch_changed").GetBoolean();
        bool hasPath = scope.Contains("path"), hasTools = scope.Contains("tools"), hasEnv = scope.Contains("env");
        var path = result.GetProperty("path");
        bool changed = !path.GetProperty("equal").GetBoolean();
        bool reordered = path.GetProperty("reordered").GetBoolean();
        int added = StringCount(path, "added"), removed = StringCount(path, "removed");
        Check(changed == (reordered || added + removed > 0) && (!reordered || added + removed == 0));
        bool stateOnly = result.TryGetProperty("env_comparison", out var mode);
        if (stateOnly) Check(hasEnv && mode.GetString() == "state_only");
        int tools = ChangeCount(result, "tools"), env = ChangeCount(result, "env", stateOnly);
        Check((hasPath || !changed) && (hasTools || tools == 0) && (hasEnv || env == 0));
        Check(identical == (!os && !arch && !changed && tools + env == 0 && mismatch.Length == 0));
        return new(scope, identical, os, arch, hasPath ? changed : null, hasPath ? reordered : null,
            hasPath ? added : null, hasPath ? removed : null, hasTools ? tools : null, hasEnv ? env : null,
            hasEnv ? stateOnly : null, gaps, mismatch);
    }
}
