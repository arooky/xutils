using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Whichx;

/// <summary>
/// whichx 入口：仅负责命令树装配、解析错误输出与环境捕获调度（设计文档 §2）。
/// 分层：Core/ 纯函数核心、Output/ 输出模型与序列化、Docs/ 文档工件、
/// Cli/ 运行支撑（全局选项、运行上下文、命令骨架、环境快照）、Cli/Commands/ 单命令装配。
/// 4 个子命令：resolve（含 stdin 批处理、--trace / --probe-version / --all）、
/// path（--missing / --duplicates，人类轨按严重性分组）、completion（补全脚本生成）与
/// man（roff 手册页输出）；resolve 与 path 支持 --env 环境快照替换；
/// 全局 --json / -q / -v / --no-color，双轨输出。只读查询，无 --dry-run（设计文档 §2.1）。
/// </summary>
public static class Program
{
    public static int Main(string[] args) => Utf8StandardStreams.Run(() => Run(args));

    internal static int Run(string[] args)
    {
        // ---- 进程启动时读取一次环境（设计文档 §9：不逐查询重读；核心纯函数由此注入） ----
        bool directQuery = IsDirectQuery(args);
        RootCommand root = BuildRootCommand(out GlobalOptions globals, ToolEnvironment.Capture(), directQuery);

        ParseResult parseResult = root.Parse(directQuery ? ["resolve", .. args] : args);
        // --help / -V 即使伴随解析错误（如缺少必需参数）也应生效，
        // 与内置 HelpAction 的 ClearsParseErrors 语义一致（该属性对自定义动作不可设置，故在此手动短路）
        if (parseResult.Action is WhichxHelpAction or VersionAction)
        {
            return ((SynchronousCommandLineAction)parseResult.Action).Invoke(parseResult);
        }
        int? missingValue = CliValidation.ValidateRequiredValues(args, parseResult);
        if (missingValue is int missingCode) return missingCode;
        if (directQuery && parseResult.Errors.Count > 0
            && parseResult.Errors.All(e => e.Message.StartsWith("Required argument missing", StringComparison.Ordinal)))
        {
            Console.Error.WriteLine("whichx: 缺少命令名称；例如 whichx git 或 whichx --env terminal-a.json git。用 --help 查看用法。");
            return ExitCodes.Usage;
        }
        if (parseResult.Errors.Count > 0)
        {
            // 解析错误路径同样尊重 --no-color（颜色顺序：--no-color > NO_COLOR > 非 TTY，与运行期异常路径一致）
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(globals.NoColor));
            if (parseResult.GetResult(globals.Json) is not { Implicit: false })
            {
                string help = directQuery || parseResult.CommandResult.Command == root
                    ? "whichx --help"
                    : $"whichx {parseResult.CommandResult.Command.Name} --help";
                string hint = help switch
                {
                    "whichx path --help" => "用 whichx path --missing 查缺失目录，或用 --duplicates 查重复目录。",
                    "whichx completion --help" => "请选择 bash、zsh 或 pwsh，例如 whichx completion bash。",
                    "whichx man --help" => "请单独运行 whichx man。",
                    _ => "查询时请写命令名称，例如 whichx git。名称以减号开头时先加 --。",
                };
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} 参数有误。{hint}请运行 {help} 查看可用选项和示例。");
            }
            foreach (ParseError error in parseResult.Errors)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} {error.Message}");
            }
            return ExitCodes.Usage;
        }
        int? optionError = CliValidation.ValidateOptions(args, parseResult, globals);
        if (optionError is int optionCode) return optionCode;
        int? validation = CliValidation.ValidateGlobals(parseResult, globals);
        if (validation is int code) return code;
        return parseResult.Invoke();
    }

    /// <summary>仅首个名称决定管理入口；-- 后始终是查询名称，带值选项不参与判定。</summary>
    internal static bool IsDirectQuery(string[] args)
    {
        bool queryOption = false;
        for (int i = 0; i < args.Length; i++)
        {
            string token = args[i];
            if (token == "--") return true;
            if (token == "--env") { queryOption = true; i++; continue; }
            if (token.StartsWith("--env=", StringComparison.Ordinal)) { queryOption = true; continue; }
            if (token == "-") return true;
            if (token.StartsWith('-'))
            {
                if (token is "-a" or "--all" or "--trace" or "--probe-version" or "--stat" or "--hash" or "--relative" or "--why" or "--read0") queryOption = true;
                continue;
            }
            return token is not ("resolve" or "path" or "completion" or "man");
        }
        return queryOption;
    }

    /// <summary>
    /// 装配完整命令树（供 Main 与命令面守护测试 CompletionGuardTests / ManGuardTests 共用）。
    /// 无参重载注入 ToolEnvironment.Stub 而非 Capture()：守护测试只遍历命令树结构，
    /// 不应读取真实进程 PATH/PATHEXT（否则测试断言会随机器环境漂移）。
    /// </summary>
    internal static RootCommand BuildRootCommand() => BuildRootCommand(out _, ToolEnvironment.Stub);

    private static RootCommand BuildRootCommand(out GlobalOptions globals, ToolEnvironment env, bool directQuery = false)
    {
        var root = new RootCommand("whichx — 查找命令的完整路径，或检查 PATH 中缺失、重复的目录");
        globals = GlobalOptions.AttachTo(root);

        // 新增子命令的维护约定（联动修改面，缺一项即出现行为、文档与守护测试不一致）：
        // 1) 此处注册 XxxCommand.Build(globals, env)；
        // 2) 命令类内的 Examples 常量（--help 示例）；
        // 3) Output/Results.cs 新增结果类型，并在 Output/JsonOut.cs 的 WhichxJsonContext 上补 JsonSerializable 注册（AOT 序列化必须）；
        // 4) Docs/HelpText、Docs/CompletionScripts、Docs/ManPage 三处文档工件同步；
        // 5) CompletionGuardTests / ManGuardTests 命令面守护与 CliTests golden 用例同步；
        // 6) 若支持 stdin 批处理，同步扩展批处理选项的适用命令白名单。
        root.Subcommands.Add(ResolveCommand.Build(globals, env, directQuery));
        root.Subcommands.Add(PathCommand.Build(globals, env));
        root.Subcommands.Add(CompletionCommand.Build(globals));
        root.Subcommands.Add(ManCommand.Build(globals));

        // -V/--version：输出 "whichx <version>"（conventions §1.2：<tool> <semver>）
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
        helpOption.Action = new WhichxHelpAction((HelpAction)helpOption.Action!, directQuery);

        // 裸调用（无子命令）视为用法错误 → 2
        root.SetAction(parseResult =>
        {
            Console.Error.WriteLine(
                "whichx: 缺少命令名称；例如 whichx git，用 --help 查看用法");
            return ExitCodes.Usage;
        });

        return root;
    }
}
