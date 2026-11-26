using System.CommandLine;
using System.CommandLine.Parsing;

namespace Gitwhy;

/// <summary>用官方SplitCommandLine保持SCL响应文件文法；显式栈检测循环，每个规范化路径只读一次，当前解析复用缓存。</summary>
internal sealed class ResponseFileCache
{
    private sealed record Replacement(bool Success, IReadOnlyList<string>? Tokens, string? Error);
    private readonly Dictionary<string, Replacement> _replacements = new(StringComparer.Ordinal);
    // 保留大小写敏感文件系统身份；Windows大小写别名可能多读一次，但文件内有限拼写最终仍重复活动键而终止循环。
    private readonly Dictionary<string, string[]> _contents = new(StringComparer.Ordinal);

    internal ParserConfiguration Configuration { get; }
    internal int FileReadCount { get; private set; }

    internal ResponseFileCache()
    {
        Configuration = new ParserConfiguration();
        Configuration.ResponseFileTokenReplacer = Replace;
    }

    private bool Replace(string token, out IReadOnlyList<string>? replacements, out string? error)
    {
        if (!_replacements.TryGetValue(token, out Replacement? entry))
        {

            try { entry = new Replacement(true, ReadExpanded(token), null); }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or GitwhyException)
            { entry = new Replacement(false, null, failure is GitwhyException ? failure.Message : $"无法读取响应文件：'{token}'"); }
            _replacements.Add(token, entry);
        }
        replacements = entry.Tokens;
        error = entry.Error;
        return entry.Success;
    }
    internal string[] ExpandArguments(IEnumerable<string> arguments, List<string> errors)
    {
        var values = new List<string>();
        bool literal = false;
        foreach (string argument in arguments)
        {
            if (!literal && argument.Length > 1 && argument[0] == '@')
            {
                if (!Replace(argument[1..], out var replacement, out string? error))
                    errors.Add(error ?? "无法读取响应文件。");
                else foreach (string item in replacement!) { values.Add(item); if (item == "--") literal = true; }
            }
            else { values.Add(argument); if (argument == "--") literal = true; }
        }
        return values.ToArray();
    }

    private string[] ReadExpanded(string token)
    {
        string initial = Path.GetFullPath(token);
        var active = new HashSet<string>(_contents.Comparer);
        var stack = new Stack<(string Path, IEnumerator<string> Tokens)>();
        var result = new List<string>();
        bool literal = false;
        void Push(string path)
        {
            string key = Path.GetFullPath(path);
            if (!active.Add(key)) throw GitwhyException.Usage($"响应文件出现循环引用：'{key}'");
            if (!_contents.TryGetValue(key, out string[]? tokens))
            {
                var values = new List<string>();
                using Stream input = ResponseFileInput.Open(key);
                using var reader = new StreamReader(input, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length == 0 || trimmed[0] == '#') continue;
                    // 官方公开分词器；与SCL默认读文件器相同的逐行、空白和整行注释规则。
                    values.AddRange(CommandLineParser.SplitCommandLine(trimmed));
                }
                tokens = values.ToArray(); _contents.Add(key, tokens); FileReadCount++;
            }
            stack.Push((key, ((IEnumerable<string>)tokens).GetEnumerator()));
        }
        try
        {
            Push(initial);
            while (stack.Count > 0)
            {
                var frame = stack.Peek();
                if (!frame.Tokens.MoveNext()) { frame.Tokens.Dispose(); stack.Pop(); active.Remove(frame.Path); continue; }
                string value = frame.Tokens.Current;
                // 嵌套路径仍相对进程cwd，与原SCL行为相同，并非相对响应文件目录。
                if (!literal && value.Length > 1 && value[0] == '@') Push(value[1..]);
                else { result.Add(value); if (value == "--") literal = true; }
            }
        }
        finally { while (stack.Count > 0) stack.Pop().Tokens.Dispose(); }
        return result.ToArray();
    }

}
