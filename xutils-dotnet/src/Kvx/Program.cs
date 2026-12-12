using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Text;

namespace Kvx;

/// <summary>
/// kvx 入口（conventions §14）：纯装配调度层——只做根命令构建、
/// help/version 短路与解析错误输出。命令装配见 Cli/Commands，执行编排见 Cli/CommandRuntime。
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            return XUtils.Cli.StandardStreams.Run(() => Run(args),
                configureInput: OperatingSystem.IsWindows() && !Console.IsInputRedirected);
        }
        catch (IOException) { ReportFailure(); return ExitCodes.ResultNo; }
        catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException))
        { ReportFailure(); return ExitCodes.ResultNo; }
    }

    private static void ReportFailure()
    {
        try
        {
            const string message = "kvx: 标准流读写失败。\n";
            if (Console.IsErrorRedirected)
            {
                using Stream error = Console.OpenStandardError();
                error.Write(Encoding.UTF8.GetBytes(message));
            }
            else Console.Error.Write(message);
        }
        catch (IOException) { }
    }

    internal static int Run(string[] args)
    {
        System.CommandLine.RootCommand root = BuildRootCommand(out GlobalOptions globals);

        var policy = new ParserInputPolicy(root, args);
        ParseResult parseResult = root.Parse([root.Name, .. policy.Arguments], policy.Configuration);
        if (parseResult.Action is KvxHelpAction or VersionAction)
        {
            return ((SynchronousCommandLineAction)parseResult.Action).Invoke(parseResult);
        }

        if (parseResult.Errors.Count > 0 || policy.Errors.Count > 0)
        {
            // 官方解析器的错误可能包含路径或未知参数原文，检查报告只给用法提示。
            if (parseResult.CommandResult.Command.Name == "check")
                return CommandRuntime.Fail(RunContext.From(parseResult, globals), "check",
                    KvxException.Usage("请检查目标文件、--template 或 --rules 及其选项，详见 kvx check --help。"));
            if (parseResult.GetValue(globals.Json))
            {
                Console.WriteLine(JsonOut.Envelope(parseResult.CommandResult.Command.Name, result: null,
                    KvxException.Usage(string.Join(Environment.NewLine, parseResult.Errors.Select(e => e.Message).Concat(policy.Errors)))));
                return ExitCodes.Usage;
            }
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            foreach (ParseError error in parseResult.Errors)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} {error.Message}");
            }

            foreach (string error in policy.Errors) Console.Error.WriteLine($"kvx: {error}");
            Console.Error.WriteLine("用 kvx --help 查看读取、检查和比较配置的用法。");
            return ExitCodes.Usage;
        }

        return parseResult.Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
    }

    /// <summary>装配完整命令树（供 Main 与测试共用）。</summary>
    internal static System.CommandLine.RootCommand BuildRootCommand() => BuildRootCommand(out _);

    private static System.CommandLine.RootCommand BuildRootCommand(out GlobalOptions globals)
    {
        var root = new System.CommandLine.RootCommand(
            "读取、检查和比较配置文件，支持env、INI及有限TOML/YAML。")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        globals = GlobalOptions.AttachTo(root);

        // 新增子命令的维护约定（联动修改面，缺一项即出现行为、文档与测试不一致）：
        // 1) 此处注册 XxxCommand.Build(globals)；
        // 2) 命令类内的 Examples 常量（--help 示例）；
        // 3) 数据命令：Output/Results.cs 新增结果类型，并在 Output/JsonOut.cs 的 KvxJsonContext 上补 JsonSerializable 注册；
        //    工件命令（completion / man）不新增 Output 类型，传入 --json 直接拒绝；
        // 4) Docs/HelpText、Docs/CompletionScripts、Docs/ManPage 三处文档工件同步；
        // 5) CompletionGuardTests / ManGuardTests 与命令级 golden 测试同步。
        root.Subcommands.Add(InspectCommand.Build(globals));
        root.Subcommands.Add(GetCommand.Build(globals));
        root.Subcommands.Add(DiffCommand.Build(globals));
        root.Subcommands.Add(CheckCommand.Build(globals));
        root.Subcommands.Add(CompletionCommand.Build(globals));
        root.Subcommands.Add(ManCommand.Build(globals));

        for (int i = root.Options.Count - 1; i >= 0; i--)
        {
            if (root.Options[i] is VersionOption)
            {
                root.Options.RemoveAt(i);
            }
        }

        root.Options.Add(new VersionOption("--version", "-V") { Action = new VersionAction(), Description = "查看版本" });

        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Description = "查看用法和示例";
        helpOption.Action = new KvxHelpAction();

        root.SetAction(_ =>
        {
            Console.Error.WriteLine("kvx: 缺少子命令（inspect / get / diff / check / completion / man），用 --help 查看用法");
            return ExitCodes.Usage;
        });

        return root;
    }
}
