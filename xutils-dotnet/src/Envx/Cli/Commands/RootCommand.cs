using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Parsing;

namespace Envx;

/// <summary>
/// envx 根命令装配（平坦设计，无子命令，conventions §1.1）：全局选项 + name 参数 +
/// -V/--version + --help + 执行动作一次性装配完整。入口 Program 只负责 help/version 短路与解析错误输出。
/// 注意：本类名与 System.CommandLine.RootCommand 同名，故对后者的引用一律全限定。
/// </summary>
internal static class RootCommand
{
    /// <summary>示例段（平坦设计：envx [options] [name]）。示例即契约，就近维护于命令装配处。</summary>
    public const string Examples = """
        示例:
          envx
          envx PATH
          envx --target process PATH
          envx --file .env
          envx --file .env FOO
          envx --file -
          envx --file - FOO
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="globals"/> 经 out 回传，
    /// 供入口在解析错误路径读取 --no-color。
    /// </summary>
    internal static System.CommandLine.RootCommand Build(out GlobalOptions globals)
    {
        var root = new System.CommandLine.RootCommand(
            "envx — 查看指定目标或 KEY=VALUE 文本中的变量是否存在及其值，或列出全部变量；--file - 读原始 stdin；可选拆分 PATH 类变量")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root);
        globals = attached;

        var nameArgument = new Argument<string?>("name")
        {
            Description = "环境变量名；省略则列出指定目标环境块全部变量",
            Arity = ArgumentArity.ZeroOrOne,
        };
        root.Arguments.Add(nameArgument);

        for (int i = root.Options.Count - 1; i >= 0; i--)
        {
            if (root.Options[i] is VersionOption)
            {
                root.Options.RemoveAt(i);
            }
        }
        root.Options.Add(new VersionOption("--version", "-V") { Action = new VersionAction() });

        HelpOption helpOption = root.Options.OfType<HelpOption>().First();
        helpOption.Action = new EnvxHelpAction((HelpAction)helpOption.Action!);

        root.SetAction(parseResult => CommandRuntime.Execute(parseResult, attached, nameArgument));
        return root;
    }
}
