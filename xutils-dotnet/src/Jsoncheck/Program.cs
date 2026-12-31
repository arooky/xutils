using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Text;
using XUtils.Cli;

namespace Jsoncheck;

/// <summary>
/// jsoncheck 入口（conventions §14）：纯装配调度层——只做根命令构建、
/// help/version 短路与解析错误输出。命令装配见 Cli/Commands/RootCommand，执行编排见 Cli/CommandRuntime。
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            return XUtils.Cli.StandardStreams.Run(() => Run(args),
                configureInput: OperatingSystem.IsWindows() && !Console.IsInputRedirected);
        }
        catch (IOException) { ReportFailure("jsoncheck: 标准流读写失败。"); return ExitCodes.ResultNo; }
        catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException))
        { ReportFailure("jsoncheck: 无法完成JSON检查。"); return ExitCodes.ResultNo; }
    }

    private static void ReportFailure(string message)
    {
        try
        {
            if (Console.IsErrorRedirected)
            {
                using Stream error = Console.OpenStandardError();
                error.Write(Encoding.UTF8.GetBytes(message + "\n"));
            }
            else Console.Error.WriteLine(message);
        }
        catch (IOException) { }
    }

    // 进程内测试保留注入的Console；只有真实入口装配系统标准流。
    internal static int Run(string[] args)
    {
        if (args is ["-h"] or ["-h", "--no-color"] or ["--no-color", "-h"])
        {
            Console.WriteLine(HelpText.Short);
            return ExitCodes.Ok;
        }

        int separator = Array.IndexOf(args, "--");
        string[] options = separator < 0 ? args : args[..separator];
        string[] literalFiles = separator < 0 ? [] : args[(separator + 1)..];
        System.CommandLine.RootCommand root = RootCommand.Build(out GlobalOptions globals, literalFiles);

        // Main 的 argv 不含命令名；显式根标识避免同名首路径被解析器吞掉。
        var responses = new ResponseFileCache();
        ParseResult parseResult = root.Parse([root.Name, .. options], responses.Configuration);
        if (parseResult.Action is JsoncheckHelpAction or VersionAction)
        {
            return ((SynchronousCommandLineAction)parseResult.Action).Invoke(parseResult);
        }
        // 必填值缺失时，解析器可能吞掉相邻选项，或把空赋值后的业务文件当成规则。
        if (parseResult.GetResult(globals.Rules) is { Implicit: false } rules
            && (rules.Tokens.Any(t => t.Value.StartsWith('-')) || options.Any(t => t is "--rules=" or "--rules:")))
        {
            bool json = parseResult.GetValue(globals.Json) || rules.Tokens.Any(t => t.Value == "--json");
            return CommandRuntime.QualityFailure(json, "usage", ExitCodes.Usage);
        }
        if (CommandRuntime.QualityRequested(parseResult, globals) && (parseResult.Errors.Count > 0
            || parseResult.GetResult(globals.ExpectType) is { IdentifierTokenCount: > 1 }))
            return CommandRuntime.QualityFailure(parseResult.GetValue(globals.Json), "usage", ExitCodes.Usage);
        if (parseResult.Errors.Count > 0)
        {
            if (parseResult.GetValue(globals.Json))
            {
                var usage = JsoncheckException.Usage(
                    string.Join(Environment.NewLine, parseResult.Errors.Select(error => error.Message)));
                Console.WriteLine(BaselineCommand.Requested(parseResult, globals) ? JsonOut.Baseline(null, null, null, usage)
                    : DiffCommand.Requested(parseResult, globals)
                    ? JsonOut.Diff(null, usage) : JsonOut.FailEnvelope(usage));
                return ExitCodes.Usage;
            }
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            foreach (ParseError error in parseResult.Errors)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} {DisplayText.Escape(error.Message)}");
            }
            Console.Error.WriteLine("用 jsoncheck --help 查看文件、标准输入和JSONL检查用法。");
            return ExitCodes.Usage;
        }
        return parseResult.Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
    }
}
