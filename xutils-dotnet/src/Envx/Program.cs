using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Text;
using XUtils.Cli;

namespace Envx;

/// <summary>
/// envx 入口（conventions §14）：纯装配调度层——只做根命令构建、
/// help/version 短路与解析错误输出。命令装配见 Cli/Commands/RootCommand，执行编排见 Cli/CommandRuntime。
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            // 管道/文件仍由运行层读取原始字节；只为真实Windows控制台显式配置Unicode文本输入。
            return XUtils.Cli.StandardStreams.Run(() => Run(args),
                configureInput: OperatingSystem.IsWindows() && !Console.IsInputRedirected);
        }
        catch (IOException) { ReportFailure("envx: 标准流读写失败。"); return ExitCodes.ResultNo; }
        catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException))
        { ReportFailure("envx: 无法完成环境查询。"); return ExitCodes.ResultNo; }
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

    // 进程内测试保留受控Console；只有真实CLI入口装配系统标准流。
    internal static int Run(string[] args)
    {
        System.CommandLine.RootCommand root = RootCommand.Build(out GlobalOptions globals);

        ParseResult parseResult = root.Parse(args);
        if (parseResult.Action is EnvxHelpAction or VersionAction)
        {
            return ((SynchronousCommandLineAction)parseResult.Action).Invoke(parseResult);
        }
        // 零参数选项的附带值会被解析器拆成位置名，不能把 --check=false 误当作检查 false。
        foreach (string token in args)
        {
            if (token == "--") break;
            if (token.StartsWith("--check=", StringComparison.Ordinal) || token.StartsWith("--check:", StringComparison.Ordinal)
                || token.StartsWith("--reveal=", StringComparison.Ordinal) || token.StartsWith("--reveal:", StringComparison.Ordinal)
                || token.StartsWith("--non-empty=", StringComparison.Ordinal) || token.StartsWith("--non-empty:", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("envx: --check、--non-empty 和 --reveal 不接受附带值。");
                return ExitCodes.Usage;
            }
        }
        if (parseResult.Errors.Count > 0)
        {
            if (parseResult.GetResult(globals.NamesFrom) is { Implicit: false })
            {
                // 解析器消息可能包含误传的赋值内容，清单模式只给固定用法提示。
                var error = EnvxException.Usage("请用 envx --check --names-from 文件或 -，只指定一份名称清单。");
                if (parseResult.GetResult(globals.Json) is { Implicit: false })
                    Console.WriteLine(JsonOut.FailEnvelope(error));
                else Console.Error.WriteLine($"envx: {DisplayText.Escape(error.Message)}");
                return error.ExitCode;
            }
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            foreach (ParseError error in parseResult.Errors)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} {DisplayText.Escape(error.Message)}");
            }
            Console.Error.WriteLine("用 envx --help 查看查询、配置输入和PATH拆分用法。");
            return ExitCodes.Usage;
        }
        return parseResult.Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
    }

}
