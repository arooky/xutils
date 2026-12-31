namespace Whichx;

/// <summary>
/// --help 附加段落：示例与退出码表（conventions §1.3 / §2）。
/// 每条示例与设计文档逐字一致且有对应测试（示例即契约，conventions §6）。
/// 子命令示例就近维护于命令类（Cli/Commands/），本类仅做 const 转发（编译期折叠，help 输出不变）。
/// </summary>
public static class HelpText
{
    /// <summary>退出码表（设计文档 §3；v0.2 起加入 --env 相关的 3 / 4；v0.5 起 -0/--zero 与 --json 互斥归入 2）。</summary>
    public const string ExitCodeTable = """
        退出码:
          0   成功（resolve 命中；path 检查未发现问题）
          1   结果为否（resolve 命令未命中；path 发现缺失或重复目录）
          2   用法错误（管理动作的多余参数、缺少必需名称/参数、非法 flag、互斥 flag 组合如 -0/--zero × --json）
          3   输入无效（命令名含路径分隔符/盘符/非法字符或为空串；--env 快照超限、格式或编码非法）
          4   资源不存在（--env 快照文件不存在）
        """;

    // 不把未经转义的查询名称拼进可复制的 Shell 命令。
    public const string ShellCheck = "在原终端核对，PowerShell 用 Get-Command -Name 名称 -All，Bash 用 type -t -- 名称。";

    /// <summary>root 命令的示例段。</summary>
    public const string RootExamples = """
        示例:
          需要 Git 在 PATH 中，也可将 git 换成已安装的命令。这里只查 PATH，不启动程序。
          whichx git
          whichx -a git                # 查看全部 git 路径
          whichx -a --why git          # 查明哪份安装排在前面
          whichx -a --why --trace git  # 再看链接与脚本的转发线索
          whichx -- path               # 查询名为 path 的命令
        """;

    public const string RootHelp = $"""
        whichx — 查找命令的完整路径，检查 PATH 中缺失或重复的目录。

        用法:
          whichx [选项] <名称>...
          whichx resolve <名称>... [选项]
          whichx path [--missing] [--duplicates]

        {RootExamples}

        常用选项:
          -a, --all       列出全部命中，默认只给选中路径
          --json          输出 JSON；多名称或 stdin 时每条一行
          --why           解释 PATH 首选与遮蔽原因
          --trace         查看转发线索，不执行候选
          --env <file>    JSON 中 path 必须是 PATH 原始字符串，不能使用 driftx 目录数组
                          普通文件，含 BOM 最多 8 MiB。可另给 pathext 字符串
                          path 和 pathext 不区分大小写，各自不能重复
          -0, --zero      输出路径以 NUL 结尾
          --read0         与 - 配合，按 NUL 读取 stdin 名称
          -q, --quiet     只给路径，抑制说明
          -v, --verbose   将查找说明写到 stderr，可叠加 -vv
          --no-color      禁用颜色
          -h, --help      查看帮助
          -V, --version   查看版本

        其他操作:
          resolve         查看候选、优先次序及文件信息
          path            检查 PATH；--missing / --duplicates 聚焦问题
          completion      生成 bash、zsh 或 pwsh 补全脚本
          man             输出完整手册

        名称与上述操作同名时，在名称前加 --。用 - 从标准输入逐行读取名称。
        只查 PATH，不运行命令。Unix 上跳过当前用户无权执行的文件。
        别名、函数和内建命令可能优先。{ShellCheck}
        """;

    public const string CompletionHelp = """
        为 Bash、Zsh 或 PowerShell 生成补全脚本。

        用法:
          whichx completion <bash|zsh|pwsh>

        选项:
          -h, --help  查看帮助
        """;

    public const string ManHelp = """
        输出 Whichx 完整手册，可保存到文件或交给 man 阅读器。

        用法:
          whichx man

        选项:
          -h, --help  查看帮助
        """;

    /// <summary>resolve 的示例段（转发 ResolveCommand.Examples，就近维护于命令类；含 stdin 批处理与 v0.2 扩展）。</summary>
    public const string ResolveExamples = ResolveCommand.Examples;

    /// <summary>path 的示例段（转发 PathCommand.Examples）。</summary>
    public const string PathExamples = PathCommand.Examples;

    /// <summary>completion 的示例段（转发 CompletionCommand.Examples）。</summary>
    public const string CompletionExamples = CompletionCommand.Examples;

    /// <summary>man 的示例段（转发 ManCommand.Examples）。</summary>
    public const string ManExamples = ManCommand.Examples;

    /// <summary>按命令名取"示例 + 退出码表"附加段。</summary>
    public static string ExtraFor(string commandName)
    {
        string examples = commandName switch
        {
            "resolve" => ResolveExamples,
            "path" => PathExamples,
            "completion" => CompletionExamples,
            "man" => ManExamples,
            _ => "",
        };
        string exit = commandName is "completion" or "man"
            ? "退出码: 0 成功；2 参数错误。"
            : "退出码: 0 成功；1 未命中或检查发现问题；2 参数错误。";
        return (examples.Length == 0 ? "" : $"{examples}\n\n") + $"{exit}\n完整选项、输入错误和退出码说明：whichx man";
    }
}
