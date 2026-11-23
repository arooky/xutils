using System.CommandLine;
using System.CommandLine.Parsing;

namespace Whichx;

/// <summary>
/// 解析层校验：全局选项组合规则（设计文档 §2.7.4）。
/// 与 CommandRuntime 分工：本类只判定合法性，不产出结果数据。
/// </summary>
internal static class CliValidation
{
    /// <summary>给常见缺值提供实际入口的用法，不将内部兼容路由作为必需命令。</summary>
    internal static int? ValidateRequiredValues(string[] args, ParseResult parsed)
    {
        // 连字符开头的合法快照值仍交给解析器；只补缺值诊断，不抢读转换失败的值。
        var flags = new HashSet<string>(StringComparer.Ordinal)
        {
            "--", "--json", "-q", "--quiet", "-v", "--verbose", "--no-color", "-0", "--zero", "-h", "--help", "-V", "--version",
        };
        foreach (Option option in parsed.CommandResult.Command.Options)
        {
            flags.Add(option.Name);
            foreach (string alias in option.Aliases) flags.Add(alias);
        }
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--") break;
            if (args[i] != "--env") continue;
            bool missing = i + 1 == args.Length
                || (parsed.Errors.Count > 0 && flags.Contains(args[i + 1]));
            if (!missing) { i++; continue; }
            string usage = parsed.CommandResult.Command.Name == "path"
                ? "whichx path --env <file>"
                : "whichx --env <file> <名称>；例如 whichx --env terminal-a.json git";
            Console.Error.WriteLine($"whichx: --env 缺少快照文件。用法：{usage}");
            return ExitCodes.Usage;
        }
        return null;
    }

    /// <summary>多值字符串参数不得把未知选项吞成名称；-- 后仍允许任意字面名称。</summary>
    internal static int? ValidateOptions(string[] args, ParseResult parsed, GlobalOptions globals)
    {
        var known = new HashSet<string>(StringComparer.Ordinal) { "--help", "-h", "--version", "-V" };
        IEnumerable<Option> options = parsed.CommandResult.Command.Options.Concat(
            new Option[] { globals.Json, globals.Quiet, globals.Verbose, globals.NoColor, globals.Zero });
        foreach (Option option in options)
        {
            known.Add(option.Name);
            foreach (string alias in option.Aliases) known.Add(alias);
        }
        for (int i = 0; i < args.Length; i++)
        {
            string token = args[i];
            if (token == "--") break;
            if (token == "-" || !token.StartsWith('-')) continue;
            string name = token.Split('=', 2)[0];
            bool valid = known.Contains(name);
            if (!valid && !token.StartsWith("--", StringComparison.Ordinal))
                valid = token.Length > 2 && token.AsSpan(1).ToArray().All(c => known.Contains("-" + c));
            if (!valid)
            {
                Console.Error.WriteLine($"whichx: 未知选项 '{token}'；用 --help 查看可用选项。");
                return ExitCodes.Usage;
            }
            if (token == "--env") i++;
        }
        return null;
    }

    /// <summary>
    /// 全局选项组合校验（在 Invoke 之前统一执行）：-0/--zero 与 --json 互斥。
    /// 返回 null 表示通过，否则返回应直接作为进程退出码的用法错误码。
    /// </summary>
    internal static int? ValidateGlobals(ParseResult parseResult, GlobalOptions globals)
    {
        if (parseResult.GetValue(globals.Zero) && parseResult.GetValue(globals.Json))
        {
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} -0/--zero 与 --json 互斥（NUL 结尾仅作用于人类轨输出）");
            return ExitCodes.Usage;
        }
        return null;
    }
}
