using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Pathx;

/// <summary>-V/--version 动作：输出 $"{JsonOut.ToolName} {JsonOut.ToolVersion}"（conventions §1.2）。</summary>
internal sealed class VersionAction : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        Console.WriteLine($"{JsonOut.ToolName} {JsonOut.ToolVersion}");
        return ExitCodes.Ok;
    }
}

/// <summary>--help 动作：根帮助先展示任务，子命令保留参数过滤与判断结果说明（conventions §1.3：示例即契约）。</summary>
internal sealed class PathxHelpAction(HelpAction inner, RootCommand root) : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        if (parseResult.CommandResult.Command == root)
        {
            Console.WriteLine($"pathx — {root.Description}");
            Console.WriteLine("\n用法:\n  pathx <命令> [参数] [选项]\n");
            Console.WriteLine(HelpText.RootExamples);
            Console.WriteLine("\n命令（用 pathx <命令> -h 查看参数）:");
            foreach (var group in root.Subcommands.Where(c => !c.Hidden).GroupBy(c => HelpText.TaskGroup(c.Name)))
            {
                Console.WriteLine(group.Key);
                foreach (Command sub in group)
                    Console.WriteLine($"  {sub.Name,-18} {sub.Description}");
            }
            Console.WriteLine("\n全局选项:");
            foreach (Option option in root.Options.Where(o => !o.Hidden))
            {
                string names = string.Join(", ", option.Aliases.Append(option.Name));
                if (option.HelpName is { } value) names += $" <{value}>";
                Console.WriteLine($"  {names,-25} {option.Description}");
            }
            return ExitCodes.Ok;
        }

        string command = parseResult.CommandResult.Command.Name;
        Option[] hidden = root.Options.Where(option => !option.Hidden && !HelpText.OptionApplies(command, option.Name)).ToArray();
        try
        {
            foreach (Option option in hidden) option.Hidden = true;
            inner.Invoke(parseResult);
        }
        finally { foreach (Option option in hidden) option.Hidden = false; }
        Console.WriteLine(HelpText.ExtraFor(parseResult.CommandResult.Command.Name));
        return ExitCodes.Ok;
    }
}
