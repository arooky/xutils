using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Whichx;

/// <summary>
/// whichx 入口：System.CommandLine 装配（设计文档 §2）。
/// v0.3 全量：resolve（含 stdin 批处理、--trace / --probe-version / --all）与 path（--missing / --duplicates，
/// 人类轨按严重性分组），两子命令均支持 --env 环境快照替换；全局 --json / -q / -v / --no-color，双轨输出。
/// 只读查询，无 --dry-run（设计文档 §2.1）。
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        // ---- 进程启动时读取一次环境（设计文档 §9：不逐查询重读；核心纯函数由此注入） ----
        ToolEnvironment env = ToolEnvironment.Capture();

        // ---- 全局选项（conventions §1.2 保留 flag；Recursive 使其对所有子命令生效） ----
        var jsonOption = new Option<bool>("--json")
        {
            Description = "机器可读输出（envelope；stdin 批处理时为 JSONL）",
            Recursive = true,
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "只输出结果本身：resolve 仅打印 Selected 单行；path 仅打印目录路径本身",
            Recursive = true,
        };
        // -v 可叠加（-vv）：计数型选项，级别 = 出现次数（设计文档 §2.1）
        var verboseOption = new Option<int>("--verbose", "-v")
        {
            Description = "详细模式（说明写 stderr），可叠加 -vv：级别 1 输出 PATH/PATHEXT 统计与提示，级别 ≥2 追加 resolve 逐目录探测说明",
            Recursive = true,
            Arity = ArgumentArity.Zero,
            CustomParser = result => result.Parent is OptionResult optionResult
                ? optionResult.IdentifierTokenCount
                : 0,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）",
            Recursive = true,
        };

        var root = new RootCommand("whichx — 回答\"输入一个命令名，系统究竟会执行哪个文件\"，并诊断 PATH 健康度（只读查询，绝不修改 PATH、绝不执行目标命令）");
        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);

        var globals = new GlobalOptions(jsonOption, quietOption, verboseOption, noColorOption);
        root.Subcommands.Add(BuildResolveCommand(globals, env));
        root.Subcommands.Add(BuildPathCommand(globals, env));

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
        Option<int> Verbose,
        Option<bool> NoColor);

    /// <summary>单次调用的运行上下文（由全局选项解析而来；Verbose 为叠加级别，0 表示未开启）。</summary>
    private sealed record RunContext(bool Json, bool Quiet, int Verbose, bool Color);

    /// <summary>从 ParseResult 提取运行上下文（颜色顺序：--no-color > NO_COLOR > 非 TTY，conventions §3.3）。</summary>
    private static RunContext Context(ParseResult parseResult, GlobalOptions globals)
        => new(
            Json: parseResult.GetValue(globals.Json),
            Quiet: parseResult.GetValue(globals.Quiet),
            Verbose: parseResult.GetValue(globals.Verbose),
            Color: ConsoleMode.StderrColorEnabled(parseResult.GetValue(globals.NoColor)));

    /// <summary>--env 选项（resolve 与 path 均接受，设计文档 §2.3）：每子命令各建一个实例。</summary>
    private static Option<string> BuildEnvOption() => new("--env")
    {
        Description = "从 JSON 快照文件读取 path / pathext 替代当前环境（只读查询）",
        HelpName = "file",
    };

    /// <summary>统一错误出口：JSON 轨输出 result=null 的 envelope，人类轨写 stderr（conventions §3.2）。</summary>
    private static int FailEnvelope(RunContext ctx, string command, WhichxException e)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope(command, null, e));
        }
        else
        {
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.Color)} {e.Message}");
        }
        return e.ExitCode;
    }

    // ---- resolve ----

    private static Command BuildResolveCommand(GlobalOptions globals, ToolEnvironment env)
    {
        var commandArgument = new Argument<string>("command")
        {
            Description = "要解析的命令名；使用 - 从 stdin 逐行读入",
        };
        var envOption = BuildEnvOption();
        var traceOption = new Option<bool>("--trace")
        {
            Description = "对每个候选做只读类型判定（binary / symlink / shim / script / unknown）并展示转发链，绝不执行候选",
        };
        var probeVersionOption = new Option<bool>("--probe-version")
        {
            Description = "只读探测每个候选的文件版本（Windows 读 PE VERSIONINFO 资源；无法获取 → null），绝不执行目标命令",
        };
        // --all（v0.3，设计文档 §2.5）：仅改变人类轨呈现，JSON/JSONL 输出不变
        var allOption = new Option<bool>("--all", "-a")
        {
            Description = "人类轨展示全部命中：候选行标注 selected / shadowed by 1；-q 时全部命中每行一个（GNU which -a 形态）",
        };
        var command = new Command("resolve", "命令解析：执行与操作系统一致的 PATH 搜索，输出 Selected / Candidates / PATH precedence（只探测、不执行）");
        command.Arguments.Add(commandArgument);
        command.Options.Add(envOption);
        command.Options.Add(traceOption);
        command.Options.Add(probeVersionOption);
        command.Options.Add(allOption);

        command.SetAction(parseResult =>
        {
            string name = parseResult.GetRequiredValue(commandArgument);
            RunContext ctx = Context(parseResult, globals);
            bool trace = parseResult.GetValue(traceOption);
            bool probeVersion = parseResult.GetValue(probeVersionOption);
            bool all = parseResult.GetValue(allOption);
            // --env：先加载快照替换环境，失败（不存在 4 / 非法 3）直接结束，不读 stdin
            ToolEnvironment effective;
            try
            {
                string? envFile = parseResult.GetValue(envOption);
                effective = envFile is null ? env : env.WithSnapshot(EnvSnapshot.Load(envFile));
            }
            catch (WhichxException e)
            {
                return FailEnvelope(ctx, "resolve", e);
            }
            VerboseNote(ctx, effective, resolveMode: true);
            return name == "-"
                ? RunResolveBatch(ctx, effective, trace, probeVersion, all)
                : RunResolveSingle(ctx, effective, name, trace, probeVersion, all);
        });
        return command;
    }

    /// <summary>
    /// v0.2 扩展字段的丰富化（设计文档 §2.3）：--trace 时对每个候选做只读类型判定，
    /// --probe-version 时只读探测文件版本；未请求任何扩展时返回原 result，输出与 v0.1 字节级一致。
    /// </summary>
    private static object Enrich(ResolveResult result, ToolEnvironment env, bool trace, bool probeVersion)
        => !trace && !probeVersion
            ? result
            : new ExtendedResolveResult(result.Command, result.Selected,
                [.. result.Candidates.Select(c => new ExtendedCandidate(
                    c.Path, c.Directory, c.PathIndex,
                    trace ? TraceClassifier.Classify(c.Path, env.IsWindows, env.Inspector) : null,
                    probeVersion,
                    probeVersion ? env.Inspector.FileVersion(c.Path) : null))]);

    /// <summary>人类轨三段报告的统一入口（原始 / 扩展两种 result；--all 时候选行尾标注，设计文档 §2.5）。</summary>
    private static string HumanBlock(object payload, bool all) => payload switch
    {
        ExtendedResolveResult extended => extended.ToHumanBlock(all),
        _ => ((ResolveResult)payload).ToHumanBlock(all),
    };

    /// <summary>
    /// 单命令解析：人类轨三段报告 / -q 仅 Selected / JSON envelope（设计文档 §2.2）。
    /// --all（v0.3）：三段报告候选行标注 / -q 全部命中每行一个；JSON 输出不受影响（设计文档 §2.5）。
    /// </summary>
    private static int RunResolveSingle(RunContext ctx, ToolEnvironment env, string name, bool trace, bool probeVersion, bool all)
    {
        try
        {
            ResolveResult result = CommandResolver.Resolve(
                name, env.ResolvedPathEntries, env.PathExtensions, env.IsWindows, env.Probe);
            object payload = Enrich(result, env, trace, probeVersion);
            if (result.Selected is null)
            {
                // 未命中：结果为否 → 退出码 1；JSON 形态保留 result（设计文档 §4.1 定稿决策）
                WhichxException error = WhichxException.NotFound(name);
                if (ctx.Json)
                {
                    Console.WriteLine(JsonOut.Envelope("resolve", payload, error));
                }
                else
                {
                    Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.Color)} {error.Message}");
                }
                return error.ExitCode;
            }
            Console.WriteLine(ctx.Json
                ? JsonOut.Envelope("resolve", payload)
                : ctx.Quiet ? (all ? result.ToQuietAllLines() : result.Selected) : HumanBlock(payload, all));
            return ExitCodes.Ok;
        }
        catch (WhichxException e)
        {
            return FailEnvelope(ctx, "resolve", e);
        }
    }

    /// <summary>
    /// stdin 批处理（设计文档 §2.4）：人类轨紧凑单行 / 机器轨 JSONL（未命中行 selected=null、candidates=[]，
    /// 名称非法行附 error 对象，保证一行输入一行输出）；空行与全空白行直接跳过；
    /// 人类轨某行失败时错误写 stderr 并继续；最终退出码 = 所有行中出现过的最大退出码。
    /// --trace / --probe-version 时仅 JSONL 行携带扩展字段，人类轨保持紧凑单行形态（扩展信息归机器轨）。
    /// --all（v0.3）：人类轨每个命中一行 / -q 全部命中每行一个；JSONL 不受影响（设计文档 §2.5）。
    /// </summary>
    private static int RunResolveBatch(RunContext ctx, ToolEnvironment env, bool trace, bool probeVersion, bool all)
    {
        int worst = ExitCodes.Ok;
        string? line;
        while ((line = Console.In.ReadLine()) is not null)
        {
            // 空行与全空白行跳过：不产生输出、不计入退出码（设计文档 §2.4）
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            try
            {
                ResolveResult result = CommandResolver.Resolve(
                    line, env.ResolvedPathEntries, env.PathExtensions, env.IsWindows, env.Probe);
                if (result.Selected is null)
                {
                    // 机器轨：未命中行仍输出 result 对象（与单命令 envelope 决策同构）；人类轨：错误写 stderr
                    if (ctx.Json)
                    {
                        Console.WriteLine(JsonOut.Line(Enrich(result, env, trace, probeVersion)));
                    }
                    else
                    {
                        Console.Error.WriteLine(
                            $"{ConsoleMode.ErrorPrefix(ctx.Color)} {line}: {WhichxException.NotFound(line).Message}");
                    }
                    worst = Math.Max(worst, ExitCodes.ResultNo);
                }
                else
                {
                    Console.WriteLine(ctx.Json
                        ? JsonOut.Line(Enrich(result, env, trace, probeVersion))
                        : ctx.Quiet
                            ? all ? result.ToQuietAllLines() : result.Selected
                            : all ? result.ToBatchAllLines() : result.ToBatchLine());
                }
            }
            catch (WhichxException e)
            {
                if (ctx.Json)
                {
                    // JSONL 契约：一行输入必有一行输出——名称非法行输出附 error 对象的行（设计文档 §2.4）
                    Console.WriteLine(JsonOut.Line(
                        new BatchErrorLine(line, null, [], new ErrorDto(e.Code, e.Message))));
                }
                else
                {
                    Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.Color)} {line}: {e.Message}");
                }
                worst = Math.Max(worst, e.ExitCode);
            }
        }
        return worst;
    }

    // ---- path ----

    private static Command BuildPathCommand(GlobalOptions globals, ToolEnvironment env)
    {
        var missingOption = new Option<bool>("--missing")
        {
            Description = "仅列不存在的目录",
        };
        var duplicatesOption = new Option<bool>("--duplicates")
        {
            Description = "仅列重复目录（纯词法规范化判定）",
        };
        var envOption = BuildEnvOption();
        var command = new Command("path", "PATH 诊断：健康检查（缺失目录、重复目录）；无 flag 时输出全量报告");
        command.Options.Add(missingOption);
        command.Options.Add(duplicatesOption);
        command.Options.Add(envOption);

        command.SetAction(parseResult =>
        {
            RunContext ctx = Context(parseResult, globals);
            bool filterMissing = parseResult.GetValue(missingOption);
            bool filterDuplicates = parseResult.GetValue(duplicatesOption);
            // --env：在快照环境下诊断 PATH（设计文档 §2.3：resolve 与 path 均接受）
            ToolEnvironment effective;
            try
            {
                string? envFile = parseResult.GetValue(envOption);
                effective = envFile is null ? env : env.WithSnapshot(EnvSnapshot.Load(envFile));
            }
            catch (WhichxException e)
            {
                return FailEnvelope(ctx, "path", e);
            }
            return RunPath(ctx, effective, filterMissing, filterDuplicates);
        });
        return command;
    }

    /// <summary>
    /// PATH 诊断（设计文档 §2.2）：--missing / --duplicates 只过滤 entries（两 flag 并集），计数恒为全量；
    /// 统计行写 stderr（-q 抑制）；退出码按（过滤范围内的）问题有无取 1 / 0。
    /// 全量报告人类轨启用按严重性分组（仅存在问题时生效，设计文档 §2.5，v0.3）。
    /// </summary>
    private static int RunPath(RunContext ctx, ToolEnvironment env, bool filterMissing, bool filterDuplicates)
    {
        if (!env.PathIsSet && !ctx.Quiet)
        {
            // PATH 未设置 → 空清单、计数为 0、退出码 0，stderr 警告（设计文档 §2.2）
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.Color)} 警告：PATH 未设置或为空");
        }
        VerboseNote(ctx, env, resolveMode: false);
        // 显示与重复判定用原样条目（纯词法），存在性探测用展开后条目（设计文档 §2.2）
        PathReportResult report = PathDiagnostics.Analyze(
            env.PathEntries, env.ResolvedPathEntries, env.IsWindows, env.Probe);
        bool filtered = filterMissing || filterDuplicates;
        PathReportResult display = filtered
            ? report with
            {
                Entries = [.. report.Entries.Where(e =>
                    (filterMissing && !e.Exists) || (filterDuplicates && e.DuplicateOf is not null))],
            }
            : report;

        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope("path", display));
        }
        else
        {
            string text = ctx.Quiet ? display.ToQuietLines() : display.ToHumanReport(grouped: !filtered);
            if (text.Length > 0)
            {
                Console.WriteLine(text);
            }
            if (!ctx.Quiet)
            {
                Console.Error.WriteLine(StatsLine(report));
            }
        }

        // 退出码只看被检查的问题类别：无 flag 时任意问题、--missing 仅缺失、--duplicates 仅重复
        int problems = filtered
            ? (filterMissing ? report.MissingCount : 0) + (filterDuplicates ? report.DuplicateCount : 0)
            : report.MissingCount + report.DuplicateCount;
        return problems > 0 ? ExitCodes.ResultNo : ExitCodes.Ok;
    }

    /// <summary>统计行（提示性信息 → stderr，conventions §3.1），如 "2 problems: 1 missing, 1 duplicate"。</summary>
    internal static string StatsLine(PathReportResult report)
    {
        int total = report.MissingCount + report.DuplicateCount;
        return total == 0
            ? "no problems"
            : $"{total} problem{(total == 1 ? "" : "s")}: {report.MissingCount} missing, {report.DuplicateCount} duplicate";
    }

    // ---- 运行骨架 ----

    /// <summary>
    /// 详细模式说明写 stderr（-q 时抑制，conventions §3.1）：
    /// 级别 1 输出 PATH/PATHEXT 统计、占位符展开与相对目录项提示；
    /// 级别 ≥2（仅 resolve）追加逐目录探测说明（设计文档 §2.1）。
    /// </summary>
    private static void VerboseNote(RunContext ctx, ToolEnvironment env, bool resolveMode)
    {
        if (ctx.Verbose == 0 || ctx.Quiet)
        {
            return;
        }
        if (!env.PathIsSet)
        {
            if (resolveMode)
            {
                Console.Error.WriteLine("whichx: PATH 未设置或为空，按未命中处理");
            }
            return;
        }
        string pathExtNote = env.IsWindows ? $"，PATHEXT 含 {env.PathExtensions.Count} 个扩展名" : "";
        Console.Error.WriteLine($"whichx: PATH 含 {env.PathEntries.Count} 个目录项{pathExtNote}");
        // 占位符展开提示（设计文档 §2.2：resolve 对 %VAR% 先展开再探测，-v 时提示）
        int expanded = env.PathEntries.Zip(env.ResolvedPathEntries, (raw, resolved) => raw != resolved).Count(changed => changed);
        if (expanded > 0)
        {
            Console.Error.WriteLine($"whichx: {expanded} 个 PATH 目录项含环境变量占位符，已按展开后的目录探测");
        }
        // 相对目录项提示（设计文档 §2.2：相对项按当前工作目录解释，-v 时提示；对展开后条目判定，避免占位符误报）
        for (int i = 0; i < env.ResolvedPathEntries.Count; i++)
        {
            if (PathDiagnostics.IsRelativeEntry(env.ResolvedPathEntries[i], env.IsWindows))
            {
                Console.Error.WriteLine($"whichx: PATH 第 [{i + 1:00}] 项 '{env.ResolvedPathEntries[i]}' 为相对目录项，按当前工作目录解释");
            }
        }
        // 级别 ≥2：逐目录探测说明（仅 resolve；只读探测，与搜索同源数据）
        if (resolveMode && ctx.Verbose >= 2)
        {
            for (int i = 0; i < env.ResolvedPathEntries.Count; i++)
            {
                string directory = env.ResolvedPathEntries[i];
                string note = env.Probe.DirectoryExists(directory) ? "" : "（不存在，跳过）";
                Console.Error.WriteLine($"whichx: 探测 [{i + 1:00}] {directory}{note}");
            }
        }
    }
}

