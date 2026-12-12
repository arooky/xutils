using System.Text;

namespace Gitrecent;

/// <summary>diff-tree -z 的路径未经引号转义。保留空白和换行，拒绝不完整记录。</summary>
internal abstract class NulFields : IGitStream
{
    private StringBuilder? pending;

    public void Append(ReadOnlySpan<char> chunk)
    {
        while (!chunk.IsEmpty)
        {
            int end = chunk.IndexOf('\0');
            if (end < 0)
            {
                (pending ??= new()).Append(chunk);
                return;
            }
            string field = pending is null ? chunk[..end].ToString() : pending.Append(chunk[..end]).ToString();
            pending = null;
            Accept(field);
            chunk = chunk[(end + 1)..];
        }
    }

    protected abstract void Accept(string field);

    protected void CheckTerminator()
    {
        if (pending is not null) throw GitrecentException.GitFailed("Git 净变化记录缺少 NUL 终止符");
    }

    protected static void CheckPath(string path)
    {
        if (path.Length == 0) throw GitrecentException.GitFailed("Git 净变化路径为空");
        foreach (Range range in path.AsSpan().Split('/'))
        {
            var part = path.AsSpan()[range];
            if (part is "" or "." or "..") throw GitrecentException.GitFailed("Git 净变化路径无效");
        }
    }
}

internal sealed class NetPaths(string[]? extensions) : NulFields
{
    private readonly Dictionary<string, int> paths = new(StringComparer.Ordinal);

    protected override void Accept(string path)
    {
        CheckPath(path);
        if (GitLogParser.MatchesExtension(path, extensions)) paths.TryAdd(path, 1);
    }

    internal FileItem[] Complete()
    {
        CheckTerminator();
        return GitLogParser.OrderFiles(paths);
    }
}
