using System.CommandLine;
using System.CommandLine.Parsing;

namespace Newerx;

/// <summary>用官方SplitCommandLine保持SCL响应文件文法；显式栈检测循环，每个规范化路径只读一次，绑定定位只用缓存。</summary>
internal sealed class ResponseFileCache
{
    private sealed record Replacement(bool Success, IReadOnlyList<string>? Tokens, string? Error);
    private readonly Dictionary<string, Replacement> _replacements = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]> _contents = new(StringComparer.Ordinal);
    private bool _frozen;

    internal ParserConfiguration Configuration { get; }
    internal int FileReadCount { get; private set; }

    internal ResponseFileCache()
    {
        Configuration = new ParserConfiguration();
        Configuration.ResponseFileTokenReplacer = Replace;
    }

    internal void Freeze() => _frozen = true;

    internal IEnumerable<string> Expand(IEnumerable<string> arguments)
    {
        // 原解析已经完成；这里只展开公开替换器实际返回的缓存，不再读取文件。
        // 用显式栈和活动键防止错误响应引用在诊断阶段造成递归溢出。
        var active = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<(IEnumerator<string> Items, string? Key)>();
        stack.Push((arguments.GetEnumerator(), null));
        try
        {
            while (stack.Count > 0)
            {
                var frame = stack.Peek();
                if (!frame.Items.MoveNext())
                {
                    frame.Items.Dispose(); stack.Pop();
                    if (frame.Key is not null) active.Remove(frame.Key);
                    continue;
                }
                string argument = frame.Items.Current;
                string? key = argument.StartsWith('@') ? argument[1..] : null;
                if (key is not null && _replacements.TryGetValue(key, out Replacement? entry)
                    && entry.Success && entry.Tokens is not null && active.Add(key))
                    stack.Push((entry.Tokens.GetEnumerator(), key));
                else yield return argument;
            }
        }
        finally { while (stack.Count > 0) stack.Pop().Items.Dispose(); }
    }

    private bool Replace(string token, out IReadOnlyList<string>? replacements, out string? error)
    {
        if (!_replacements.TryGetValue(token, out Replacement? entry))
        {
            if (_frozen) throw NewerxException.Usage("无法定位原参数，请将路径放在 -- 后。");
            try { entry = new Replacement(true, ReadExpanded(token), null); }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or NewerxException)
            { entry = new Replacement(false, null, failure is NewerxException ? failure.Message : $"无法读取响应文件：'{token}'"); }
            _replacements.Add(token, entry);
        }
        replacements = entry.Tokens;
        error = entry.Error;
        return entry.Success;
    }
    private string[] ReadExpanded(string token)
    {
        string initial = Path.GetFullPath(token);
        var active = new HashSet<string>(_contents.Comparer);
        var stack = new Stack<(string Path, IEnumerator<string> Tokens)>();
        var result = new List<string>();
        void Push(string path)
        {
            string key = Path.GetFullPath(path);
            if (!active.Add(key)) throw NewerxException.Usage($"响应文件出现循环引用：'{key}'");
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
                if (value.Length > 1 && value[0] == '@') Push(value[1..]);
                else result.Add(value);
            }
        }
        finally { while (stack.Count > 0) stack.Pop().Tokens.Dispose(); }
        return result.ToArray();
    }

}
