using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Parsing;

namespace Jsoncheck;

/// <summary>
/// jsoncheck 根命令装配（保留平坦校验和显式比较，conventions §1.1）：全局选项 + [file...] 参数 +
/// -V/--version + --help + 执行动作一次性装配完整。入口 Program 只负责 help/version 短路与解析错误输出。
/// 注意：本类名与 System.CommandLine.RootCommand 同名，故对后者的引用一律全限定。
/// </summary>
internal static class RootCommand
{
    /// <summary>示例段（平坦设计：jsoncheck [options] [file...]）。示例即契约，就近维护于命令装配处。</summary>
    public const string Examples = """
        示例:
          准备 config.json，例如 {"name":"小明"}。其他文件名可换成自己的路径。
          jsoncheck config.json
          jsoncheck a.json b.json
          使用 - 时通过管道传入一份 JSON。
          jsoncheck --json -
          jsoncheck --pretty --sort-keys config.json
          jsoncheck --get /name config.json
          jsoncheck --assert /name --assert string:/name config.json
          events.jsonl 每行一份 JSON，例如 {"ok":true}。
          jsoncheck --input-format jsonl --get /ok events.jsonl
          jsoncheck --input-format jsonl --quality --assert boolean:/ok --sample-limit 5 events.jsonl --json
          将 {"schema":"jsoncheck.rules.v1","assertions":["boolean:/ok"]} 保存为 rules.json。
          jsoncheck --input-format jsonl --quality --rules rules.json events.jsonl
        """ + "\n" + DiffCommand.Examples + "\n" + BaselineCommand.Examples + "\n" + """
          下列重定向会创建或覆盖文件。
          jsoncheck --completion bash > jsoncheck-completion.bash
          jsoncheck --man > jsoncheck.1
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="globals"/> 经 out 回传，
    /// 供入口在解析错误路径读取 --no-color。
    /// </summary>
    internal static System.CommandLine.RootCommand Build(out GlobalOptions globals, string[]? literalFiles = null)
    {
        var root = new System.CommandLine.RootCommand(
            "检查JSON文件或标准输入，支持多文件和JSONL逐条校验。")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root);
        globals = attached;

        var fileArgument = new Argument<string[]>("file")
        {
            Description = "JSON文件路径；省略或单独 - 读取标准输入",
            Arity = ArgumentArity.ZeroOrMore,
        };
        root.Arguments.Add(fileArgument);

        for (int i = root.Options.Count - 1; i >= 0; i--)
        {
            if (root.Options[i] is VersionOption)
            {
                root.Options.RemoveAt(i);
            }
        }
        root.Options.Add(new VersionOption("--version", "-V") { Action = new VersionAction(), Description = "查看版本" });

        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Description = "查看用法和示例";
        helpOption.Action = new JsoncheckHelpAction();

        root.SetAction(parseResult => CommandRuntime.Execute(parseResult, attached, fileArgument, literalFiles ?? []));
        return root;
    }
}
