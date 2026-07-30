using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Pathx;

/// <summary>
/// pathx 入口：System.CommandLine 装配（设计文档 §2）。
/// v0.1 全量：normalize / absolute / relative / split 四个词法子命令，
/// 全局 --as / --json / -q / -v / --no-color，stdin 批处理与双轨输出。
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        // ---- 全局选项（conventions §1.2 保留 flag；Recursive 使其对所有子命令生效） ----
        var jsonOption = new Option<bool>("--json")
        {
            Description = "机器可读输出（envelope；stdin 批处理时为 JSONL）",
            Recursive = true,
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "只输出结果本身，抑制提示性信息",
            Recursive = true,
        };
        var verboseOption = new Option<bool>("--verbose", "-v")
        {
            Description = "详细模式（词法处理说明写 stderr）",
            Recursive = true,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）",
            Recursive = true,
        };
        var asOption = new Option<string>("--as")
        {
            Description = "平台风格：输入解释规则 + 输出分隔符（auto=联合解析并跟随输入；windows=强制 \\；unix=POSIX 规则并强制 /）",
            DefaultValueFactory = _ => "auto",
            HelpName = "auto|windows|unix",
            Recursive = true,
        };
        asOption.AcceptOnlyFromAmong("auto", "windows", "unix"); // 非法取值 → 解析错误 → 退出码 2（§2.1）

        var root = new RootCommand("pathx — 对路径字符串做纯词法的解释、比较与转换（默认不触碰文件系统）");
        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(asOption);

        var globals = new GlobalOptions(jsonOption, quietOption, verboseOption, noColorOption, asOption);
        root.Subcommands.Add(BuildNormalizeCommand(globals));
        root.Subcommands.Add(BuildAbsoluteCommand(globals));
        root.Subcommands.Add(BuildRelativeCommand(globals));
        root.Subcommands.Add(BuildSplitCommand(globals));

        // -V/--version：输出 "pathx 0.1.0"（conventions §1.2：<tool> <semver>）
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
        helpOption.Action = new PathxHelpAction((HelpAction)helpOption.Action!);

        // 裸调用（无子命令）视为用法错误 → 2
        root.SetAction(parseResult =>
        {
            Console.Error.WriteLine("pathx: 缺少子命令（normalize / absolute / relative / split），用 --help 查看用法");
            return ExitCodes.Usage;
        });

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
            bool color = ConsoleMode.StderrColorEnabled(noColorFlag: parseResult.GetValue(noColorOption));
            foreach (ParseError error in parseResult.Errors)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(color)} {error.Message}");
            }
            return ExitCodes.Usage;
        }
        return parseResult.Invoke();
    }

    /// <summary>全局选项集合，便于各子命令统一读取。</summary>
    private sealed record GlobalOptions(
        Option<bool> Json,
        Option<bool> Quiet,
        Option<bool> Verbose,
        Option<bool> NoColor,
        Option<string> As);

    /// <summary>单次调用的运行上下文（由全局选项解析而来）。</summary>
    private sealed record RunContext(bool Json, bool Quiet, bool Verbose, bool Color, PathStyle Style);

    /// <summary>从 ParseResult 提取运行上下文（颜色顺序：--no-color > NO_COLOR > 非 TTY，conventions §3.3）。</summary>
    private static RunContext Context(ParseResult parseResult, GlobalOptions globals)
    {
        bool noColor = parseResult.GetValue(globals.NoColor);
        return new RunContext(
            Json: parseResult.GetValue(globals.Json),
            Quiet: parseResult.GetValue(globals.Quiet),
            Verbose: parseResult.GetValue(globals.Verbose),
            Color: ConsoleMode.StderrColorEnabled(noColor),
            Style: parseResult.GetValue(globals.As) switch
            {
                "windows" => PathStyle.Windows,
                "unix" => PathStyle.Unix,
                _ => PathStyle.Auto,
            });
    }

    // ---- normalize ----

    private static Command BuildNormalizeCommand(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要规范化的路径；使用 - 从 stdin 逐行读入",
        };
        var command = new Command("normalize", "词法规范化：折叠 . 与 ..、合并重复分隔符（不触碰文件系统）");
        command.Arguments.Add(pathArgument);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            RunContext ctx = Context(parseResult, globals);
            return path == "-"
                ? RunStdinBatch(ctx, line =>
                {
                    char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, line);
                    return new NormalizeResult(line, PathLexical.Normalize(line, ctx.Style, sep));
                })
                : RunSingle("normalize", ctx, () =>
                {
                    char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, path);
                    VerboseNote(ctx, sep);
                    return new NormalizeResult(path, PathLexical.Normalize(path, ctx.Style, sep));
                });
        });
        return command;
    }

    // ---- absolute ----

    private static Command BuildAbsoluteCommand(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要绝对化的路径；使用 - 从 stdin 逐行读入",
        };
        var baseOption = new Option<string?>("--base")
        {
            Description = "基准目录（默认当前工作目录）",
            HelpName = "dir",
        };
        var command = new Command("absolute", "词法绝对化：以 --base（默认 cwd）为基准拼接并规范化，不解析符号链接");
        command.Arguments.Add(pathArgument);
        command.Options.Add(baseOption);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            string? explicitBase = parseResult.GetValue(baseOption);
            RunContext ctx = Context(parseResult, globals);
            // 显式 --base 按 --as 模式解释并参与 auto 判定；默认 cwd 始终按本机规则解析（§2.1）
            string basePath = explicitBase ?? Environment.CurrentDirectory;
            PathStyle baseStyle = explicitBase is null ? PathLexical.NativeStyle : ctx.Style;

            AbsoluteResult Compute(string input)
            {
                char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, input, explicitBase);
                return new AbsoluteResult(input, basePath,
                    PathLexical.Absolute(input, ctx.Style, basePath, baseStyle, sep));
            }

            return path == "-"
                ? RunStdinBatch(ctx, Compute)
                : RunSingle("absolute", ctx, () => Compute(path));
        });
        return command;
    }

    // ---- relative ----

    private static Command BuildRelativeCommand(GlobalOptions globals)
    {
        var fromArgument = new Argument<string>("from") { Description = "起点路径" };
        var toArgument = new Argument<string>("to") { Description = "终点路径" };
        var command = new Command("relative", "词法相对化：计算从 from 到 to 的相对路径（两参数先各自绝对化再比较）");
        command.Arguments.Add(fromArgument);
        command.Arguments.Add(toArgument);

        command.SetAction(parseResult =>
        {
            string from = parseResult.GetRequiredValue(fromArgument);
            string to = parseResult.GetRequiredValue(toArgument);
            RunContext ctx = Context(parseResult, globals);
            return RunSingle("relative", ctx, () =>
            {
                char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, from, to);
                VerboseNote(ctx, sep);
                string relative = PathLexical.Relative(
                    from, to, ctx.Style, Environment.CurrentDirectory, PathLexical.NativeStyle, sep);
                return new RelativeResult(from, to, relative);
            });
        });
        return command;
    }

    // ---- split ----

    private static Command BuildSplitCommand(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要拆分的路径；使用 - 从 stdin 逐行读入",
        };
        var command = new Command("split", "结构拆分：kind / root / dir / components / file_name / stem / extension / extensions");
        command.Arguments.Add(pathArgument);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            RunContext ctx = Context(parseResult, globals);

            SplitResult Compute(string input)
            {
                char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, input);
                return PathLexical.Split(input, ctx.Style, sep);
            }

            return path == "-"
                ? RunStdinBatch(ctx, Compute)
                : RunSingle("split", ctx, () => Compute(path));
        });
        return command;
    }

    // ---- 运行骨架 ----

    /// <summary>详细模式说明写 stderr（-q 时抑制，conventions §3.1）。</summary>
    private static void VerboseNote(RunContext ctx, char sep)
    {
        if (ctx.Verbose && !ctx.Quiet)
        {
            Console.Error.WriteLine($"pathx: 解释风格 --as {ctx.Style.ToString().ToLowerInvariant()}，输出分隔符 '{sep}'");
        }
    }

    /// <summary>单路径调用：人类轨输出结果，JSON 轨输出 envelope（conventions §3）。</summary>
    private static int RunSingle<T>(string commandName, RunContext ctx, Func<T> compute)
        where T : IHumanOutput
    {
        try
        {
            T result = compute();
            Console.WriteLine(ctx.Json ? JsonOut.Envelope(commandName, result) : result.HumanValue);
            return ExitCodes.Ok;
        }
        catch (PathxException e)
        {
            if (ctx.Json)
            {
                Console.WriteLine(JsonOut.Envelope(commandName, null, e));
            }
            else
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.Color)} {e.Message}");
            }
            return e.ExitCode;
        }
    }

    /// <summary>
    /// stdin 批处理：逐行处理；错误写 stderr（"行内容: 消息"前缀）并继续；最终退出码取最大值（设计文档 §2.4）。
    /// 空行与单路径调用同语义：触发 invalid_path（退出码 3），不做静默跳过。
    /// </summary>
    private static int RunStdinBatch<T>(RunContext ctx, Func<string, T> compute)
        where T : IHumanOutput
    {
        int worst = ExitCodes.Ok;
        string? line;
        while ((line = Console.In.ReadLine()) is not null)
        {
            try
            {
                T result = compute(line);
                Console.WriteLine(ctx.Json ? JsonOut.Line(result) : result.HumanValue);
            }
            catch (PathxException e)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.Color)} {line}: {e.Message}");
                worst = Math.Max(worst, e.ExitCode);
            }
        }
        return worst;
    }
}

