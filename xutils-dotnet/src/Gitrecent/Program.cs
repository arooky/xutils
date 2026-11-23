using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Gitrecent;

/// <summary>
/// gitrecent 入口（conventions §14）：纯装配调度层——只做 -- 分隔、根命令构建、
/// help/version 短路与解析错误输出。命令装配见 Cli/Commands/RootCommand，执行编排见 Cli/CommandRuntime。
/// `--` 之后全部是 pathspec，不交给 System.CommandLine 当 flag（设计文档 §2.2）。
/// </summary>
public static class Program
{
    public static int Main(string[] args) => ConsoleMode.RunUtf8Output(() => Run(args));

    internal static int Run(string[] args)
    {
        int separator = Array.IndexOf(args, "--");
        string[] cliArgs = separator >= 0 ? args[..separator] : args;
        string[] dashPaths = separator >= 0 ? args[(separator + 1)..] : [];

        System.CommandLine.RootCommand root = RootCommand.Build(
            dashPaths, out GlobalOptions globals, out _);

        ParseResult parseResult = root.Parse(cliArgs);
        if (parseResult.Action is GitrecentHelpAction or VersionAction)
        {
            return ((SynchronousCommandLineAction)parseResult.Action).Invoke(parseResult);
        }
        if (parseResult.Errors.Count > 0)
        {
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            foreach (ParseError error in parseResult.Errors)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} {error.Message}");
            }
            return ExitCodes.Usage;
        }
        return parseResult.Invoke();
    }
}
