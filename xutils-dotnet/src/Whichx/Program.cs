using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Whichx;

/// <summary>
/// whichx 入口：仅负责命令树装配、解析错误输出与环境捕获调度（设计文档 §2）。
/// 分层：Core/ 纯函数核心、Output/ 输出模型与序列化、Docs/ 文档工件、
/// Cli/ 运行支撑（全局选项、运行上下文、命令骨架、环境快照）、Cli/Commands/ 单命令装配。
/// 2 个子命令：resolve（含 stdin 批处理、--trace / --probe-version / --all）与
/// path（--missing / --duplicates，人类轨按严重性分组），均支持 --env 环境快照替换；
/// 全局 --json / -q / -v / --no-color，双轨输出。只读查询，无 --dry-run（设计文档 §2.1）。
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        // ---- 进程启动时读取一次环境（设计文档 §9：不逐查询重读；核心纯函数由此注入） ----
        ToolEnvironment env = ToolEnvironment.Capture();

        var root = new RootCommand("whichx — 回答\"输入一个命令名，系统究竟会执行哪个文件\"，并诊断 PATH 健康度（只读查询，绝不修改 PATH、绝不执行目标命令）");
        GlobalOptions globals = GlobalOptions.AttachTo(root);
        root.Subcommands.Add(ResolveCommand.Build(globals, env));
        root.Subcommands.Add(PathCommand.Build(globals, env));

        // -V/--version：输出 "whichx 0.1.0"（conventions §1.2：<tool> <semver>）
        for (int i = root.Options.Count - 1; i >= 0; i--)
        {
            if (root.Options[i] is VersionOption)
            {
                root.Options.RemoveAt(i);
            }
        }
        root.Options.Add(new VersionOption("--version", "-V") { Action = new VersionAction() });

        // --help：默认帮助后追加示例与退出码表（conventions §1.3 / §2）
        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Action = new WhichxHelpAction((HelpAction)helpOption.Action!);

        // 裸调用（无子命令）视为用法错误 → 2
        root.SetAction(parseResult =>
        {
            Console.Error.WriteLine("whichx: 缺少子命令（resolve / path），用 --help 查看用法");
            return ExitCodes.Usage;
        });

        ParseResult parseResult = root.Parse(args);
        // --help / -V 即使伴随解析错误（如缺少必需参数）也应生效，
        // 与内置 HelpAction 的 ClearsParseErrors 语义一致（该属性对自定义动作不可设置，故在此手动短路）
        if (parseResult.Action is WhichxHelpAction or VersionAction)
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
            return ExitCodes.Usage;
        }
        return parseResult.Invoke();
    }

    /// <summary>统计行转发（测试红线：PathDiagnosticsTests 经 Program.StatsLine 访问，实现见 CommandRuntime）。</summary>
    internal static string StatsLine(PathReportResult report) => CommandRuntime.StatsLine(report);
}
