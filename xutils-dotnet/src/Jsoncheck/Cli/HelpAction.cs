using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Jsoncheck;

/// <summary>-V/--version 动作：输出工具名与语义化版本（conventions §1.2：tool semver）。</summary>
internal sealed class VersionAction : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        Console.WriteLine($"{JsonOut.ToolName} {JsonOut.ToolVersion}");
        return ExitCodes.Ok;
    }
}

/// <summary>从实际公开选项元数据生成任务帮助；不访问框架内部布局API。</summary>
internal sealed class JsoncheckHelpAction : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        Command command = parseResult.CommandResult.Command;
        Console.WriteLine(command.Description);
        Console.WriteLine("\n用法:");
        Console.WriteLine("  jsoncheck [options] [file...]");
        Console.WriteLine("  jsoncheck diff <before> <after> --structure [--pointer <pointer>]");
        Console.WriteLine("  jsoncheck --baseline <file> [--input-format json|jsonl] [--pointer <pointer>] [file...]");
        Console.WriteLine("  jsoncheck --completion <bash|zsh|pwsh>");
        Console.WriteLine("  jsoncheck --man");
        Console.WriteLine();
        Console.WriteLine(HelpText.Extra);
        Console.WriteLine("单独用 -h 查看一屏示例，--help 查看完整参考。");
        Console.WriteLine("JSONL 空行也是一条无效记录。逐行报告用 record_line 定位，整批用 --quality 检查。");
        Console.WriteLine("校验失败就停止。需要继续统计时，请交给下游同一份原始日志，避免误用校验报告。");
        Console.WriteLine("\n选项:");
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
        Console.WriteLine(HelpText.ExitCodeTable);
        return ExitCodes.Ok;
    }
}
