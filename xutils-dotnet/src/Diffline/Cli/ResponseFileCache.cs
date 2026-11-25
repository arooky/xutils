using System.CommandLine;
using System.CommandLine.Parsing;

namespace Diffline;

internal sealed class ResponseFileCache
{
    private sealed record Replacement(bool Success, IReadOnlyList<string>? Tokens, string? Error);
    private readonly Dictionary<string, Replacement> replacements = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]> contents = new(StringComparer.Ordinal);

    internal ParserConfiguration Configuration { get; }
    internal int FileReadCount { get; private set; }

    internal ResponseFileCache()
    {
        Configuration = new ParserConfiguration { ResponseFileTokenReplacer = Replace };
    }

    private bool Replace(string token, out IReadOnlyList<string>? tokens, out string? error)
    {
        if (!replacements.TryGetValue(token, out Replacement? entry))
        {
            try { entry = new Replacement(true, ReadExpanded(token), null); }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or DifflineException)
            { entry = new Replacement(false, null, failure is DifflineException ? failure.Message : $"无法读取响应文件：'{token}'"); }
            replacements.Add(token, entry);
        }
        tokens = entry.Tokens;
        error = entry.Error;
        return entry.Success;
    }

    private string[] ReadExpanded(string token)
    {
        var active = new HashSet<string>(contents.Comparer);
        var stack = new Stack<(string Path, IEnumerator<string> Tokens)>();
        var result = new List<string>();
        void Push(string path)
        {
            string key = Path.GetFullPath(path);
            if (!active.Add(key)) throw DifflineException.Usage($"响应文件出现循环引用：'{key}'");
            if (!contents.TryGetValue(key, out string[]? tokens))
            {
                var values = new List<string>();
                using Stream input = CommandRuntime.OpenResponseFile(key);
                using var reader = new StreamReader(input, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length == 0 || trimmed[0] == '#') continue;
                    values.AddRange(CommandLineParser.SplitCommandLine(trimmed));
                }
                tokens = values.ToArray();
                contents.Add(key, tokens);
                FileReadCount++;
            }
            stack.Push((key, ((IEnumerable<string>)tokens).GetEnumerator()));
        }
        try
        {
            Push(token);
            while (stack.Count > 0)
            {
                var frame = stack.Peek();
                if (!frame.Tokens.MoveNext())
                { frame.Tokens.Dispose(); stack.Pop(); active.Remove(frame.Path); continue; }
                string value = frame.Tokens.Current;
                // 嵌套路径仍相对进程 cwd，与 SCL 默认行为一致。
                if (value.Length > 1 && value[0] == '@') Push(value[1..]);
                else result.Add(value);
            }
        }
        finally { while (stack.Count > 0) stack.Pop().Tokens.Dispose(); }
        return result.ToArray();
    }
}
