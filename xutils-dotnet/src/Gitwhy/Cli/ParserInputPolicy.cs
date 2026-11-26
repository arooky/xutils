using System.CommandLine;
using System.CommandLine.Parsing;

namespace Gitwhy;

/// <summary>保留SCL分词/响应文件规则，只核验显式布尔和无值选项的附加值；不让非法值落入文件位置。</summary>
internal sealed class ParserInputPolicy
{
    private readonly System.CommandLine.RootCommand root;
    private readonly ParserConfiguration probeConfiguration = new() { ResponseFileTokenReplacer = null };
    private readonly HashSet<string> booleanNames;
    private readonly HashSet<string> valuelessNames;

    internal ParserConfiguration Configuration { get; }
    internal List<string> Errors { get; } = [];

    internal ParserInputPolicy(System.CommandLine.RootCommand root, IEnumerable<string> original)
    {
        this.root = root;
        booleanNames = root.Options
            .Where(option => option is Option<bool>)
            .SelectMany(option => option.Aliases.Prepend(option.Name))
            .ToHashSet(StringComparer.Ordinal);
        valuelessNames = root.Options
            .Where(option => option is not Option<bool> && option.Arity.MaximumNumberOfValues == 0)
            .SelectMany(option => option.Aliases.Prepend(option.Name))
            .ToHashSet(StringComparer.Ordinal);
        Configuration = new ParserConfiguration { ResponseFileTokenReplacer = null };
        Observe(original);
    }

    private void Observe(IEnumerable<string> arguments)
    {
        bool pendingValue = false;
        foreach (string argument in arguments)
        {
            if (pendingValue)
            {
                pendingValue = false;
                string candidate = argument.Split(['=', ':'], 2)[0];
                if (!root.Options.Any(option => option.Name == candidate || option.Aliases.Contains(candidate))) continue;
            }
            if (argument == "--") break;
            if (argument == "-" || !argument.StartsWith('-')) continue;
            int separator = argument.IndexOfAny(['=', ':']);
            string name = separator > 0 ? argument[..separator] : argument;
            if (separator > 0 && name.StartsWith('-') && !name.StartsWith("--", StringComparison.Ordinal) && name.Length > 2)
            {
                ParseResult prefix = root.Parse([root.Name, name], probeConfiguration);
                if (prefix.Errors.Count == 0 && prefix.Tokens.Count > 0 && prefix.Tokens.All(token => token.Type is TokenType.Option or TokenType.Command))
                    name = prefix.Tokens[^1].Value;
                else if (root.Options.Any(option => prefix.GetResult(option) is OptionResult { Tokens.Count: > 0 }))
                    Errors.Add("短选项已经绑定取值，不能再附加另一份取值；文件路径请单独给出。");
            }
            if (separator > 0 && booleanNames.Contains(name) && !bool.TryParse(argument[(separator + 1)..], out _))
                Errors.Add($"{name}的值只能是true或false；通常直接使用该选项，不附加文件名。");
            if (separator > 0 && valuelessNames.Contains(name))
                Errors.Add($"{name}不接收取值；直接使用该选项，文件路径单独给出。");
            if (separator < 0 && root.Options.Any(option => option.Arity.MinimumNumberOfValues > 0
                && (option.Name == argument || option.Aliases.Contains(argument))))
                pendingValue = true;
            // 由同一公开解析器识别bundling/附加值；只做无响应文件的纯元数据解析，不重读任何配置。
            ParseResult probe = root.Parse([root.Name, argument], probeConfiguration);
            if (root.Arguments.Any(position => probe.GetResult(position) is ArgumentResult { Tokens.Count: > 0 }))
                Errors.Add("选项附加内容不能作为路径输入；请检查选项拼写，文件路径须单独给出，或放在 -- 后。");

        }
    }
}
