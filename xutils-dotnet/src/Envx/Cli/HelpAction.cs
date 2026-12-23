using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Envx;

/// <summary>-V/--version 动作：输出工具名与语义化版本（conventions §1.2：tool semver）。</summary>
internal sealed class VersionAction : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        Console.WriteLine($"{JsonOut.ToolName} {JsonOut.ToolVersion}");
        return ExitCodes.Ok;
    }
}

/// <summary>--help 动作：中文示例在前，从公开选项生成清单。</summary>
internal sealed class EnvxHelpAction : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        Command root = parseResult.CommandResult.Command;
        Console.WriteLine($"envx — {root.Description}");
        Console.WriteLine("\n用法:\n  envx [选项] [变量名]\n  envx [选项] --check [--non-empty] 变量名…\n  envx [选项] --check [--non-empty] --names-from <文件或->\n");
        Console.WriteLine(HelpText.Extra);
        Console.WriteLine("\n选项:");
        foreach (Option option in root.Options.Where(o => !o.Hidden))
        {
            string names = string.Join(", ", option.Aliases.Append(option.Name));
            if (option.HelpName is { } value) names += $" <{value}>";
            Console.WriteLine($"  {names,-32} {option.Description}");
        }
        return ExitCodes.Ok;
    }
}
