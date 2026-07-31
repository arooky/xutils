using System.CommandLine;

namespace Pathx;

/// <summary>basename 子命令：末组件提取（设计文档 §2.4）。纯词法，不做 .. 折叠。</summary>
internal static class BasenameCommand
{
    /// <summary>basename 的示例段（设计文档 §2.4 basename 代码块；v0.4 追加 NUL 读入 + JSONL 一条，§2.6）。</summary>
    public const string Examples = """
        示例:
          pathx basename "src/archive.tar.gz" --strip .gz      # → archive.tar
          pathx basename "C:\proj\Main.TXT" --strip .txt       # → Main.TXT（Ordinal，不移除）
          find . -name '*.cpp' | pathx basename - --strip .cpp -0 | xargs -0 -n1 echo
          find . -print0 | pathx basename - --read0 --json     # NUL 读入 + JSONL
        """;

    public static Command Build(GlobalOptions globals)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "要提取末组件的路径；使用 - 从 stdin 逐行读入",
        };
        var stripOption = new Option<string?>("--strip")
        {
            Description = "移除的尾部后缀（Ordinal 大小写敏感；整名相等或不匹配时原样返回，GNU basename -s 行为）",
            HelpName = "suffix",
        };
        var command = new Command("basename", "末组件提取：剥除尾部分隔符后取最后一个组件，可选移除后缀（纯词法，不做 .. 折叠）");
        command.Arguments.Add(pathArgument);
        command.Options.Add(stripOption);

        command.SetAction(parseResult =>
        {
            string path = parseResult.GetRequiredValue(pathArgument);
            string? strip = parseResult.GetValue(stripOption);
            RunContext ctx = RunContext.From(parseResult, globals);
            if (strip is { Length: 0 })
            {
                // 空后缀既无意义也易由 shell 变量展开事故产生 → 显式用法错误（§2.4 basename）
                return CommandRuntime.UsageError(ctx, "basename: --strip 后缀不能为空");
            }

            BasenameResult Compute(string input)
            {
                char sep = PathLexical.DetectSeparator(ctx.Style, PathLexical.NativeSeparator, input);
                return PathLexical.Basename(input, ctx.Style, sep, strip);
            }

            return path == "-"
                ? CommandRuntime.RunStdinBatch(ctx, Compute)
                : CommandRuntime.RunSingle("basename", ctx, () => Compute(path));
        });
        return command;
    }
}
