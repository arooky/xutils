using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Timex;

/// <summary>
/// timex 入口：System.CommandLine 装配（平坦设计，无子命令，conventions §1.1）。
/// v0.1：单轮/多轮计时（--runs / --warmup）、单轮超时（--timeout），
/// 全局 --json / -q / -v / --no-color，双轨输出。
/// 被计时命令一律以 -- 分隔传入，timex 不解释其内容、不经 shell 转发。
/// </summary>
internal static class Program
{
    internal static int Main(string[] args) => RunAsync(args).GetAwaiter().GetResult();

    private static async Task<int> RunAsync(string[] args)
    {
        // ---- -- 分隔符（conventions §1.1：传递外部命令一律用 --）----
        // 其后的 token 在进入解析器前就被摘出，因此无论是 --json 还是 -q 都原样归被计时命令，
        // 且 token 顺序与用户书写顺序一致（不依赖解析器对未匹配 token 的收集顺序）。
        int separator = Array.IndexOf(args, "--");
        string[] timexArgs = separator < 0 ? args : args[..separator];
        string[] explicitCommand = separator < 0 ? [] : args[(separator + 1)..];

        // ---- 全局选项（conventions §1.2 保留 flag；只读计时，无 --dry-run） ----
        var jsonOption = new Option<bool>("--json")
        {
            Description = "机器可读输出（envelope）",
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "只输出结果本身：仅打印平均耗时的毫秒数",
        };
        // -v 可叠加（-vv）：计数型选项，级别 = 出现次数
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "详细模式（说明写 stderr）：级别 1 输出计时配置与非 0 退出轮次标注",
            Arity = ArgumentArity.Zero,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）",
        };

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

        // 被计时命令及其参数：未用 -- 分隔时由该参数收集（timex 不解释其内容）
        var commandArgument = new Argument<string[]>("command")
        {
            Description = "要计时的命令及其参数；建议以 -- 分隔，避免与 timex 自身选项混淆",
            Arity = ArgumentArity.ZeroOrMore,
        };

        var root = new RootCommand("timex — 测量命令的挂钟耗时：单轮或多轮执行，输出逐轮耗时与统计摘要（绝不解释命令内容，不经 shell 转发）")
        {
            // 未用 -- 分隔时，命令自带的 flag 对 timex 而言是未匹配 token，不得报错
            TreatUnmatchedTokensAsErrors = false,
        };
        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(runsOption);
        root.Options.Add(warmupOption);
        root.Options.Add(timeoutOption);
        root.Arguments.Add(commandArgument);

        // -V/--version：输出 "timex 0.1.0"（conventions §1.2：<tool> <semver>）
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

