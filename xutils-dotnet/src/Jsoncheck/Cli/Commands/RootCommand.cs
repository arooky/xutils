using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Parsing;

namespace Jsoncheck;

/// <summary>
/// jsoncheck 根命令装配（平坦设计，无子命令，conventions §1.1）：全局选项 + [file...] 参数 +
/// -V/--version + --help + 执行动作一次性装配完整。入口 Program 只负责 help/version 短路与解析错误输出。
/// 注意：本类名与 System.CommandLine.RootCommand 同名，故对后者的引用一律全限定。
/// </summary>
internal static class RootCommand
{
    /// <summary>示例段（平坦设计：jsoncheck [options] [file...]）。示例即契约，就近维护于命令装配处。</summary>
    public const string Examples = """
        示例:
          jsoncheck config.json          校验文件中的 JSON
          jsoncheck --json -             从 stdin 读取并输出 envelope
          jsoncheck --pretty config.json 只读美化打印到 stdout
          jsoncheck --duplicate-keys dup.json  报告重复对象键
          jsoncheck a.json b.json        逐份校验两份 JSON
          jsoncheck good.json bad.json   一份非法则最终退出 1
          jsoncheck --get /a/b           从 stdin 取出 /a/b（如 {"a":{"b":1}} → 1）
          jsoncheck --expect-type object config.json  断言根类型为 object
          jsoncheck --pretty --sort-keys config.json  按键名排序后美化打印
          jsoncheck --input-format jsonl events.jsonl  逐条校验 JSON Lines
          jsoncheck --input-format jsonl --get /ok -   从每条记录取出 /ok
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="globals"/> 经 out 回传，
    /// 供入口在解析错误路径读取 --no-color。
    /// </summary>
    internal static System.CommandLine.RootCommand Build(out GlobalOptions globals)
    {
        var root = new System.CommandLine.RootCommand(
            "jsoncheck — 校验 JSON 语法与基本结构（文件或 stdin，可多文件；可按 JSON Lines 逐条校验），可选根类型断言、美化打印（可按键排序）、重复键报告与 JSON Pointer 只读取出；只校验、不写回、不是 jq")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root);
        globals = attached;

        var fileArgument = new Argument<string[]>("file")
        {
            Description = "JSON 文件路径；可多个；省略或单独 - 表示 stdin。默认整份文档；--input-format jsonl 时按行分帧",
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
        root.Options.Add(new VersionOption("--version", "-V") { Action = new VersionAction() });

        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Action = new JsoncheckHelpAction((HelpAction)helpOption.Action!);

        root.SetAction(parseResult => CommandRuntime.Execute(parseResult, attached, fileArgument));
        return root;
    }
}
