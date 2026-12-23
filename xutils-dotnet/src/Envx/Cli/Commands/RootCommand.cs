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
          先查询当前进程的 PATH，再按目录拆分。公开结果前请检查敏感路径。
          envx PATH
          envx --split PATH
          只检查状态，不显示变量值。第二条要求 .env 里的 FOO 和 EMPTY 都非空。
          envx --check PATH ENVX_DEMO
          envx --check --non-empty --file .env FOO EMPTY
          在 names.txt 每行写一个变量名，或用 - 从管道读取同样的清单。
          envx --check --names-from names.txt
          envx --check --non-empty --names-from - --json
          先在 .env 中写入 FOO=demo，或将同样的文本通过管道传给 --file -。
          envx --file .env FOO
          envx --file - FOO
          envx -q
          下列重定向会创建或覆盖文件。
          envx --completion bash > envx-completion.bash
          envx --man > envx.1
        """;

    /// <summary>
    /// 构建完整装配的根命令。<paramref name="globals"/> 经 out 回传，
    /// 供入口在解析错误路径读取 --no-color。
    /// </summary>
    internal static System.CommandLine.RootCommand Build(out GlobalOptions globals)
    {
        var root = new System.CommandLine.RootCommand(
            "查询变量、从配置文本取值或检查 PATH。不加 --check 且省略名称会列出全部变量值。")
        {
            TreatUnmatchedTokensAsErrors = true,
        };
        GlobalOptions attached = GlobalOptions.AttachTo(root);
        globals = attached;

        var nameArgument = new Argument<string[]>("name")
        {
            Description = "查询一个变量，或用 --check 检查一个或多个名字",
            Arity = ArgumentArity.ZeroOrMore,
        };
        root.Arguments.Add(nameArgument);
        root.Validators.Add(result =>
        {
            if (result.GetResult(attached.Check) is null && result.GetResult(nameArgument) is { Tokens.Count: > 1 })
                result.AddError("查询只接受一个变量名。要检查多个名字，请使用 --check。");
        });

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
        helpOption.Action = new EnvxHelpAction();

        root.SetAction(parseResult => DocumentationMode.TryExecute(parseResult, attached, nameArgument)
            ?? CommandRuntime.Execute(parseResult, attached, nameArgument));
        return root;
    }
}