/// <summary>
/// 进程环境快照（设计文档 §9：进程启动时读取一次，不逐查询重读）；
/// 核心纯函数所需的 PATH 条目、PATHEXT 列表与文件探测接口由此统一注入。
/// </summary>
internal sealed record ToolEnvironment(
    bool IsWindows,
    bool PathIsSet,
    IReadOnlyList<string> PathEntries,
    IReadOnlyList<string> ResolvedPathEntries,
    IReadOnlyList<string> PathExtensions,
    IExecutableProbe Probe,
    IFileInspector Inspector)
{
    /// <summary>
    /// 读取当前进程环境：PATH 拆分、PATHEXT 按实际声明序（Unix 忽略，设计文档 §5）。
    /// Windows 目录项含环境变量占位符（如 %SystemRoot%\System32）时在此展开一次（设计文档 §2.2）：
    /// PathEntries 保留原样（path 诊断的显示与重复判定），ResolvedPathEntries 为展开后条目（探测用）；
    /// 展开发生在捕获阶段，核心纯函数仍不读环境变量；未定义的变量保持字面原样。
    /// </summary>
    internal static ToolEnvironment Capture()
    {
        bool isWindows = OperatingSystem.IsWindows();
        string? rawPath = Environment.GetEnvironmentVariable("PATH");
        IReadOnlyList<string> entries = CommandResolver.SplitPathEntries(rawPath, isWindows);
        return new ToolEnvironment(
            isWindows,
            PathIsSet: !string.IsNullOrEmpty(rawPath),
            entries,
            ResolvedPathEntries: isWindows
                ? [.. entries.Select(Environment.ExpandEnvironmentVariables)]
                : entries,
            isWindows
                ? CommandResolver.ParsePathExt(Environment.GetEnvironmentVariable("PATHEXT"))
                : [],
            new SystemExecutableProbe(),
            new SystemFileInspector());
    }

    /// <summary>
    /// --env：以快照的 path / pathext 构造替换环境（设计文档 §2.3）。
    /// pathext 省略时沿用当前进程值；占位符展开仍按当前进程环境（快照仅含 path/pathext 两字段，
    /// 其余变量无从替换，取当前环境为最佳近似）；探针与平台规则不变。
    /// </summary>
    internal ToolEnvironment WithSnapshot(EnvSnapshotDto snapshot)
    {
        IReadOnlyList<string> entries = CommandResolver.SplitPathEntries(snapshot.Path, IsWindows);
        return this with
        {
            PathIsSet = !string.IsNullOrEmpty(snapshot.Path),
            PathEntries = entries,
            ResolvedPathEntries = IsWindows
                ? [.. entries.Select(Environment.ExpandEnvironmentVariables)]
                : entries,
            PathExtensions = snapshot.Pathext is null || !IsWindows
                ? PathExtensions
                : CommandResolver.ParsePathExt(snapshot.Pathext),
        };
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
    public static string ErrorPrefix(bool color) => color ? "\e[31mwhichx:\e[0m" : "whichx:";
}

/// <summary>-V/--version 动作：输出 "whichx 0.1.0"（conventions §1.2）。</summary>
file sealed class VersionAction : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        Console.WriteLine($"{JsonOut.ToolName} {JsonOut.ToolVersion}");
        return ExitCodes.Ok;
    }
}

/// <summary>--help 动作：默认帮助后追加示例与退出码表（conventions §1.3：示例即契约）。</summary>
file sealed class WhichxHelpAction(HelpAction inner) : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        inner.Invoke(parseResult);
        Console.WriteLine(HelpText.ExtraFor(parseResult.CommandResult.Command.Name));
        return ExitCodes.Ok;
    }
}
