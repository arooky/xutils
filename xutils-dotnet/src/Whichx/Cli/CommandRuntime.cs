using System.CommandLine;

namespace Whichx;

/// <summary>
/// 命令运行骨架：resolve 单次/批处理与 path 的共享执行、双轨输出与异常映射逻辑（conventions §3）。
/// 命令类（Cli/Commands/）只负责选项装配与取值，输出与退出码收敛统一由本类负责。
/// </summary>
internal static class CommandRuntime
{
    /// <summary>--env 选项（resolve 与 path 均接受，设计文档 §2.3）：每子命令各建一个实例。</summary>
    internal static Option<string> BuildEnvOption() => new("--env")
    {
        Description = "从 JSON 快照文件读取 path / pathext 替代当前环境（只读查询）",
        HelpName = "file",
    };

    /// <summary>统一错误出口：JSON 轨输出 result=null 的 envelope，人类轨写 stderr（conventions §3.2）。</summary>
    internal static int FailEnvelope(RunContext ctx, string command, WhichxException e)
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

    /// <summary>
    /// v0.2 扩展字段的丰富化（设计文档 §2.3）：--trace 时对每个候选做只读类型判定，
    /// --probe-version 时只读探测文件版本；未请求任何扩展时返回原 result，输出与 v0.1 字节级一致。
    /// </summary>
    internal static object Enrich(ResolveResult result, ToolEnvironment env, bool trace, bool probeVersion)
        => !trace && !probeVersion
            ? result
            : new ExtendedResolveResult(result.Command, result.Selected,
                [.. result.Candidates.Select(c => new ExtendedCandidate(
                    c.Path, c.Directory, c.PathIndex,
                    trace ? TraceClassifier.Classify(c.Path, env.IsWindows, env.Inspector) : null,
                    probeVersion,
                    probeVersion ? env.Inspector.FileVersion(c.Path) : null))]);

    /// <summary>人类轨三段报告的统一入口（原始 / 扩展两种 result；--all 时候选行尾标注，设计文档 §2.5）。</summary>
    internal static string HumanBlock(object payload, bool all) => payload switch
    {
        ExtendedResolveResult extended => extended.ToHumanBlock(all),
        _ => ((ResolveResult)payload).ToHumanBlock(all),
    };

    /// <summary>
    /// 单命令解析：人类轨三段报告 / -q 仅 Selected / JSON envelope（设计文档 §2.2）。
    /// --all（v0.3）：三段报告候选行标注 / -q 全部命中每行一个；JSON 输出不受影响（设计文档 §2.5）。
    /// </summary>
    internal static int RunResolveSingle(RunContext ctx, ToolEnvironment env, string name, bool trace, bool probeVersion, bool all)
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
    /// 人类轨某行失败时错误写 stderr 并继续；最终退出码 = 所有行出现过的最大退出码。
    /// --trace / --probe-version 时仅 JSONL 行携带扩展字段，人类轨保持紧凑单行形态（扩展信息归机器轨）。
    /// --all（v0.3）：人类轨每个命中一行 / -q 全部命中每行一个；JSONL 不受影响（设计文档 §2.5）。
    /// </summary>
    internal static int RunResolveBatch(RunContext ctx, ToolEnvironment env, bool trace, bool probeVersion, bool all)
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

    /// <summary>
    /// PATH 诊断（设计文档 §2.2）：--missing / --duplicates 只过滤 entries（两 flag 并集），计数恒为全量；
    /// 统计行写 stderr（-q 抑制）；退出码按（过滤范围内的）问题有无取 1 / 0。
    /// 全量报告人类轨启用按严重性分组（仅存在问题时生效，设计文档 §2.5，v0.3）。
    /// </summary>
    internal static int RunPath(RunContext ctx, ToolEnvironment env, bool filterMissing, bool filterDuplicates)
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

    /// <summary>
    /// 详细模式说明写 stderr（-q 时抑制，conventions §3.1）：
    /// 级别 1 输出 PATH/PATHEXT 统计、占位符展开与相对目录项提示；
    /// 级别 ≥2（仅 resolve）追加逐目录探测说明（设计文档 §2.1）。
    /// </summary>
    internal static void VerboseNote(RunContext ctx, ToolEnvironment env, bool resolveMode)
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
