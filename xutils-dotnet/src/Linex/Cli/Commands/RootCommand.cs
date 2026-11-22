using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Parsing;

namespace Linex;

/// <summary>
/// linex 根命令装配：统计入口保持 linex [options] [path...]。
/// includeArtifacts 为真时才挂上 completion / man，避免同名路径和选项值被当成命令。
/// 入口 Program 只负责 help/version 短路与解析错误输出。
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
          linex --text-metrics samples/fixtures/tree/src/main.cpp  附加字节、标量与空白分词
          linex -q --text-metrics samples/fixtures/tree/src/main.cpp  安静模式在四列后追加三项
          linex completion bash                                 输出 Bash 补全脚本
          linex man                                             输出 roff 手册页
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="globals"/> 经 out 回传，
    /// 供入口在解析错误路径读取 --no-color。
    /// </summary>
    internal static System.CommandLine.RootCommand Build(out GlobalOptions globals, bool includeArtifacts = true, string[]? args = null)
    {
        var root = new System.CommandLine.RootCommand(
            "linex — 统计文本行（总行、空行、非空、最长行）；可附加字节、标量与空白分词；可扫目录、列超长行、输出行长四桶；不是 cloc，也不是 wc")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root, args);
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
        root.Options.Add(new VersionOption("--version", "-V")
        {
            Action = new VersionAction(),
            Recursive = true,
        });

        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Action = new LinexHelpAction((HelpAction)helpOption.Action!);

        if (includeArtifacts)
        {
            root.Subcommands.Add(CompletionCommand.Build(attached));
            root.Subcommands.Add(ManCommand.Build(attached));
        }

        root.SetAction(parseResult => CommandRuntime.Execute(parseResult, attached, pathArgument));
        return root;
    }
}
