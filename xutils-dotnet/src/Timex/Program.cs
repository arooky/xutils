using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Text;

namespace Timex;

/// <summary>
/// timex 入口（conventions §14）：纯装配调度层——只做 -- 分隔解析、根命令构建、
/// help/version 短路与解析错误输出。命令装配见 Cli/Commands/RootCommand，执行编排见 Cli/CommandRuntime。
/// 被计时命令一律以 -- 分隔传入，timex 不解释其内容、不经 shell 转发（conventions §1.1）。
/// </summary>
internal static class Program
{
    internal static int Main(string[] args)
    {
        try { return XUtils.Cli.StandardStreams.Run(() => Run(args)); }
        catch (IOException) { ReportFailure("timex: 标准流读写失败。"); return ExitCodes.Failure; }
        catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException))
        { ReportFailure("timex: 无法完成命令计时。"); return ExitCodes.Failure; }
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

    internal static int Run(string[] args) => RunAsync(args).GetAwaiter().GetResult();

    private static async Task<int> RunAsync(string[] args)
    {
        // ---- -- 分隔符（conventions §1.1：传递外部命令一律用 --）----
        // 其后的 token 在进入解析器前就被摘出，因此无论是 --json 还是 -q 都原样归被计时命令，
        // 且 token 顺序与用户书写顺序一致（不依赖解析器对未匹配 token 的收集顺序）。
        int separator = Array.IndexOf(args, "--");
        string[] timexArgs = separator < 0 ? args : args[..separator];
        string[] explicitCommand = separator < 0 ? [] : args[(separator + 1)..];

        // 装配完整根命令（RootCommand 为本命名空间的装配器，与 System.CommandLine.RootCommand 同名）
        var root = RootCommand.Build(explicitCommand, out GlobalOptions globals);
        // 明确提供根标识，防止首个用户参数与程序同名时被解析器吞掉。
        ParseResult parseResult = root.Parse([root.Name, .. timexArgs]);
        if (separator < 0 && parseResult.UnmatchedTokens.Count > 0)
        {
            // 省略分隔符时，git --version 等不得触发 timex 自己的版本或帮助。
            string item = parseResult.UnmatchedTokens[0];
            string problem = item.StartsWith('-') ? $"未知选项 '{item}'" : "缺少命令分隔符";
            return CommandRuntime.Fail(RunContext.From(parseResult, globals), "usage_error",
                $"{problem}，请使用 timex [options] -- COMMAND [ARGS...]。", ExitCodes.Usage);
        }
        // --help / -V 即使伴随解析错误也应生效，与内置 HelpAction 的 ClearsParseErrors 语义一致
        // （该属性对自定义动作不可设置，故在此手动短路）
        if (parseResult.Action is TimexHelpAction or VersionAction)
        {
            return ((SynchronousCommandLineAction)parseResult.Action).Invoke(parseResult);
        }
        if (parseResult.Errors.Count > 0)
        {
            if (parseResult.GetValue(globals.Json))
            {
                return CommandRuntime.Fail(RunContext.From(parseResult, globals), "usage_error",
                    string.Join(Environment.NewLine, parseResult.Errors.Select(error => error.Message)), ExitCodes.Usage);
            }
            // 解析错误路径同样尊重 --no-color（颜色顺序：--no-color > NO_COLOR > 非 TTY，与运行期异常路径一致）
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            foreach (ParseError error in parseResult.Errors)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} {error.Message}");
            }
            Console.Error.WriteLine("用 timex --help 查看计时用法；被测命令及其参数请放在 -- 后。");
            return ExitCodes.Usage;
        }
        return await parseResult.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
    }
}
