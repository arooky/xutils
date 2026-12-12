using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Linex;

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
internal sealed class LinexHelpAction(System.CommandLine.RootCommand root) : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        Command command = parseResult.CommandResult.Command;
        Console.WriteLine(command.Description);
        Console.WriteLine("\n用法:");
        if (command == root)
        {
            Console.WriteLine("  linex [options] [path...]");
            Console.WriteLine("  linex --completion <bash|zsh|pwsh>");
            Console.WriteLine("  linex --man");
        }
        else Console.WriteLine(command.Name == "completion" ? "  linex completion <bash|zsh|pwsh>" : "  linex man");
        if (command == root)
        {
            Console.WriteLine();
            Console.WriteLine(HelpText.Examples);
            Console.WriteLine();
            Console.WriteLine(HelpText.Extra);
        }
        Console.WriteLine("\n选项:");
        IEnumerable<Option> options = command == root ? root.Options
            : command.Options.Concat(root.Options.Where(option => option is VersionOption));
        var rows = options.Where(option => !option.Hidden).Select(option =>
        {
            string label = string.Join(", ", option.Aliases.Prepend(option.Name)
                .OrderBy(name => name.StartsWith("--", StringComparison.Ordinal) ? 1 : 0)
                .ThenBy(name => name, StringComparer.Ordinal));
            if (option.Arity.MaximumNumberOfValues > 0 && option is not Option<bool>) label += $" <{option.HelpName ?? "value"}>";
            return (Label: label, option.Description);
        }).ToArray();
        int width = rows.Max(row => row.Label.Length);
        foreach (var row in rows) Console.WriteLine($"  {row.Label.PadRight(width)}  {row.Description}");
        if (command != root)
        {
            Console.WriteLine();
            Console.WriteLine("补全和手册请单独生成，不接受 --json 或统计选项。");
            Console.WriteLine("-q/-v/--no-color保留兼容，生成内容不变。");
            Console.WriteLine("\n示例:");
            if (command.Name == "completion")
            {
                Console.WriteLine("  linex completion bash > linex-completion.bash");
                Console.WriteLine("  linex --completion pwsh > linex-completion.ps1");
            }
            else
            {
                Console.WriteLine("  linex man > linex.1");
                Console.WriteLine("  linex --man > linex.1");
            }
        }
        return ExitCodes.Ok;
    }
}
