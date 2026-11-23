using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Gitwhy;

/// <summary>
/// gitwhy 入口（conventions §14）：纯装配调度层——只做根命令构建、
/// help/version 短路与解析错误输出。命令装配见 Cli/Commands/RootCommand，执行编排见 Cli/CommandRuntime。
/// </summary>
public static class Program
{
    public static int Main(string[] args) => ConsoleMode.RunUtf8Output(() => Run(args));

    internal static int Run(string[] args)
    {
        System.CommandLine.RootCommand root = RootCommand.Build(out GlobalOptions globals);

        ParseResult parseResult = root.Parse(CommandRuntime.NormalizeHistoryArgs(args));
        if (parseResult.Action is GitwhyHelpAction or VersionAction)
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
