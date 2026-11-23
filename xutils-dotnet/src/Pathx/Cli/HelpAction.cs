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

/// <summary>--help 动作：默认帮助后追加任务示例与必要的判断结果含义（conventions §1.3：示例即契约）。</summary>
internal sealed class PathxHelpAction(HelpAction inner, RootCommand root) : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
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
