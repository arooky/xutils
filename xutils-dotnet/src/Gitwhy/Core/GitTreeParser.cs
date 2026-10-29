namespace Gitwhy;

/// <summary><c>git ls-tree -z</c> 的一条记录（纯数据）。</summary>
internal readonly record struct TreeEntry(string Mode, string Type, string Path);

/// <summary>
/// <c>git ls-tree -z</c> 文本解析（conventions §6：纯函数，零 I/O）。
/// 用树对象判断路径，不看工作区磁盘。
/// </summary>
internal static class GitTreeParser
{
    /// <summary>普通文件：可执行或不可执行的 blob。符号链接与子模块都不是。</summary>
    internal static bool IsBlameableFile(string mode, string type)
        => type == "blob" && mode is "100644" or "100755";

    /// <summary>解析 NUL 分隔的 ls-tree 记录。路径按第一个制表符之后的原文保留。</summary>
    internal static IReadOnlyList<TreeEntry> Parse(string lsTreeZ)
    {
        if (string.IsNullOrEmpty(lsTreeZ))
        {
            return [];
        }

        var results = new List<TreeEntry>();
        foreach (string record in lsTreeZ.Split('\0'))
        {
            if (record.Length == 0)
            {
                continue;
            }

            int tab = record.IndexOf('\t');
            if (tab <= 0 || tab == record.Length - 1)
            {
                continue;
            }

            string meta = record[..tab];
            string path = record[(tab + 1)..];
            int space1 = meta.IndexOf(' ');
            if (space1 <= 0)
            {
                continue;
            }

            int space2 = meta.IndexOf(' ', space1 + 1);
            if (space2 <= space1)
            {
                continue;
            }

            results.Add(new TreeEntry(meta[..space1], meta[(space1 + 1)..space2], path));
        }

        return results;
    }
}