        root.SetAction(async (parseResult, ct) =>
        {
            var globals = new GlobalOptions(jsonOption, quietOption, verboseOption, noColorOption);
            RunContext ctx = Context(parseResult, globals);
            try
            {
                // -- 分隔优先；未用分隔符时从原始 args 还原命令 token 序列
                string[] tokens = explicitCommand.Length > 0
                    ? explicitCommand
                    : CommandTokens(args, parseResult.GetValue(commandArgument) ?? [], parseResult.UnmatchedTokens);
                if (tokens.Length == 0)
                {
                    throw TimexException.UsageError("缺少要计时的命令；用法：timex [options] -- COMMAND [ARGS...]");
                }
                // 未用 -- 分隔时，以 - 开头的首 token 更可能是写错的 flag 而非命令名：
                // 报用法错误（2）而不是当作命令去启动（真要计时此类命令，用 -- 显式分隔）
                if (explicitCommand.Length == 0 && tokens[0].StartsWith('-'))
                {
                    throw TimexException.UsageError($"未知选项 '{tokens[0]}'；若它是要计时的命令，请用 -- 分隔：timex [options] -- {tokens[0]} ...");
                }

                int runs = parseResult.GetValue(runsOption);
                int warmup = parseResult.GetValue(warmupOption);
                if (runs < 1)
                {
                    throw TimexException.UsageError($"--runs 必须为正整数，收到 {runs}");
                }
                if (warmup < 0)
                {
                    throw TimexException.UsageError($"--warmup 不能为负数，收到 {warmup}");
                }
                string? timeoutText = parseResult.GetValue(timeoutOption);
                TimeSpan? timeout = timeoutText is null ? null : DurationParser.Parse(timeoutText);

                ConfigNote(ctx, runs, warmup, timeoutText);
                TimexResult result = await CommandTimer.ExecuteAsync(tokens[0], tokens[1..], runs, warmup, timeout, ct);

                Console.WriteLine(ctx.Json
                    ? JsonOut.Envelope(result)
                    : ctx.Quiet ? result.ToQuietLine() : result.ToHumanBlock(ctx.Color));
                FailedRunNote(ctx, result);
                // 计时成功即 0：被计时命令自身的非 0 退出码只体现在结果数据中
                return ExitCodes.Success;
            }
            catch (TimexException e)
            {
                return Fail(ctx, e.Code, e.Message, e.ExitCode);
            }
            catch (OperationCanceledException)
            {
                // Ctrl+C：子进程已被终止，无完整计时结果
                return Fail(ctx, "cancelled", "timing cancelled", ExitCodes.Failure);
            }
        });

        ParseResult parseResult = root.Parse(timexArgs);
        // --help / -V 即使伴随解析错误也应生效，与内置 HelpAction 的 ClearsParseErrors 语义一致
        // （该属性对自定义动作不可设置，故在此手动短路）
        if (parseResult.Action is TimexHelpAction or VersionAction)
        {
            return ((SynchronousCommandLineAction)parseResult.Action).Invoke(parseResult);
        }
        if (parseResult.Errors.Count > 0)
        {
            // 解析错误路径同样尊重 --no-color（颜色顺序：--no-color > NO_COLOR > 非 TTY，与运行期异常路径一致）
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(noColorOption));
            foreach (ParseError error in parseResult.Errors)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} {error.Message}");
            }
            return ExitCodes.Usage;
        }
        return await parseResult.InvokeAsync();
    }

    /// <summary>全局选项集合，便于统一读取。</summary>
    private sealed record GlobalOptions(
        Option<bool> Json,
        Option<bool> Quiet,
        Option<int> Verbose,
        Option<bool> NoColor);

    /// <summary>
    /// 单次调用的运行上下文（Verbose 为叠加级别，0 表示未开启）。
    /// 颜色分两轨判定：Color 用于 stdout 的人类轨报告，ErrorColor 用于 stderr 的错误前缀，
    /// 避免一轨被重定向时把 ANSI 转义写进管道。
    /// </summary>
    private sealed record RunContext(bool Json, bool Quiet, int Verbose, bool Color, bool ErrorColor);

    /// <summary>从 ParseResult 提取运行上下文（颜色顺序：--no-color > NO_COLOR > 非 TTY，conventions §3.3）。</summary>
    private static RunContext Context(ParseResult parseResult, GlobalOptions globals)
    {
        bool noColor = parseResult.GetValue(globals.NoColor);
        return new RunContext(
            Json: parseResult.GetValue(globals.Json),
            Quiet: parseResult.GetValue(globals.Quiet),
            Verbose: parseResult.GetValue(globals.Verbose),
            Color: ConsoleMode.StdoutColorEnabled(noColor),
            ErrorColor: ConsoleMode.StderrColorEnabled(noColor));
    }

    /// <summary>
    /// 未用 -- 分隔符时的命令 token 还原（如 <c>timex --runs 3 dotnet build</c>）：
    /// 以参数收集到的首个 token 在原始 args 中的位置为界，其后全部原样取用，
    /// 避免 timex 不认识的 flag（未匹配 token）被重排到命令末尾。
    /// </summary>
    private static string[] CommandTokens(string[] args, string[] argumentValues, IReadOnlyList<string> unmatched)
    {
        if (argumentValues.Length == 0)
        {
            return [.. unmatched];
        }
        int start = Array.IndexOf(args, argumentValues[0]);
        return start >= 0 ? args[start..] : [.. argumentValues, .. unmatched];
    }

    /// <summary>统一错误出口：JSON 轨输出 ok=false 的 envelope，人类轨写 stderr（conventions §3.2）。</summary>
    private static int Fail(RunContext ctx, string code, string message, int exitCode)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.FailEnvelope(code, message));
        }
        else
        {
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {message}");
        }
        return exitCode;
    }

    /// <summary>详细模式：执行前把计时配置写 stderr（-q 时抑制，conventions §3.1）。</summary>
    private static void ConfigNote(RunContext ctx, int runs, int warmup, string? timeoutText)
    {
        if (ctx.Verbose == 0 || ctx.Quiet)
        {
            return;
        }
        string timeoutNote = timeoutText is null ? "无超时" : $"单轮超时 {timeoutText}";
        Console.Error.WriteLine($"{JsonOut.ToolName}: 计时 {runs} 轮，预热 {warmup} 轮，{timeoutNote}");
    }

    /// <summary>
    /// 详细模式：被计时命令非 0 退出的轮次标注写 stderr（-q 时抑制）。
    /// timex 自身仍以 0 退出——计时这件事成功了（结果数据中的 exit_code 才反映命令本身）。
    /// </summary>
    private static void FailedRunNote(RunContext ctx, TimexResult result)
    {
        if (ctx.Verbose == 0 || ctx.Quiet)
        {
            return;
        }
        foreach (RunTiming timing in result.Timings.Where(t => t.ExitCode != 0))
        {
            Console.Error.WriteLine($"{JsonOut.ToolName}: 第 {timing.Run} 轮以退出码 {timing.ExitCode} 结束（计时本身仍成功）");
        }
    }
}

