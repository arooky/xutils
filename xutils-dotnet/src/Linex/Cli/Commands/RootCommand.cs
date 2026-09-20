using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Parsing;

namespace Linex;

/// <summary>
/// linex 根命令装配（平坦设计，无子命令，conventions §1.1）：全局选项 + [path...] 参数 +
/// -V/--version + --help + 执行动作一次性装配完整。入口 Program 只负责 help/version 短路与解析错误输出。
/// 注意：本类名与 System.CommandLine.RootCommand 同名，故对后者的引用一律全限定。
/// </summary>
internal static class RootCommand
{
    /// <summary>示例段（平坦设计：linex [options] [path...]）。示例即契约，就近维护于命令装配处。</summary>
    public const string Examples = """
        示例:
          linex samples/fixtures/tree/src/main.cpp          统计单个文件
          linex --extensions md --json samples/fixtures/tree  目录展开并按扩展名过滤
          linex --longer-than 10 samples/fixtures/tree/src/main.cpp  列出超过 10 个 rune 的行
          linex --histogram samples/fixtures/tree/src/main.cpp  按固定四桶输出行长分布
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="globals"/> 经 out 回传，
    /// 供入口在解析错误路径读取 --no-color。
    /// </summary>
    internal static System.CommandLine.RootCommand Build(out GlobalOptions globals)
    {
        var root = new System.CommandLine.RootCommand(
            "linex — 统计文本行（总行、空行、非空、最长行）；可扫目录、列超长行、输出行长四桶；不是 cloc")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root);
        globals = attached;

        var pathArgument = new Argument<string[]>("path")
        {
            Description = "文件或目录；省略则统计当前目录；- 表示从 stdin 读取整份文本",
            Arity = ArgumentArity.ZeroOrMore,
        };
        root.Arguments.Add(pathArgument);

        for (int i = root.Options.Count - 1; i >= 0; i--)
        {
            if (root.Options[i] is VersionOption)
            {
                root.Options.RemoveAt(i);
            }
        }
        root.Options.Add(new VersionOption("--version", "-V") { Action = new VersionAction() });

        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Action = new LinexHelpAction((HelpAction)helpOption.Action!);

        root.SetAction(parseResult => CommandRuntime.Execute(parseResult, attached, pathArgument));
        return root;
    }
}
