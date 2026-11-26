using System.CommandLine;
using System.CommandLine.Parsing;

namespace Kvx;

/// <summary>在官方解析前核验选项附加值，使用同一响应缓存，保留字符串值和物理分隔符后的名词。</summary>
internal sealed class ParserInputPolicy
{
    private readonly System.CommandLine.RootCommand root;
    private readonly ParserConfiguration probe = new() { ResponseFileTokenReplacer = null };
    internal ParserConfiguration Configuration { get; } = new() { ResponseFileTokenReplacer = null };
    internal List<string> Errors { get; } = [];
    internal string[] Arguments { get; }

    internal ParserInputPolicy(System.CommandLine.RootCommand root, IEnumerable<string> original)
    {
        this.root = root;
        // 先把响应文件以单一缓存展开，再由同一官方解析器绑定完整argv；
        // 不能在每份响应文件重新初始化子命令/取值上下文。
        TryReplaceToken replace = new ResponseFileCache().Configuration.ResponseFileTokenReplacer!;
        var expanded = new List<string>();
        bool literal = false;
        foreach (string token in original)
        {
            if (token == "--") literal = true;
            if (!literal && token.Length > 1 && token[0] == '@')
            {
                if (replace(token[1..], out IReadOnlyList<string>? values, out string? error)) expanded.AddRange(values!);
                else Errors.Add(error ?? "无法读取响应文件。");
            }
            else expanded.Add(token);
        }
        Arguments = expanded.ToArray();
        Observe(Arguments);
    }

    private void Observe(IEnumerable<string> arguments)
    {
        Command command = root;
        bool valueNext = false;
        foreach (string value in arguments)
        {
            if (value == "--") break;
            if (valueNext) { valueNext = false; continue; }
            Command? child = root.Subcommands.FirstOrDefault(c => c.Name == value);
            if (command == root && child is not null) { command = child; continue; }
            if (value == "-" || !value.StartsWith('-')) continue;
            int split = value.IndexOfAny(['=', ':']);
            string name = split > 0 ? value[..split] : value;
            Option? option = command.Options.Concat(root.Options).FirstOrDefault(o => o.Name == name || o.Aliases.Contains(name));
            if (option is not null && option is not Option<bool> && option.Arity.MaximumNumberOfValues > 0)
            {
                valueNext = split < 0;
                continue;
            }
            if (split > 0 && option is Option<bool> && !bool.TryParse(value[(split + 1)..], out _))
                Errors.Add($"{name}的附加值只能是true或false，文件路径请单独给出。");
            if (split > 0 && option is not null && option.Arity.MaximumNumberOfValues == 0)
                Errors.Add($"{name}不接收附加值。");
            string[] prefix = command == root ? [root.Name, value] : [root.Name, command.Name, value];
            ParseResult parsed = root.Parse(prefix, probe);
            if (command.Arguments.Any(a => parsed.GetResult(a) is ArgumentResult { Tokens.Count: > 0 }))
                Errors.Add("选项附加内容不能作为文件或键；字面路径请放在 -- 后。");
        }
    }
}
