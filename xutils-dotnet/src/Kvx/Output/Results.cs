using System.Text;

namespace Kvx;

/// <summary>解析后的一份 kv 文档（首次出现序，值已后写覆盖）。</summary>
internal sealed record KvDocument(KvAssignment[] Entries)
{
    internal int Count => Entries.Length;

    internal int DuplicateCount
    {
        get
        {
            int n = 0;
            foreach (KvAssignment e in Entries)
            {
                if (e.Occurrences > 1)
                {
                    n++;
                }
            }

            return n;
        }
    }

    internal string[] Keys
    {
        get
        {
            var keys = new string[Entries.Length];
            for (int i = 0; i < Entries.Length; i++)
            {
                keys[i] = Entries[i].Key;
            }

            return keys;
        }
    }

    internal KvAssignment? Find(string key)
    {
        foreach (KvAssignment e in Entries)
        {
            if (string.Equals(e.Key, key, StringComparison.Ordinal))
            {
                return e;
            }
        }

        return null;
    }
}

/// <summary>一个键的获胜赋值（设计文档 §4.2）。<see cref="Key"/> 为限定名。</summary>
internal sealed record KvAssignment(string Key, string Section, string Value, int Line, int Occurrences);

/// <summary>inspect 结果（人类轨与机器轨同源）。</summary>
internal sealed record InspectResult(
    string Source,
    int Count,
    int DuplicateCount,
    string[] Keys,
    KvAssignment[] Entries)
{
    internal static InspectResult From(string source, KvDocument doc)
        => new(source, doc.Count, doc.DuplicateCount, doc.Keys, doc.Entries);

    internal string ToQuietText()
    {
        if (Keys.Length == 0)
        {
            return "";
        }

        var sb = new StringBuilder();
        foreach (string key in Keys)
        {
            sb.Append(key);
            sb.Append('\n');
        }

        return sb.ToString();
    }

    internal string ToHumanBlock(bool color, bool verbose, bool reveal)
    {
        var sb = new StringBuilder();
        sb.Append($"{Label("source", color)} {Source}\n");
        sb.Append($"{Label("count", color)} {Count}\n");
        sb.Append($"{Label("duplicates", color)} {DuplicateCount}\n");
        foreach (KvAssignment e in Entries)
        {
            string? shown = KvRedact.Project(e.Key, e.Value, verbose, reveal);
            if (shown is null)
            {
                sb.Append(e.Key);
            }
            else
            {
                sb.Append(e.Key);
                sb.Append("  ");
                sb.Append(shown);
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    private static string Label(string name, bool color)
    {
        string padded = name.PadRight(12);
        return color ? $"\e[36m{padded}\e[0m" : padded;
    }
}

/// <summary>get 结果（人类轨与机器轨同源）。<see cref="Key"/> 为限定名。</summary>
internal sealed record GetResult(string Source, string Key, string Section, bool Exists, string? Value, int? Line)
{
    internal string ToQuietText() => Exists ? (Value ?? "") + "\n" : "";

    internal string ToHumanBlock(bool color)
    {
        var sb = new StringBuilder();
        sb.Append($"{Label("source", color)} {Source}\n");
        if (Section.Length > 0)
        {
            sb.Append($"{Label("section", color)} {Section}\n");
        }

        sb.Append($"{Label("key", color)} {Key}\n");
        sb.Append($"{Label("exists", color)} {(Exists ? "true" : "false")}\n");
        if (Exists)
        {
            sb.Append($"{Label("value", color)} {Value}\n");
        }

        return sb.ToString();
    }

    private static string Label(string name, bool color)
    {
        string padded = name.PadRight(8);
        return color ? $"\e[36m{padded}\e[0m" : padded;
    }
}

/// <summary>diff 中同键不同值的一项。</summary>
internal sealed record DiffChange(string Key, string Left, string Right);

/// <summary>diff 结果（人类轨与机器轨同源）。</summary>
internal sealed record DiffResult(
    string Left,
    string Right,
    bool Identical,
    string[] OnlyLeft,
    string[] OnlyRight,
    DiffChange[] Different)
{
    internal static DiffResult Compare(string leftSource, KvDocument left, string rightSource, KvDocument right)
    {
        var onlyLeft = new List<string>();
        var onlyRight = new List<string>();
        var different = new List<DiffChange>();
        var leftByKey = left.Entries.ToDictionary(e => e.Key, StringComparer.Ordinal);
        var rightByKey = right.Entries.ToDictionary(e => e.Key, StringComparer.Ordinal);

        foreach (KvAssignment e in left.Entries)
        {
            if (!rightByKey.TryGetValue(e.Key, out KvAssignment? other))
            {
                onlyLeft.Add(e.Key);
            }
            else if (!string.Equals(e.Value, other.Value, StringComparison.Ordinal))
            {
                different.Add(new DiffChange(e.Key, e.Value, other.Value));
            }
        }

        foreach (KvAssignment e in right.Entries)
        {
            if (!leftByKey.ContainsKey(e.Key))
            {
                onlyRight.Add(e.Key);
            }
        }

        bool identical = onlyLeft.Count == 0 && onlyRight.Count == 0 && different.Count == 0;
        return new DiffResult(
            leftSource,
            rightSource,
            identical,
            [.. onlyLeft],
            [.. onlyRight],
            [.. different]);
    }

    internal string ToQuietText()
    {
        if (Identical)
        {
            return "";
        }

        var sb = new StringBuilder();
        foreach (string key in OnlyLeft)
        {
            sb.Append('-');
            sb.Append(key);
            sb.Append('\n');
        }

        foreach (string key in OnlyRight)
        {
            sb.Append('+');
            sb.Append(key);
            sb.Append('\n');
        }

        foreach (DiffChange change in Different)
        {
            sb.Append('~');
            sb.Append(change.Key);
            sb.Append('\n');
        }

        return sb.ToString();
    }

    internal string ToHumanBlock(bool color, bool verbose, bool reveal)
    {
        var sb = new StringBuilder();
        sb.Append($"{Label("left", color)} {Left}\n");
        sb.Append($"{Label("right", color)} {Right}\n");
        sb.Append($"{Label("identical", color)} {(Identical ? "true" : "false")}\n");
        if (Identical)
        {
            return sb.ToString();
        }

        if (OnlyLeft.Length > 0)
        {
            sb.Append($"only in {Left}:\n");
            foreach (string key in OnlyLeft)
            {
                sb.Append("  ");
                sb.Append(key);
                sb.Append('\n');
            }
        }

        if (OnlyRight.Length > 0)
        {
            sb.Append($"only in {Right}:\n");
            foreach (string key in OnlyRight)
            {
                sb.Append("  ");
                sb.Append(key);
                sb.Append('\n');
            }
        }

        if (Different.Length > 0)
        {
            sb.Append("different:\n");
            foreach (DiffChange change in Different)
            {
                sb.Append("  ");
                sb.Append(change.Key);
                string? leftShown = KvRedact.Project(change.Key, change.Left, verbose, reveal);
                string? rightShown = KvRedact.Project(change.Key, change.Right, verbose, reveal);
                if (leftShown is not null && rightShown is not null)
                {
                    sb.Append("  ");
                    sb.Append(leftShown);
                    sb.Append(" → ");
                    sb.Append(rightShown);
                }

                sb.Append('\n');
            }
        }

        return sb.ToString();
    }

    private static string Label(string name, bool color)
    {
        string padded = name.PadRight(12);
        return color ? $"\e[36m{padded}\e[0m" : padded;
    }
}