/// <summary>颜色与终端检测（conventions §3.3：--no-color > NO_COLOR 环境变量 > 非 TTY）。</summary>
internal static class ConsoleMode
{
    /// <summary>纯函数版颜色判定，便于单测：flag 优先，其次 NO_COLOR 非空即禁用，最后非 TTY 自动禁用。</summary>
    internal static bool ShouldUseColor(bool noColorFlag, string? noColorEnv, bool isTty)
        => !noColorFlag && string.IsNullOrEmpty(noColorEnv) && isTty;

    /// <summary>stdout 是否启用颜色（人类轨报告的段标题着色）。</summary>
    internal static bool StdoutColorEnabled(bool noColorFlag)
        => ShouldUseColor(noColorFlag, Environment.GetEnvironmentVariable("NO_COLOR"), !Console.IsOutputRedirected);

    /// <summary>stderr 是否启用颜色（错误前缀着色，无色时信息不丢失）。</summary>
    internal static bool StderrColorEnabled(bool noColorFlag)
        => ShouldUseColor(noColorFlag, Environment.GetEnvironmentVariable("NO_COLOR"), !Console.IsErrorRedirected);

    /// <summary>错误前缀：启用颜色时以 ANSI 红色呈现（自实现转义，不引第三方库）。</summary>
    internal static string ErrorPrefix(bool color) => color ? "\e[31mtimex:\e[0m" : "timex:";
}

/// <summary>-V/--version 动作：输出 "timex 0.1.0"（conventions §1.2）。</summary>
file sealed class VersionAction : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        Console.WriteLine($"{JsonOut.ToolName} {JsonOut.ToolVersion}");
        return ExitCodes.Success;
    }
}

/// <summary>--help 动作：默认帮助后追加示例与退出码表（conventions §1.3：示例即契约）。</summary>
file sealed class TimexHelpAction(HelpAction inner) : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        inner.Invoke(parseResult);
        Console.WriteLine(HelpText.Extra);
        return ExitCodes.Success;
    }
}
