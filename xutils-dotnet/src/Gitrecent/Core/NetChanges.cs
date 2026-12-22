using System.Globalization;

namespace Gitrecent;

/// <summary>--name-status -z 的每条记录是状态及一个路径，改名则依次为原路径、新路径。</summary>
internal sealed class NetChanges(bool renames, string? filter, string[]? extensions, bool untracked = false, bool filesOnly = false) : NulFields
{
    private readonly List<NetChange>? items = filesOnly ? null : [];
    private readonly List<string>? paths = filesOnly ? [] : null;
    private string? status;
    private string? oldPath;
    private int? similarity;

    internal static void ValidateFilter(string? value, bool renames)
    {
        if (value is null) return;
        if (value.Length is < 1 or > 5 || value.Any(c => !"AMDRT".Contains(c))
            || value.Distinct().Count() != value.Length)
            throw new GitrecentException("invalid_status", "--status 只接受不重复的大写字母 AMDRT，如 AM。", ExitCodes.InvalidInput);
        if (!renames && value.Contains('R'))
            throw GitrecentException.Usage("--status 含 R 时需要 --renames。");
    }

    protected override void Accept(string field)
    {
        if (untracked)
        {
            CheckPath(field);
            if (GitLogParser.MatchesExtension(field, extensions))
                Add("?", field);
            return;
        }
        if (status is null)
        {
            if (field == "U")
                throw GitrecentException.GitFailed("查询范围内存在未解决的合并冲突，请先解决冲突或缩小路径范围。");
            if (field is "A" or "M" or "D" or "T")
            {
                status = field;
                return;
            }
            if (!renames || field.Length != 4 || field[0] != 'R' || field.AsSpan(1).ContainsAnyExceptInRange('0', '9')
                || !int.TryParse(field.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int score) || score > 100)
                throw GitrecentException.GitFailed("Git 净变化状态或相似度无效");
            status = "R";
            similarity = score;
            return;
        }

        CheckPath(field);
        if (status == "R" && oldPath is null)
        {
            oldPath = field;
            return;
        }
        if (oldPath == field) throw GitrecentException.GitFailed("Git 改名记录的路径相同");
        if ((filter is null || filter.Contains(status[0])) && GitLogParser.MatchesExtension(field, extensions))
            Add(status, field);
        status = oldPath = null;
        similarity = null;
    }

    private void Add(string kind, string path)
    {
        if (paths is not null) paths.Add(path);
        else items!.Add(new NetChange(kind, path, oldPath, similarity));
    }

    private void CheckComplete()
    {
        CheckTerminator();
        if (status is not null) throw GitrecentException.GitFailed("Git 净变化记录缺少路径");
    }

    internal IReadOnlyList<string> CompletePaths()
    {
        CheckComplete();
        if (paths is null) throw new InvalidOperationException();
        paths.Sort(StringComparer.Ordinal);
        int unique = 0;
        for (int i = 0; i < paths.Count; i++)
        {
            if (unique > 0 && paths[i] == paths[unique - 1]) continue;
            if (unique != i) paths[unique] = paths[i];
            unique++;
        }
        paths.RemoveRange(unique, paths.Count - unique);
        return paths;
    }

    internal NetChange[] Complete()
    {
        CheckComplete();
        if (items is null) throw new InvalidOperationException();
        items.Sort((left, right) => string.CompareOrdinal(left.Path, right.Path));
        return items.ToArray();
    }
}
