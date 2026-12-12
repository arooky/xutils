using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Pathx;

/// <summary>
/// pathx 入口：仅负责命令树装配、解析错误输出与全局校验调度（设计文档 §2）。
/// 分层：Core/ 纯函数核心、Output/ 输出模型与序列化、Docs/ 文档工件、
/// Cli/ 运行支撑（全局选项、运行上下文、命令骨架、校验）、Cli/Commands/ 单命令装配。
/// 18 个子命令：normalize / absolute / relative / split（v0.1）、
/// isabs / same / resolve / convert / uri / quote（v0.2）、basename / completion（v0.3）、
/// man（v0.4）、join（v0.5）、dirname / is-under（v0.6）、commonpath（v0.7）、
/// change-extension（v0.8）。
/// 全局 --as / --json / -q / -v / --no-color / -0 / --read0 的定义见 GlobalOptions。
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            bool redirected = Console.IsInputRedirected;
            return XUtils.Cli.StandardStreams.Run(() => Run(args, redirected), configureInput: !redirected);
        }
        catch (IOException)
        {
            // 已输出部分内容不能回滚；流失败是一般失败，不能冒称成功或输出半份JSON。
            ReportFailure("pathx: 标准流读写失败。");
            return ExitCodes.ResultNo;
        }
        catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException))
        {
            // 保持调用期一般失败的退出码；不把内部调用栈写入用户的结果或错误通道。
            ReportFailure("pathx: 无法完成路径操作。");
            return ExitCodes.ResultNo;
        }
    }

    private static void ReportFailure(string message)
    {
        try
        {
            if (Console.IsErrorRedirected)
            {
                using Stream error = Console.OpenStandardError();
                error.Write(System.Text.Encoding.UTF8.GetBytes(message + "\n"));
            }
            else Console.Error.WriteLine(message);
        }
        catch (IOException) { }
    }

    /// <summary>共用解析执行入口；进程内测试保留受控 Console，不重新打开真实标准流。</summary>
    internal static int Run(string[] args) => Run(args, false);

    private static int Run(string[] args, bool redirected)
    {
        RootCommand root = BuildRootCommand(out GlobalOptions globals, redirected);

        ParseResult parseResult = root.Parse(args);
        // --help / -V 即使伴随解析错误（如缺少必需参数）也应生效，
        // 与内置 HelpAction 的 ClearsParseErrors 语义一致（该属性对自定义动作不可设置，故在此手动短路）
        if (parseResult.Action is PathxHelpAction or VersionAction)
        {
            return ((SynchronousCommandLineAction)parseResult.Action).Invoke(parseResult);
        }
        if (parseResult.Errors.Count > 0)
        {
            // 解析错误路径同样尊重 --no-color（颜色顺序：--no-color > NO_COLOR > 非 TTY，与运行期异常路径一致）
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            foreach (ParseError error in parseResult.Errors)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} {error.Message}");
            }
            string command = parseResult.CommandResult.Command is RootCommand ? "" : parseResult.CommandResult.Command.Name + " ";
            Console.Error.WriteLine($"用 pathx {command}--help 查看参数与例子。");
            return ExitCodes.Usage;
        }
        // 全局选项组合校验（-0×--json 互斥、--read0 仅批处理）统一在解析层完成（§2.1/§2.6）
        if (CliValidation.ValidateGlobals(parseResult, globals) is int usageExit)
        {
            return usageExit;
        }
        // 流异常必须由最外层统一处理。默认处理器会先输出英文调用栈并继续释放时再次失败。
        return parseResult.Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
    }

    /// <summary>装配完整命令树（供 Main 与命令面守护测试 CompletionGuardTests 共用）。</summary>
    internal static RootCommand BuildRootCommand() => BuildRootCommand(out _);

    private static RootCommand BuildRootCommand(out GlobalOptions globals, bool redirected = false)
    {
        var root = new RootCommand("整理路径、拆分文件名、比较或转换路径。默认不访问文件系统。");
        globals = GlobalOptions.AttachTo(root) with { Redirected = redirected };

        // 新增子命令的维护约定（联动修改面，缺一项即出现行为、文档与守护测试不一致）：
        // 1) 此处注册 XxxCommand.Build(globals)；
        // 2) 命令类内的 Examples 常量（--help 示例）；
        // 3) Output/Results.cs 新增结果类型，并在 Output/JsonOut.cs 的 PathxJsonContext 上补 JsonSerializable 注册（AOT 序列化必须）；
        // 4) Docs/HelpText、Docs/CompletionScripts、Docs/ManPage 三处文档工件同步；
        // 5) CompletionGuardTests / ManGuardTests 命令面守护与 CliTests golden 用例同步；
        // 6) 若支持 stdin 批处理，同步扩展 CliValidation.Read0Applicable 白名单。
        root.Subcommands.Add(NormalizeCommand.Build(globals));
        root.Subcommands.Add(AbsoluteCommand.Build(globals));
        root.Subcommands.Add(RelativeCommand.Build(globals));
        root.Subcommands.Add(SplitCommand.Build(globals));
        root.Subcommands.Add(IsAbsCommand.Build(globals));
        root.Subcommands.Add(SameCommand.Build(globals));
        root.Subcommands.Add(ResolveCommand.Build(globals));
        root.Subcommands.Add(ConvertCommand.Build(globals));
        root.Subcommands.Add(UriCommand.Build(globals));
        root.Subcommands.Add(QuoteCommand.Build(globals));
        root.Subcommands.Add(BasenameCommand.Build(globals));
        root.Subcommands.Add(JoinCommand.Build(globals));
        root.Subcommands.Add(DirnameCommand.Build(globals));
        root.Subcommands.Add(IsUnderCommand.Build(globals));
        root.Subcommands.Add(CommonPathCommand.Build(globals));
        root.Subcommands.Add(ChangeExtensionCommand.Build(globals));
        root.Subcommands.Add(CompletionCommand.Build(globals));
        root.Subcommands.Add(ManCommand.Build(globals));

        // -V/--version：输出 `pathx <JsonOut.ToolVersion>`（conventions §1.2：<tool> <semver>）
        // 版本串不在此处硬编码：System.CommandLine 的 VersionOption 自带文案会与 ToolVersion 漂移，
        // 故移除内置选项、改由下方自建的版本选项接管（与 --json envelope 的 version 字段同源）。
        for (int i = root.Options.Count - 1; i >= 0; i--)
        {
            if (root.Options[i] is VersionOption)
            {
                root.Options.RemoveAt(i);
            }
        }
        root.Options.Add(new VersionOption("--version", "-V") { Action = new VersionAction(), Description = "查看版本" });

        // --help：根帮助先列示例，子命令按需说明判断结果（conventions §1.3 / §2）
        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Description = "查看用法和示例";
        helpOption.Action = new PathxHelpAction((HelpAction)helpOption.Action!, root);

        // 裸调用（无子命令）视为用法错误 → 2
        root.SetAction(parseResult =>
        {
            Console.Error.WriteLine(
                "pathx: 缺少子命令；例如 pathx normalize ./a/../b；用 --help 按任务选择操作");
            return ExitCodes.Usage;
        });

        return root;
    }
}
