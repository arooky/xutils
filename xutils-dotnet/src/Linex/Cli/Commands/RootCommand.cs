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
          将 notes.txt 换成自己的 UTF-8 文本文件，其他文件和目录同理。
          linex notes.txt
          linex --longer-than 80 notes.txt
          linex -v notes.txt
          超过 80 个 Unicode 标量才列出路径、行号和长度。-v 定位第一条最长行。
          末行没有换行也计入。不传路径会递归当前目录，管道文本请写 -。
          linex --json a.txt b.txt
          linex --extensions cs,md src/
          linex --histogram notes.txt
          通过管道提供文本，统计 UTF-8 字节、Unicode 标量和按空白划分的词数。
          linex --text-metrics -
          paths.bin 使用 UTF8，每个路径末尾写入一个 NUL 字节。
          linex --files0-from paths.bin --json
          下列重定向会创建或覆盖文件。
          linex --completion bash > linex-completion.bash
          linex --man > linex.1
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="globals"/> 经 out 回传，
    /// 供入口在解析错误路径读取 --no-color。
    /// </summary>
    internal static System.CommandLine.RootCommand Build(out GlobalOptions globals, bool includeArtifacts = true, string[]? args = null, string[]? literalPaths = null)
    {
        var root = new System.CommandLine.RootCommand(
            "统计文本行数、查找超长行，并汇总文件或目录。")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root, args);
        globals = attached;

        var pathArgument = new Argument<string[]>("path")
        {
            Description = "文件或目录；省略时统计当前目录，- 读取标准输入",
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
            Description = "查看版本",
            Recursive = true,
        });

        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Description = "查看用法和示例";
        helpOption.Action = new LinexHelpAction(root);

        if (includeArtifacts)
        {
            root.Subcommands.Add(CompletionCommand.Build(attached, root));
            root.Subcommands.Add(ManCommand.Build(attached, root));
        }

        root.SetAction(parseResult => CommandRuntime.Execute(parseResult, attached, pathArgument, literalPaths ?? []));
        return root;
    }
}
