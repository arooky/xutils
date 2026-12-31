using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Text;
using XUtils.Cli;

namespace Gitwhy;

/// <summary>
/// gitwhy 入口（conventions §14）：纯装配调度层——只做 -- 分隔、根命令构建、
/// help/version 短路与解析错误输出。命令装配见 Cli/Commands/RootCommand，执行编排见 Cli/CommandRuntime。
/// `--` 之后仅接收一个字面路径，不展开响应文件或解释选项。
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        GitProcess.ResetInterruptState();
        ConsoleCancelEventHandler interrupt = (_, _) => GitProcess.InterruptActive();
        Console.CancelKeyPress += interrupt;
        try { return XUtils.Cli.StandardStreams.Run(() => Run(args)); }
        catch (OperationCanceledException) when (GitProcess.WasInterrupted)
        {
            // 事件处理器清理Git后保留默认信号终止；不抢先返回1改变既有SIGINT/Windows CtrlC类别。
            Thread.Sleep(Timeout.Infinite);
            return ExitCodes.ResultNo;
        }
        catch (IOException) { ReportFailure("gitwhy: 标准流读写失败。"); return ExitCodes.ResultNo; }
        catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException))
        { ReportFailure("gitwhy: 无法完成提交查询。"); return ExitCodes.ResultNo; }
        finally { Console.CancelKeyPress -= interrupt; }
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

    internal static int Run(string[] args)
    {
        var inputErrors = new List<string>();
        args = new ResponseFileCache().ExpandArguments(args, inputErrors);
        int separator = Array.IndexOf(args, "--");
        string[] cliArgs = separator >= 0 ? args[..separator] : args;
        string[] dashPaths = separator >= 0 ? args[(separator + 1)..] : [];

        System.CommandLine.RootCommand root = RootCommand.Build(out GlobalOptions globals, dashPaths);

        string[] normalized = CommandRuntime.NormalizeHistoryArgs(cliArgs);
        var policy = new ParserInputPolicy(root, normalized);
        ParseResult parseResult = root.Parse([root.Name, .. normalized], policy.Configuration);
        if (parseResult.Action is GitwhyHelpAction or VersionAction)
        {
            return ((SynchronousCommandLineAction)parseResult.Action).Invoke(parseResult);
        }
        if (parseResult.Errors.Count > 0 || policy.Errors.Count > 0 || inputErrors.Count > 0)
        {
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            foreach (string error in parseResult.Errors.Select(error => error.Message).Concat(policy.Errors).Concat(inputErrors).Distinct())
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} {DisplayText.Escape(error)}");
            }
            Console.Error.WriteLine("用 gitwhy --help 查看路径和行历史查询用法。");
            return ExitCodes.Usage;
        }
        return parseResult.Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
    }
}
