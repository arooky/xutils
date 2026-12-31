using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using XUtils.Cli;

namespace Diffline;

/// <summary>
/// diffline 入口（conventions §14）：纯装配调度层——只做根命令构建、
/// help/version 短路与解析错误输出。命令装配见 Cli/Commands/RootCommand，执行编排见 Cli/CommandRuntime。
/// </summary>
public static class Program
{
    private sealed record Prepared(System.CommandLine.RootCommand Root, GlobalOptions Globals, ParseResult Parsed, string[] Literal, string[] BindingErrors);
    public static int Main(string[] args)
    {
        try
        {
            Prepared invocation = Prepare(args);
            string? left=invocation.Parsed.GetValue((Argument<string>)invocation.Root.Arguments[0]);
            string? right=invocation.Parsed.GetValue((Argument<string>)invocation.Root.Arguments[1]);
            string[] inputs = new[] {left,right}.Where(value=>value is not null).Select(value=>value!).Concat(invocation.Literal).ToArray();
            bool input = OperatingSystem.IsWindows() && !Console.IsInputRedirected
                && invocation.Parsed.Errors.Count==0 && invocation.BindingErrors.Length==0 && invocation.Parsed.Action is not (DifflineHelpAction or VersionAction)
                && !DocumentationMode.HasOptions(invocation.Parsed,invocation.Globals)
                && inputs.Length==2 && inputs.Count(value=>value=="-")==1;
            return XUtils.Cli.StandardStreams.Run(()=>Invoke(invocation),configureInput:input);
        }
        catch (IOException) { ReportFailure("diffline: 标准流读写失败，请检查管道或重定向。"); return ExitCodes.ResultNo; }
        catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException))
        { ReportFailure("diffline: 无法完成文本比较。"); return ExitCodes.ResultNo; }
    }
    private static void ReportFailure(string message)
    {
        try
        {
            if (Console.IsErrorRedirected)
            {
                using Stream error = Console.OpenStandardError(); error.Write(System.Text.Encoding.UTF8.GetBytes(message + "\n"));
            }
            else Console.Error.WriteLine(message);
        }
        catch (IOException) { }
    }

    internal static int Run(string[] args) => Invoke(Prepare(args));
    private static Prepared Prepare(string[] args)
    {
        int separator=Array.IndexOf(args,"--");
        string[] cli=separator<0?args:args[..separator];
        string[] literal=separator<0?[]:args[(separator+1)..];
        System.CommandLine.RootCommand root=RootCommand.Build(out GlobalOptions globals,literal);
        var policy=new ParserInputPolicy(root,cli);
        // Main 的 argv 不含可执行名；显式根标识避免同名首路径被解析器吞掉。
        ParseResult parsed=root.Parse([root.Name,..cli],policy.Configuration);
        return new(root,globals,parsed,literal,policy.Errors.ToArray());
    }
    private static int Invoke(Prepared invocation)
    {
        ParseResult parseResult=invocation.Parsed;
        GlobalOptions globals=invocation.Globals;
        if (parseResult.Action is DifflineHelpAction or VersionAction)
        {
            return ((SynchronousCommandLineAction)parseResult.Action).Invoke(parseResult);
        }
        if (parseResult.Errors.Count > 0 || invocation.BindingErrors.Length>0)
        {
            string[] errors=invocation.BindingErrors.Concat(parseResult.Errors.Select(error=>error.Message)).ToArray();
            if (parseResult.GetValue(globals.Json) && !DocumentationMode.HasOptions(parseResult,globals))
            {
                Console.WriteLine(JsonOut.FailEnvelope(DifflineException.Usage(string.Join("; ",errors))));
                return ExitCodes.Usage;
            }
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            foreach (string error in errors) Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} {DisplayText.Escape(error)}");
            Console.Error.WriteLine(parseResult.GetResult(globals.Completion) is OptionResult { IdentifierTokenCount:>0,Tokens.Count:0 }
                ? "--completion后需要shell名称，例如 diffline --completion bash。"
                : "请明确给出左右两个文本；例如 diffline before.txt after.txt。用 diffline --help 查看用法。");
            return ExitCodes.Usage;
        }
        return parseResult.Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
    }
}
