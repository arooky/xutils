using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Runx;

/// <summary>
/// runx 入口（conventions §14）：纯装配调度层——只做 -- 分隔解析、根命令构建、
/// help/version 短路与解析错误输出。命令装配见 Cli/Commands/RootCommand，
/// 执行编排见 Cli/CommandRuntime，离线查看见 Cli/ShowRuntime。
/// 被执行命令一律以 -- 分隔传入。show 不使用 --，因此不会走进执行路径。
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            return XUtils.Cli.StandardStreams.RunAsync(() => RunAsync(args)).GetAwaiter().GetResult();
        }
        catch (IOException)
        {
            ReportFailure("runx: 标准流读写失败。");
            return ExitCodes.ResultNo;
        }
        catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException))
        {
            ReportFailure("runx: 无法完成命令或记录处理。");
            return ExitCodes.ResultNo;
        }
    }

    internal static int Run(string[] args) => RunAsync(args).GetAwaiter().GetResult();

    private static void ReportFailure(string message)
    {
        try
        {
            if (Console.IsErrorRedirected)
            {
                using Stream error = Console.OpenStandardError();
                error.Write(System.Text.Encoding.UTF8.GetBytes(message + "\n"));
            }
            else
            {
                Console.Error.WriteLine(message);
            }
        }
        catch (IOException) { }
    }

    private static async Task<int> RunAsync(string[] args)
    {
        // 只处理独立的根短帮助。子命令、响应文件及 -- 后的参数仍按原规则解析。
        if (args is ["-h"] or ["-h", "--no-color"] or ["--no-color", "-h"])
        {
            Console.WriteLine(HelpText.Quick);
            return ExitCodes.Ok;
        }

        int separator = Array.IndexOf(args, "--");
        bool hadSeparator = separator >= 0;
        string[] runxArgs = hadSeparator ? args[..separator] : args;
        string[] explicitCommand = hadSeparator ? args[(separator + 1)..] : [];

        var root = RootCommand.Build(explicitCommand, hadSeparator, out GlobalOptions globals, out _);

        var responses = new ResponseFileCache();
        ParseResult parseResult = root.Parse([root.Name, .. runxArgs], responses.Configuration);
        if (parseResult.Action is RunxHelpAction or VersionAction)
        {
            return ((SynchronousCommandLineAction)parseResult.Action).Invoke(parseResult);
        }
        if (parseResult.CommandResult.Command != root && root.Options
            .Where(option => option.Name is "--completion" or "--man")
            .Any(option => parseResult.GetResult(option) is { Implicit: false }))
        {
            Console.Error.WriteLine("补全和手册请单独使用，如 runx --man。");
            return ExitCodes.Usage;
        }
        if (parseResult.Errors.Count > 0)
        {
            if (parseResult.CommandResult.Command.Name == "compare")
                return CompareCommand.Usage(parseResult.GetValue(globals.Json));
            if (parseResult.CommandResult.Command.Name == "output")
            {
                var usage = RunxException.Usage("output 参数有误，请查看 runx output --help");
                bool binary = parseResult.CommandResult.Command.Options
                    .Where(option => option.Name == "--raw")
                    .Any(option => parseResult.GetResult(option) is { Implicit: false });
                if (!binary && parseResult.GetValue(globals.Json))
                {
                    return RawStdout.WriteText(JsonOut.FailEnvelope(usage, "output") + "\n", usage.ExitCode);
                }
                else
                {
                    Console.Error.WriteLine(usage.Message);
                }
                return usage.ExitCode;
            }
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            if (parseResult.GetResult(globals.Json) is not { Implicit: false })
            {
                string help = parseResult.CommandResult.Command.Name == "show" ? "runx show --help" : "runx --help";
                string hint = parseResult.CommandResult.Command.Name == "show"
                    ? "在 show 后指定记录目录，例如 runx show runx-out。"
                    : "把程序和它的参数放在 -- 后，例如 runx -- runx --version。";
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} 参数有误。{hint}请运行 {help} 查看可用选项和示例。");
            }
            foreach (ParseError error in parseResult.Errors)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} {error.Message}");
            }
            return ExitCodes.Usage;
        }
        return await parseResult.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
    }
}
