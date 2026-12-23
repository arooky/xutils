using System.Text;

namespace Envx;

/// <summary>拆分后的单条 PATH 类条目（设计文档 §4.2）。</summary>
internal sealed record EnvEntry(int Index, string Raw, bool Missing, int? DuplicateOf);

/// <summary>
/// 一次调用的环境变量查询报告（设计文档 §4.2）。人类轨与机器轨共用此模型（conventions §3.1）。
/// </summary>
internal sealed record EnvReport(
    string Name,
    bool Exists,
    string? Value,
    string Target,
    string? File,
    bool Split,
    IReadOnlyList<EnvEntry>? Entries)
{
    internal char SeparatorChar => PathLikeSplit.Separator(OperatingSystem.IsWindows());

    internal string Separator => SeparatorChar.ToString();

    internal int Count => Entries?.Count ?? 0;

    internal int MissingCount => Entries is null ? 0 : Entries.Count(e => e.Missing);

    internal int DuplicateCount => Entries is null ? 0 : Entries.Count(e => e.DuplicateOf is not null);

    /// <summary>-q 人类轨：已设置时一行值或每行一个条目；未设置时为空。</summary>
    internal string ToQuietText()
    {
        if (!Exists)
        {
            return "";
        }

        if (Split)
        {
            if (Entries is null || Entries.Count == 0)
            {
                return "";
            }

            var sb = new StringBuilder();
            foreach (EnvEntry entry in Entries)
            {
                sb.Append(entry.Raw);
                sb.Append('\n');
            }

            return sb.ToString();
        }

        return (Value ?? "") + "\n";
    }

    /// <summary>默认人类轨摘要块（设计文档 §2.2）。</summary>
    internal string ToHumanBlock(bool color, bool verbose)
    {
        var sb = new StringBuilder();
        sb.Append($"{Label("name", color)} {Name}\n");
        sb.Append($"{Label("exists", color)} {(Exists ? "true" : "false")}\n");
        if (Exists && Split)
        {
            sb.Append($"{Label("separator", color)} {Separator}\n");
            sb.Append($"{Label("count", color)} {Count}\n");
            sb.Append($"{Label("missing", color)} {MissingCount}\n");
            sb.Append($"{Label("duplicates", color)} {DuplicateCount}\n");
            if (Entries is not null)
            {
                foreach (EnvEntry entry in Entries)
                {
                    sb.Append($"[{entry.Index:00}] {entry.Raw}");
                    var marks = new List<string>();
                    if (entry.Missing)
                    {
                        marks.Add("missing");
                    }

                    if (entry.DuplicateOf is int dup)
                    {
                        marks.Add($"duplicate of [{dup:00}]");
                    }

                    if (marks.Count > 0)
                    {
                        sb.Append("              ");
                        sb.Append(string.Join("  ", marks));
                    }

                    sb.Append('\n');
                }
            }
        }
        else if (Exists)
        {
            sb.Append($"{Label("value", color)} {Value}\n");
        }

        if (verbose)
        {
            sb.Append($"{Label("source", color)} {Target}\n");
            sb.Append($"{Label("length", color)} {Value?.Length ?? 0}\n");
        }

        return sb.ToString();
    }

    private static string Label(string name, bool color)
    {
        string padded = name.PadRight(12);
        return color ? $"\e[36m{padded}\e[0m" : padded;
    }
}

/// <summary>列出模式下的单个变量（设计文档 §4.3）。</summary>
internal sealed record EnvVariable(string Name, string Value);

/// <summary>
/// 无参数列出的报告（设计文档 §4.3）。人类轨与机器轨共用此模型（conventions §3.1）。
/// </summary>
internal sealed record EnvListReport(string Target, string? File, IReadOnlyList<EnvVariable> Variables)
{
    internal int Count => Variables.Count;

    /// <summary>默认人类轨：每行 NAME=value，不着色。</summary>
    internal string ToHumanText()
    {
        var sb = new StringBuilder();
        foreach (EnvVariable variable in Variables)
        {
            sb.Append(variable.Name);
            sb.Append('=');
            sb.Append(variable.Value);
            sb.Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>-q 人类轨：每行只印 NAME。</summary>
    internal string ToQuietText()
    {
        var sb = new StringBuilder();
        foreach (EnvVariable variable in Variables)
        {
            sb.Append(variable.Name);
            sb.Append('\n');
        }

        return sb.ToString();
    }
}

/// <summary>检查结果只持有状态，避免将敏感值或长度带入任一输出轨。</summary>
internal sealed record EnvCheck(string Name, string State, bool Passed)
{
    internal static string StateOf(string? raw) => raw switch
    {
        null => "missing",
        "" => "empty",
        _ => "non_empty",
    };

    internal static EnvCheck For(string name, string state, bool nonEmpty)
        => new(name, state, state == "non_empty" || (!nonEmpty && state == "empty"));
}

internal sealed record EnvCheckSummary(int Total, int Missing, int Empty, int Passed)
{
    internal static EnvCheckSummary Count(EnvCheck[] checks)
    {
        int missing = 0, empty = 0, passed = 0;
        foreach (var item in checks)
        {
            if (item.State == "missing") missing++;
            if (item.State == "empty") empty++;
            if (item.Passed) passed++;
        }
        return new(checks.Length, missing, empty, passed);
    }
}

internal sealed record EnvCheckReport(string Target, string? File, bool NonEmpty, EnvCheck[] Checks,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    EnvCheckSummary? Summary = null)
{
    internal bool Passed => Checks.All(item => item.Passed);

    internal string ToHumanText(bool quiet, bool verbose)
    {
        var text = new StringBuilder();
        foreach (var item in Checks)
        {
            if (quiet && item.Passed) continue;
            if (!quiet) text.Append(item.State).Append('\t');
            text.Append(item.Name.Replace("\\", "\\\\").Replace("\t", "\\t")
                .Replace("\r", "\\r").Replace("\n", "\\n")).Append('\n');
        }
        if (!quiet && Summary is { } summary)
            text.Append($"汇总\t总数 {summary.Total}，缺失 {summary.Missing}，空值 {summary.Empty}，通过 {summary.Passed}\n");
        if (verbose && !quiet) text.Append("source\t").Append(Target).Append('\n');
        return text.ToString();
    }
}
