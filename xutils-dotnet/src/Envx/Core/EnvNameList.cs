namespace Envx;

/// <summary>清单中的每一行都是名称，以输入顺序计数，不解释注释、赋值或命令行选项。</summary>
internal static class EnvNameList
{
    internal const int MaxBytes = 1024 * 1024;
    internal const int MaxItems = 65536;
    internal const int MaxNameLength = 32767;

    internal static string[] Parse(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty) throw EnvxException.InvalidName("名称清单为空");
        var names = new List<string>();
        while (!text.IsEmpty)
        {
            if (names.Count >= MaxItems)
                throw EnvxException.InvalidInput($"名称清单不能超过 {MaxItems} 项");
            int lf = text.IndexOf('\n');
            ReadOnlySpan<char> line = lf < 0 ? text : text[..lf];
            if (lf >= 0 && line.EndsWith("\r")) line = line[..^1];
            if (line.Length > MaxNameLength)
                throw EnvxException.InvalidInput($"第 {names.Count + 1} 行名称超过 {MaxNameLength} 个 UTF-16 代码单元");
            string name = line.ToString();
            string? reason = name == "-" ? "清单不接受单独的 -"
                : line.Contains('\r') ? "含孤立 CR"
                : EnvName.InvalidReason(name);
            if (reason is not null)
                throw EnvxException.InvalidName($"名称清单第 {names.Count + 1} 行无效，{reason}");
            names.Add(name);
            if (lf < 0) break;
            text = text[(lf + 1)..];
        }
        return names.ToArray();
    }
}
