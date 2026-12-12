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
          先安装 Git。下列计时会真正启动命令，预热和多次测量只适用于可重复执行的操作。
          timex -- git --version
          timex --runs 5 --warmup 1 -- git --version
          timex --timeout 5s -- git --version
          timex --min-time 500ms --max-runs 20 -- git --version
          timex --json --discard-child-output -- git --version
          下一例请在空目录执行，计时报告以外的输出分别保存到两个文件。
          timex --json --child-output-dir . -- git --version
          下列重定向会创建或覆盖文件。
          timex --completion bash > timex-completion.bash
          timex --man > timex.1
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="globals"/> 经 out 回传，
    /// 供入口在解析错误路径读取 --no-color（颜色顺序与运行期一致，conventions §3.3）。
    /// </summary>
    /// <param name="rawArgs">原始命令行参数（含 -- 之后部分），供未分隔时还原命令 token。</param>
    /// <param name="explicitCommand">-- 之后显式传入的被计时命令 token 序列。</param>
    internal static System.CommandLine.RootCommand Build(
        string[] rawArgs, string[] explicitCommand, ResponseFileCache responses, out GlobalOptions globals)
    {
        var root = new System.CommandLine.RootCommand("给外部命令计时，支持预热、重复测量和自动采样。")
        {
            // 物理分隔符前只接受runner选项；隐式命令的未知参数仍按既有契约转发。
            TreatUnmatchedTokensAsErrors = Array.IndexOf(rawArgs, "--") >= 0,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root);
        globals = attached;

        // ---- 工具选项 ----
        var runsOption = new Option<int>("--runs")
        {
            Description = "测量轮次（默认 1）",
            HelpName = "N",
            DefaultValueFactory = _ => 1,
        };
        var warmupOption = new Option<int>("--warmup")
        {
            Description = "先执行指定轮数，不计入统计",
            HelpName = "N",
            DefaultValueFactory = _ => 0,
        };
        var timeoutOption = new Option<string>("--timeout")
        {
            Description = "单轮时限（如 500ms、5s）；超时终止进程树并返回 124",
            HelpName = "duration",
        };
        var discardOption = new Option<bool>("--discard-child-output")
        {
            Description = "丢弃被测命令的两路输出，需用 -- 分隔",
            Arity = ArgumentArity.Zero,
        };
        var outputDirOption = new Option<string>("--child-output-dir")
        {
            Description = "在已有目录新建 stdout.bin 与 stderr.bin，不覆盖，需用 -- 分隔",
            Arity = ArgumentArity.ExactlyOne, HelpName = "dir",
        };
        var resourcesOption = new Option<bool>("--resources")
        {
            Description = "同时采集 CPU 和峰值内存用量",
            DefaultValueFactory = _ => false,
        };
        var excludeFailuresOption = new Option<bool>("--exclude-failures")
        {
            Description = "非 0 退出轮次仍记录，不计入耗时统计",
            DefaultValueFactory = _ => false,
        };
        var minTimeOption = new Option<string>("--min-time")
        {
            Description = "累计测量目标；与 --max-runs 成对，不与 --runs 同用",
            HelpName = "duration",
        };
        var maxRunsOption = new Option<string>("--max-runs")
        {
            Description = "自动采样最多轮数（1..100000）",
            HelpName = "N",
        };
        // 被计时命令及其参数：未用 -- 分隔时由该参数收集（timex 不解释其内容）
        var commandArgument = new Argument<string[]>("command")
        {
            Description = "要计时的外部命令及其参数；请放在 -- 后",
            Arity = Array.IndexOf(rawArgs, "--") >= 0 ? ArgumentArity.Zero : ArgumentArity.ZeroOrMore,
        };
        root.Options.Add(runsOption);
        root.Options.Add(warmupOption);
        root.Options.Add(timeoutOption);
        root.Options.Add(discardOption);
        root.Options.Add(outputDirOption);
        root.Options.Add(resourcesOption);
        root.Options.Add(excludeFailuresOption);
        root.Options.Add(minTimeOption);
        root.Options.Add(maxRunsOption);
        root.Arguments.Add(commandArgument);
        var tools = new ToolOptions(
            runsOption, warmupOption, timeoutOption, resourcesOption, excludeFailuresOption,
            minTimeOption, maxRunsOption, discardOption, outputDirOption, commandArgument);

        // -V/--version：输出 "timex <semver>"（conventions §1.2）
        for (int i = root.Options.Count - 1; i >= 0; i--)
        {
            if (root.Options[i] is VersionOption)
            {
                root.Options.RemoveAt(i);
            }
        }
        root.Options.Add(new VersionOption("--version", "-V") { Action = new VersionAction(), Description = "查看版本" });

        // --help：默认帮助后追加示例与退出码表（conventions §1.3 / §2）
        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Description = "查看用法和示例";
        helpOption.Action = new TimexHelpAction();

        root.SetAction((parseResult, ct) =>
        {
            int? documentation = DocumentationMode.TryExecute(parseResult, attached, tools, explicitCommand);
            return documentation is int exitCode ? Task.FromResult(exitCode)
                : CommandRuntime.ExecuteAsync(parseResult, attached, tools, rawArgs, explicitCommand, responses, ct);
        });

        return root;
    }
}