/// <summary>颜色与终端检测（conventions §3.3：--no-color > NO_COLOR 环境变量 > 非 TTY）。</summary>
public static class ConsoleMode
{
    /// <summary>纯函数版颜色判定，便于单测：flag 优先，其次 NO_COLOR 非空即禁用，最后非 TTY 自动禁用。</summary>
    public static bool ShouldUseColor(bool noColorFlag, string? noColorEnv, bool isTty)
        => !noColorFlag && string.IsNullOrEmpty(noColorEnv) && isTty;

    /// <summary>stderr 是否启用颜色（颜色仅用于人类轨的错误前缀，无色时信息不丢失）。</summary>
    public static bool StderrColorEnabled(bool noColorFlag)
        => ShouldUseColor(noColorFlag, Environment.GetEnvironmentVariable("NO_COLOR"), !Console.IsErrorRedirected);

    /// <summary>错误前缀：启用颜色时以 ANSI 红色呈现（自实现转义，不引第三方库）。</summary>
    public static string ErrorPrefix(bool color) => color ? "\e[31mpathx:\e[0m" : "pathx:";
}

/// <summary>-V/--version 动作：输出 "pathx 0.1.0"（conventions §1.2）。</summary>
file sealed class VersionAction : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        Console.WriteLine($"{JsonOut.ToolName} {JsonOut.ToolVersion}");
        return ExitCodes.Ok;
    }
}

/// <summary>--help 动作：默认帮助后追加示例与退出码表（conventions §1.3：示例即契约）。</summary>
file sealed class PathxHelpAction(HelpAction inner) : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        inner.Invoke(parseResult);
        Console.WriteLine(HelpText.ExtraFor(parseResult.CommandResult.Command.Name));
        return ExitCodes.Ok;
    }
}
