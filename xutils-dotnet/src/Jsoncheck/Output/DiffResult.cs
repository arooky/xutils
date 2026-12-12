using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Jsoncheck;

internal sealed record StructureChange(string Pointer, string Kind, string? BeforeType, string? AfterType);

internal sealed record DiffResult(string Pointer, bool Equal, StructureChange[] Changes)
{
    internal string Format(bool quiet)
    {
        if (quiet) return Equal ? "equal\n" : "different\n";
        if (Equal) return "结构相同\n";
        var text = new StringBuilder($"结构不同，共 {Changes.Length} 处变化\n");
        foreach (StructureChange item in Changes)
        {
            string label = item.Kind switch { "added" => "新增", "missing" => "缺失", _ => "类型变化" };
            var path = JsonEncodedText.Encode(item.Pointer, JavaScriptEncoder.UnsafeRelaxedJsonEscaping);
            text.Append($"{label} \"{path}\"  {item.BeforeType ?? "-"} -> {item.AfterType ?? "-"}\n");
        }
        return text.ToString();
    }
}

internal sealed record BaselineEnvelope(string Tool, string Version, string Command, bool Ok,
    string? Source, long? RecordLine, DiffResult? Result, ErrorDto? Error);

internal sealed record DiffEnvelope(string Tool, string Version, string Command, bool Ok,
    DiffResult? Result, ErrorDto? Error);
