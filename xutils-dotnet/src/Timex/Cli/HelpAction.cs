using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Timex;

/// <summary>-V/--version 动作：输出工具名与语义化版本（conventions §1.2：tool semver）。</summary>
internal sealed class VersionAction : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        Console.WriteLine($"{JsonOut.ToolName} {JsonOut.ToolVersion}");
        return ExitCodes.Success;
    }
}

/// <summary>--help 动作：默认帮助后追加示例与退出码表（conventions §1.3：示例即契约）。</summary>
internal sealed class TimexHelpAction : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        Command command = parseResult.CommandResult.Command;
        Console.WriteLine(command.Description);
        Console.WriteLine("\n用法:");
        Console.WriteLine("  timex [options] -- COMMAND [ARGS...]");
        Console.WriteLine("  timex --completion <bash|zsh|pwsh>");
        Console.WriteLine("  timex --man");
        Console.WriteLine("\n选项:");
        // 2.0.10的HelpBuilder是internal；只用公开选项元数据，不反射私有布局API。
        var rows = command.Options.Where(option => !option.Hidden).Select(option =>
        {
            string label = string.Join(", ", option.Aliases.Prepend(option.Name)
                .OrderBy(name => name.StartsWith("--", StringComparison.Ordinal) ? 1 : 0)
                .ThenBy(name => name, StringComparer.Ordinal));
            if (option.Arity.MaximumNumberOfValues > 0 && option is not Option<bool>)
                label += $" <{option.HelpName ?? "value"}>";
            return (Label: label, option.Description);
        }).ToArray();
        int width = rows.Max(row => row.Label.Length);
        foreach (var row in rows) Console.WriteLine($"  {row.Label.PadRight(width)}  {row.Description}");
        Console.WriteLine();
        Console.WriteLine(HelpText.Extra);
        return ExitCodes.Success;
    }
}
