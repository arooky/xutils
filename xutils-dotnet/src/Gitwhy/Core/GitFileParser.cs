namespace Gitwhy;

/// <summary>解析 diff-tree --name-only -z 的原始路径记录，不把换行或引号解释为语法。</summary>
internal static class GitFileParser
{
    internal const int MaxFiles = 10_000;

    internal static string[] Parse(ReadOnlySpan<char> text)
    {
        var files = new HashSet<string>(StringComparer.Ordinal);
        int count = 0;
        while (!text.IsEmpty)
        {
            int end = text.IndexOf('\0');
            if (end <= 0) throw GitwhyException.GitFailed("提交文件清单损坏");
            if (++count > MaxFiles)
                throw new GitwhyException("output_limit", "同次提交的路径超过10000条，请去掉 --show-files 后重试。", ExitCodes.InvalidInput);
            files.Add(text[..end].ToString());
            text = text[(end + 1)..];
        }
        string[] result = [.. files];
        Array.Sort(result, StringComparer.Ordinal);
        return result;
    }
}
