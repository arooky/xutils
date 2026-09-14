using System.CommandLine;

namespace Pathx;

/// <summary>
/// join 子命令：词法拼接（设计文档 §2.7，v0.5）。纯词法、零文件系统访问，
/// 归入 --as 适用的词法命令组；多段参数命令，不支持 stdin 批处理（同 relative / same）。
/// 本类只做编排（可变参校验、风格/分隔符解析、双轨输出接线），算法一律下沉 Core.PathLexical.Join。
/// </summary>
internal static class JoinCommand
{
    /// <summary>join 的示例段（设计文档 §2.7 join 代码块；示例即契约，逐条配 golden 测试）。</summary>
    public const string Examples = """
        示例:
          pathx join --as unix usr local bin            # → usr/local/bin
          pathx join --as windows "C:\" Users alice     # → C:\Users\alice
          pathx join --as unix a b ../c                 # → a/c
          pathx join --as unix /a /b                    # → /a/b（演示后段绝对不重置）
        """;

    /// <summary>join 至少需要的段数（§2.7：少于 2 段属缺少必需参数 → 退出码 2）。</summary>
    private const int MinSegments = 2;

    public static Command Build(GlobalOptions globals)
    {
        // 可变参：System.CommandLine 无“至少 2”的 arity 形态，取 OneOrMore（0 段由解析层报缺失必需参数 → 2），
        // 段数下限在本命令 action 内校验为用法错误（同样退出码 2，双轨一致：不产出 JSON envelope）
        var segmentsArgument = new Argument<string[]>("segment")
        {
            Description = "要拼接的路径段（至少 2 段；根来自第一段，后段前导分隔符不重置整条路径）",
            Arity = ArgumentArity.OneOrMore,
        };
        var command = new Command("join", "词法拼接：各段之间插入符合风格的单个分隔符后套用与 normalize 相同的规范化（不触碰文件系统）");
        command.Arguments.Add(segmentsArgument);

        command.SetAction(parseResult =>
        {
            string[] segments = parseResult.GetRequiredValue(segmentsArgument);
            RunContext ctx = RunContext.From(parseResult, globals);
            if (segments.Length < MinSegments)
            {
                return CommandRuntime.UsageError(ctx, $"join: 至少需要 {MinSegments} 个路径段（当前 {segments.Length} 个）");
            }
            return CommandRuntime.RunSingle("join", ctx, () =>
            {
                // auto 分隔符判定扫描顺序：全部 <segment> 按位置从左到右，取首个出现的分隔符（§2.7/§2.1）
                char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, segments);
                CommandRuntime.VerboseNote(ctx, sep);
                return new JoinResult(segments, PathLexical.Join(segments, ctx.Style, sep));
            });
        });
        return command;
    }
}
