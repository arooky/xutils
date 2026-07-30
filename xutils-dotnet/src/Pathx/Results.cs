using System.Text;

namespace Pathx;

/// <summary>人类轨的结果输出（stdout 只放结果数据，conventions §3.1）。</summary>
public interface IHumanOutput
{
    /// <summary>人类轨文本（单值或多行块）。</summary>
    string HumanValue { get; }
}

/// <summary>normalize 的 result（JSON schema：input, normalized，设计文档 §4.2）。</summary>
public sealed record NormalizeResult(string Input, string Normalized) : IHumanOutput
{
    string IHumanOutput.HumanValue => Normalized;
}

/// <summary>absolute 的 result（JSON schema：input, base, absolute，设计文档 §4.2）。</summary>
public sealed record AbsoluteResult(string Input, string Base, string Absolute) : IHumanOutput
{
    string IHumanOutput.HumanValue => Absolute;
}

/// <summary>relative 的 result（JSON schema：from, to, relative，设计文档 §4.2）。</summary>
public sealed record RelativeResult(string From, string To, string Relative) : IHumanOutput
{
    string IHumanOutput.HumanValue => Relative;
}

/// <summary>
/// split 的 result（JSON schema：input, kind, root, dir, components[], file_name, stem,
/// extension, extensions[]，设计文档 §2.2/§4.2；不适用的字段为 null）。
/// </summary>
public sealed record SplitResult(
    string Input,
    string Kind,
    string? Root,
    string? Dir,
    string[] Components,
    string? FileName,
    string? Stem,
    string? Extension,
    string[]? Extensions) : IHumanOutput
{
    /// <summary>人类轨：对齐的键值块；数组以逗号列表显示，空数组/null 值留空（§2.2）。</summary>
    string IHumanOutput.HumanValue
    {
        get
        {
            var sb = new StringBuilder();
            AppendRow(sb, "kind", Kind);
            AppendRow(sb, "root", Root);
            AppendRow(sb, "dir", Dir);
            AppendRow(sb, "components", string.Join(", ", Components));
            AppendRow(sb, "file_name", FileName);
            AppendRow(sb, "stem", Stem);
            AppendRow(sb, "extension", Extension);
            AppendRow(sb, "extensions", Extensions is null ? null : string.Join(", ", Extensions), last: true);
            return sb.ToString();
        }
    }

    private static void AppendRow(StringBuilder sb, string key, string? value, bool last = false)
    {
        sb.Append($"{key,-10} {value}".TrimEnd());
        if (!last)
        {
            sb.Append('\n');
        }
    }
}
