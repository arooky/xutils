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
    public static int Main(string[] args) => RunAsync(args).GetAwaiter().GetResult();

    private static async Task<int> RunAsync(string[] args)
    {
        int separator = Array.IndexOf(args, "--");
        bool hadSeparator = separator >= 0;
        string[] runxArgs = hadSeparator ? args[..separator] : args;
        string[] explicitCommand = hadSeparator ? args[(separator + 1)..] : [];

        var root = RootCommand.Build(explicitCommand, hadSeparator, out GlobalOptions globals, out _);

        ParseResult parseResult = root.Parse(runxArgs);
        if (parseResult.Action is RunxHelpAction or VersionAction)
        {
            return ((SynchronousCommandLineAction)parseResult.Action).Invoke(parseResult);
        }
        if (parseResult.Errors.Count > 0)
        {
            if (parseResult.CommandResult.Command.Name == "output")
            {
                var usage = RunxException.Usage("output 参数有误，请查看 runx output --help");
                bool binary = runxArgs.Any(arg => arg == "--raw" || arg.StartsWith("--raw=", StringComparison.Ordinal));
                if (!binary && parseResult.GetValue(globals.Json))
                    return RawStdout.WriteText(JsonOut.FailEnvelope(usage, "output") + "\n", usage.ExitCode);
                else
                    Console.Error.WriteLine(usage.Message);
                return usage.ExitCode;
            }
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            foreach (ParseError error in parseResult.Errors)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} {error.Message}");
            }
            return ExitCodes.Usage;
        }
        return await parseResult.InvokeAsync();
    }
}
