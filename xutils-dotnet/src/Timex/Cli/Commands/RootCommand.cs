using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Timex;

/// <summary>
/// timex 根命令装配（平坦设计，无子命令，conventions §1.1）：全局选项 + 工具选项 +
/// -V/--version + --help + 执行动作一次性装配完整。入口 Program 只负责 -- 分隔解析、
/// help/version 短路与解析错误输出（conventions §14）。
/// 注意：本类名与 System.CommandLine.RootCommand 同名，故对后者的引用一律全限定。
/// </summary>
internal static class RootCommand
{
    /// <summary>示例段（平坦设计：timex [options] -- COMMAND [ARGS...]）。示例即契约，就近维护于命令装配处。</summary>
    public const string Examples = """
        示例:
          timex -- dotnet build                        单次计时
          timex --runs 5 --warmup 1 -- dotnet build    1 轮预热 + 5 轮统计
          timex --timeout 10s -- long-running-app      超时 10s 后终止
          timex --json --runs 3 -- echo hello          JSON 机器轨输出
          timex --runs 10 --resources -- dotnet build  10 轮统计 + 资源用量（Windows/Linux/macOS）
          timex --runs 30 --json -- dotnet test        30 轮统计含 p95/p99 百分位与环境快照
          timex --runs 5 --exclude-failures -- flaky-cmd  非 0 轮不进入统计
          timex --min-time 2s --max-runs 20 -- dotnet build  累计测量到 2s 或 20 轮即停
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="globals"/> 经 out 回传，
    /// 供入口在解析错误路径读取 --no-color（颜色顺序与运行期一致，conventions §3.3）。
    /// </summary>
    /// <param name="rawArgs">原始命令行参数（含 -- 之后部分），供未分隔时还原命令 token。</param>
    /// <param name="explicitCommand">-- 之后显式传入的被计时命令 token 序列。</param>
    internal static System.CommandLine.RootCommand Build(
        string[] rawArgs, string[] explicitCommand, out GlobalOptions globals)
    {
        var root = new System.CommandLine.RootCommand("timex — 测量命令的挂钟耗时：单轮或多轮执行，输出逐轮耗时与统计摘要（绝不解释命令内容，不经 shell 转发）")
        {
            // 未用 -- 分隔时，命令自带的 flag 对 timex 而言是未匹配 token，不得报错
            TreatUnmatchedTokensAsErrors = false,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root);
        globals = attached;

        // ---- 工具选项 ----
        var runsOption = new Option<int>("--runs")
        {
            Description = "计时轮次（默认 1）；≥2 时输出逐轮表格与统计摘要",
            HelpName = "N",
            DefaultValueFactory = _ => 1,
        };
        var warmupOption = new Option<int>("--warmup")
        {
            Description = "预热轮次（默认 0）：照常执行但不纳入统计",
            HelpName = "N",
            DefaultValueFactory = _ => 0,
        };
        var timeoutOption = new Option<string>("--timeout")
        {
            Description = "单轮超时（如 500ms / 5s / 1m30s）：超时终止整个进程树并返回 124",
            HelpName = "duration",
        };
        var resourcesOption = new Option<bool>("--resources")
        {
            Description = "采集被计时命令的资源用量（支持 Windows/Linux/macOS，字段集因平台而异；其余平台字段为 null）",
            DefaultValueFactory = _ => false,
        };
        var excludeFailuresOption = new Option<bool>("--exclude-failures")
        {
            Description = "非 0 退出轮次仍记录在 timings 中，但不进入统计（timex 仍返回 0）",
            DefaultValueFactory = _ => false,
        };
        var minTimeOption = new Option<string>("--min-time")
        {
            Description = "自动采样的累计测量目标（如 500ms / 2s）；必须与 --max-runs 同时给出，且与显式 --runs 互斥",
            HelpName = "duration",
        };
        var maxRunsOption = new Option<string>("--max-runs")
        {
            Description = "自动采样的测量轮次上限（1..100000）；达到目标或上限即停",
            HelpName = "N",
        };
        // 被计时命令及其参数：未用 -- 分隔时由该参数收集（timex 不解释其内容）
        var commandArgument = new Argument<string[]>("command")
        {
            Description = "要计时的命令及其参数；建议以 -- 分隔，避免与 timex 自身选项混淆",
            Arity = ArgumentArity.ZeroOrMore,
        };
        root.Options.Add(runsOption);
        root.Options.Add(warmupOption);
        root.Options.Add(timeoutOption);
        root.Options.Add(resourcesOption);
        root.Options.Add(excludeFailuresOption);
        root.Options.Add(minTimeOption);
        root.Options.Add(maxRunsOption);
        root.Arguments.Add(commandArgument);
        var tools = new ToolOptions(
            runsOption, warmupOption, timeoutOption, resourcesOption, excludeFailuresOption,
            minTimeOption, maxRunsOption, commandArgument);

        // -V/--version：输出 "timex <semver>"（conventions §1.2）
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
        helpOption.Action = new TimexHelpAction((HelpAction)helpOption.Action!);

        root.SetAction((parseResult, ct) =>
            CommandRuntime.ExecuteAsync(parseResult, attached, tools, rawArgs, explicitCommand, ct));

        return root;
    }
}
