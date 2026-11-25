using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Text;

namespace Gitrecent;

/// <summary>
/// gitrecent 入口（conventions §14）：纯装配调度层——只做 -- 分隔、根命令构建、
/// help/version 短路与解析错误输出。命令装配见 Cli/Commands/RootCommand，执行编排见 Cli/CommandRuntime。
/// `--` 之后全部是 pathspec，不交给 System.CommandLine 当 flag（设计文档 §2.2）。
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
        catch (IOException) { ReportFailure("gitrecent: 标准流读写失败。"); return ExitCodes.ResultNo; }
        catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException))
        { ReportFailure("gitrecent: 无法完成提交查询。"); return ExitCodes.ResultNo; }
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
        int separator = Array.IndexOf(args, "--");
        string[] cliArgs = separator >= 0 ? args[..separator] : args;
        string[] dashPaths = separator >= 0 ? args[(separator + 1)..] : [];

        System.CommandLine.RootCommand root = RootCommand.Build(
            dashPaths, out GlobalOptions globals, out _);

        var responses = new ResponseFileCache();
        ParseResult parseResult = root.Parse([root.Name, .. cliArgs], responses.Configuration);
        if (parseResult.Action is GitrecentHelpAction or VersionAction)
        {
            return ((SynchronousCommandLineAction)parseResult.Action).Invoke(parseResult);
        }
        if (parseResult.Errors.Count > 0)
        {
            if (parseResult.GetValue(globals.Json))
            {
                Console.WriteLine(JsonOut.FailEnvelope(GitrecentException.Usage(
                    string.Join(Environment.NewLine, parseResult.Errors.Select(error => error.Message)))));
                return ExitCodes.Usage;
            }
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            foreach (ParseError error in parseResult.Errors)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} {error.Message}");
            }
            Console.Error.WriteLine("用 gitrecent --help 查看仓库、路径和时间筛选用法。");
            return ExitCodes.Usage;
        }
        return parseResult.Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
    }
}
