using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Kvx;

internal sealed class VersionAction : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        Console.WriteLine($"{JsonOut.ToolName} {JsonOut.ToolVersion}");
        return ExitCodes.Ok;
    }
}

/// <summary>从公开命令元数据生成任务帮助，不使用框架内部布局。</summary>
internal sealed class KvxHelpAction : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        Command command = parseResult.CommandResult.Command;
        bool root = command is System.CommandLine.RootCommand;
        Console.WriteLine(command.Description);
        Console.WriteLine("\n用法:");
        Console.WriteLine(command.Name switch
        {
            "inspect" => "  kvx inspect [选项] <file>",
            "get" => "  kvx get [选项] <file> <key>",
            "check" => "  kvx check [选项] (--template <template> | --rules <rules.json>) <file>",
            "diff" => "  kvx diff [选项] <left> <right>",
            "completion" => "  kvx completion <bash|zsh|pwsh>",
            "man" => "  kvx man",
            _ => "  kvx <命令> [选项]",
        });
        if (root)
        {
            Console.WriteLine();
            Console.WriteLine(HelpText.RootExamples);
            Console.WriteLine("\n命令:");
            foreach (Command child in command.Subcommands) Console.WriteLine($"  {child.Name.PadRight(12)} {child.Description}");
        }
        IEnumerable<Option> options = command.Options;
        if (!root && command.Parents.OfType<Command>().FirstOrDefault() is Command parent)
            options = options.Concat(parent.Options.Where(o => o.Recursive));
        var rows = options.Distinct().Where(o => !o.Hidden).Select(o =>
        {
            string label = string.Join(", ", o.Aliases.Prepend(o.Name).OrderBy(n => n.StartsWith("--", StringComparison.Ordinal) ? 1 : 0));
            if (o is not Option<bool> && o.Arity.MaximumNumberOfValues > 0) label += $" <{o.HelpName ?? "value"}>";
            string? description = o.Name == "--help" ? "查看用法和示例" : o.Name == "--version" ? "查看版本" : o.Description;
            return (label, description);
        }).ToArray();
        if (rows.Length > 0)
        {
            Console.WriteLine("\n选项:");
            int width = rows.Max(row => row.label.Length);
            foreach (var row in rows) Console.WriteLine($"  {row.label.PadRight(width)}  {row.description}");
        }
        if (!root)
        {
            Console.WriteLine();
            Console.WriteLine(HelpText.ExtraFor(command.Name));
        }
        return ExitCodes.Ok;
    }
}
