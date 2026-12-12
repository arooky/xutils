using System.CommandLine;
using System.CommandLine.Parsing;

namespace Kvx;

internal static class CheckCommand
{
    internal const string Examples = """
        示例:
          在 .env.example 中写入 PORT=，在 .env 中写入 PORT=8080。
          kvx check --template .env.example .env
          kvx check --template .env.example .env --non-empty --reject-extra --type PORT:integer --json
          在 rules.json 中写入 {"required":["PORT"],"types":{"PORT":"integer"}}。
          kvx check --rules rules.json .env --json
        """;

    internal static Command Build(GlobalOptions globals)
    {
        var command = new Command("check", "按模板或规则文件检查配置，不显示值");
        var file = new Argument<string>("file") { Description = "待检查配置，可用 - 读取标准输入" };
        var template = new Option<string>("--template")
        {
            Description = "必需键模板，最多一侧可用 - 读取标准输入",
            Arity = ArgumentArity.ExactlyOne, HelpName = "file",
        };
        var ruleFile = new Option<string>("--rules")
        {
            Description = "读取 JSON 规则文件，不能用 - 或同时指定模板及其检查选项",
            Arity = ArgumentArity.ExactlyOne, HelpName = "file",
        };
        var nonEmpty = new Option<bool>("--non-empty")
        {
            Description = "要求模板中的键在目标中有非空白值", Arity = ArgumentArity.Zero,
        };
        var rejectExtra = new Option<bool>("--reject-extra")
        {
            Description = "拒绝目标中模板外的键", Arity = ArgumentArity.Zero,
        };
        var types = new Option<string[]>("--type")
        {
            Description = "约束目标文本为 integer、number、boolean 或 string，可重复指定不同键",
            HelpName = "key:type", Arity = ArgumentArity.OneOrMore, AllowMultipleArgumentsPerToken = false,
        };
        command.Arguments.Add(file);
        command.Options.Add(template);
        command.Options.Add(ruleFile);
        command.Options.Add(nonEmpty);
        command.Options.Add(rejectExtra);
        command.Options.Add(types);
        command.Options.Add(globals.Format);
        command.SetAction(parsed =>
        {
            RunContext ctx = RunContext.From(parsed, globals);
            try
            {
                if (parsed.GetResult(globals.Reveal) is { Implicit: false })
                    throw KvxException.Usage("check 不接受 --reveal。");
                if (parsed.GetResult(ruleFile) is { Implicit: false } option)
                {
                    if (option.IdentifierTokenCount != 1 || parsed.GetValue(ruleFile) == "-")
                        throw KvxException.Usage("--rules 需要一个规则文件，不能使用标准输入。");
                    if (parsed.GetResult(template) is { Implicit: false } || parsed.GetResult(types) is { Implicit: false }
                        || parsed.GetResult(nonEmpty) is { Implicit: false } || parsed.GetResult(rejectExtra) is { Implicit: false })
                        throw KvxException.Usage("--rules 不能与 --template、--type、--non-empty 或 --reject-extra 同用。");
                    return CommandRuntime.Check(ctx, parsed.GetValue(ruleFile), parsed.GetValue(file),
                        parsed.GetValue(globals.Format), rules: null);
                }
                if (parsed.GetResult(template) is not OptionResult { IdentifierTokenCount: 1 })
                    throw KvxException.Usage("请提供一次 --template 或 --rules。");
                var rules = new CheckRules(parsed.GetValue(nonEmpty), parsed.GetValue(rejectExtra),
                    ParseTypes(parsed.GetResult(types)));
                return CommandRuntime.Check(ctx, parsed.GetValue(template), parsed.GetValue(file),
                    parsed.GetValue(globals.Format), rules);
            }
            catch (KvxException error)
            {
                return CommandRuntime.Fail(ctx, "check", error);
            }
            catch (IOException) { return CommandRuntime.Fail(ctx, "check", KvxException.IoError()); }
        });
        return command;
    }

    private static Dictionary<string, string> ParseTypes(OptionResult? option)
    {
        var types = new Dictionary<string, string>(StringComparer.Ordinal);
        if (option is null) return types;
        if (option.IdentifierTokenCount != option.Tokens.Count)
            throw KvxException.Usage("每个 --type 都需要一条 键:类型 规则。");
        foreach (var token in option.Tokens)
        {
            string raw = token.Value;
            int colon = raw.IndexOf(':');
            if (colon < 1 || !CheckRules.IsSupportedType(raw[(colon + 1)..]))
                throw KvxException.Usage("--type 要求 键:类型，类型为 integer、number、boolean 或 string。");
            if (!types.TryAdd(raw[..colon], raw[(colon + 1)..]))
                throw KvxException.Usage("每个模板键只能指定一次 --type。");
        }
        return types;
    }
}
