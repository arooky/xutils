using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Text;
namespace Linex;

public static class Program
{
    private sealed record Prepared(System.CommandLine.RootCommand Root, GlobalOptions Globals, ParseResult Parsed, string[] LiteralPaths, bool LegacyArtifact);
    public static int Main(string[] args)
    {
        try
        {
            Prepared invocation = Prepare(args);
            // 用实际解析结果判断stdin消费，不把选项值中的-或响应文件展开后的参数猜成原始位置。
            bool input = OperatingSystem.IsWindows() && !Console.IsInputRedirected
                && invocation.Parsed.Errors.Count == 0
                && invocation.Parsed.Action is not (LinexHelpAction or VersionAction)
                && invocation.Parsed.CommandResult.Command == invocation.Root
                && !DocumentationMode.HasOptions(invocation.Parsed, invocation.Globals)
                && ((invocation.Parsed.GetValue((Argument<string[]>)invocation.Root.Arguments[0]) ?? []).Contains("-")
                    || invocation.LiteralPaths.Contains("-")
                    || invocation.Parsed.GetValue(invocation.Globals.Files0From) == "-");
            return XUtils.Cli.StandardStreams.Run(() => Invoke(invocation), configureInput: input);
        }
        catch (IOException) { ReportFailure("linex: 标准流读写失败，请检查管道或重定向。"); return ExitCodes.ResultNo; }
        catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException))
        { ReportFailure("linex: 无法完成文本统计。"); return ExitCodes.ResultNo; }
    }
    private static void ReportFailure(string message)
    {
        try
        {
            if (Console.IsErrorRedirected)
            {
                using Stream error = Console.OpenStandardError(); error.Write(Encoding.UTF8.GetBytes(message + "\n"));
            }
            else Console.Error.WriteLine(message);
        }
        catch (IOException) { }
    }
    internal static int Run(string[] args) => Invoke(Prepare(args));
    private static Prepared Prepare(string[] args)
    {
        int separator = Array.IndexOf(args, "--");
        string[] cli = separator < 0 ? args : args[..separator];
        string[] literal = separator < 0 ? [] : args[(separator + 1)..];
        bool artifact = ArtifactArgs.IsArtifact(args);
        // 兼容裸工件命令的--仍交给框架处理；统计入口物理--后路径不再经历响应展开或flag检查。
        var root = RootCommand.Build(out GlobalOptions globals, artifact, args, artifact ? [] : literal);
        var responses = new ResponseFileCache();
        return new Prepared(root, globals, root.Parse([root.Name, .. (artifact ? args : cli)], responses.Configuration), artifact ? [] : literal, artifact);
    }
    private static int Invoke(Prepared invocation)
    {
        ParseResult parsed = invocation.Parsed;
        GlobalOptions globals = invocation.Globals;
        if (parsed.Action is LinexHelpAction or VersionAction)
            return ((SynchronousCommandLineAction)parsed.Action).Invoke(parsed);
        if (parsed.Errors.Count > 0)
        {
            if (parsed.GetValue(globals.Json) && !invocation.LegacyArtifact && !DocumentationMode.HasOptions(parsed, globals))
            {
                Console.WriteLine(JsonOut.FailEnvelope(LinexException.Usage(string.Join(Environment.NewLine, parsed.Errors.Select(error => error.Message)))));
                return ExitCodes.Usage;
            }
            bool color = ConsoleMode.StderrColorEnabled(parsed.GetValue(globals.NoColor));
            foreach (ParseError error in parsed.Errors) Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} {error.Message}");
            string recovery = parsed.GetResult(globals.Completion) is OptionResult { IdentifierTokenCount: > 0, Tokens.Count: 0 }
                ? "--completion后需要shell名称，例如 linex --completion bash。"
                : parsed.GetResult(globals.LongerThan) is OptionResult { IdentifierTokenCount: > 0, Tokens.Count: 0 }
                ? "--longer-than后需要非负整数，例如 linex --longer-than 80 notes.txt。"
                : parsed.GetResult(globals.Extensions) is OptionResult extensions && extensions.IdentifierTokenCount > extensions.Tokens.Count
                ? "每个--extensions/-e后需要一个扩展名列表，例如 -e cs,md。"
                : "用 linex --help 查看文件、目录、标准输入和筛选用法。";
            Console.Error.WriteLine(recovery);
            return ExitCodes.Usage;
        }
        return parsed.Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
    }
}
