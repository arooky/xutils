using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Text;

namespace Envx;

/// <summary>
/// envx 入口（conventions §14）：纯装配调度层——只做根命令构建、
/// help/version 短路与解析错误输出。命令装配见 Cli/Commands/RootCommand，执行编排见 Cli/CommandRuntime。
/// </summary>
public static class Program
{
    /// <summary>无 BOM 的 UTF-8。控制台代码页不得改写变量值里的中文。</summary>
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static int Main(string[] args)
    {
        UseUtf8Console();
        System.CommandLine.RootCommand root = RootCommand.Build(out GlobalOptions globals);

        ParseResult parseResult = root.Parse(args);
        if (parseResult.Action is EnvxHelpAction or VersionAction)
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

    /// <summary>标准流按 UTF-8 写出。个别重定向句柄拒绝切换时保持宿主编码，不因此失败。</summary>
    private static void UseUtf8Console()
    {
        try
        {
            Console.InputEncoding = Utf8NoBom;
            Console.OutputEncoding = Utf8NoBom;
        }
        catch (IOException)
        {
        }
    }
}
