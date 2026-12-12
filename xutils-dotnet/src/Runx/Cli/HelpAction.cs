using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Runx;

internal sealed class VersionAction : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        Console.WriteLine($"{JsonOut.ToolName} {JsonOut.ToolVersion}");
        return ExitCodes.Ok;
    }
}

/// <summary>按实际任务给出短帮助；详细字段及完整退出表放手册。</summary>
internal sealed class RunxHelpAction : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        string command = parseResult.CommandResult.Command.Name;
        Console.WriteLine(command switch
        {
            "compare" => HelpText.Compare,
            "show" => HelpText.Show,
            "output" => HelpText.Output,
            _ => HelpText.Root,
        });
        return ExitCodes.Ok;
    }
}
