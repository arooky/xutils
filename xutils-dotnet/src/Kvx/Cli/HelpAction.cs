using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Kvx;

/// <summary>-V/--version 动作：输出工具名与语义化版本（conventions §1.2：tool semver）。</summary>
internal sealed class VersionAction : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        Console.WriteLine($"{JsonOut.ToolName} {JsonOut.ToolVersion}");
        return ExitCodes.Ok;
    }
}

/// <summary>--help 动作：默认帮助后追加示例与退出码表（conventions §1.3：示例即契约）。</summary>
internal sealed class KvxHelpAction(HelpAction inner) : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        inner.Invoke(parseResult);
        Console.WriteLine(HelpText.ExtraFor(parseResult.CommandResult.Command.Name));
        return ExitCodes.Ok;
    }
}
