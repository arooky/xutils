namespace Kvx;

/// <summary>
/// --help 附加段落：示例与退出码表（conventions §1.3 / §2）。
/// 命令示例以命令类内 Examples 为唯一源（conventions §14.2）。
/// </summary>
internal static class HelpText
{
    /// <summary>根命令示例（示例即契约，每条有对应测试）。</summary>
    internal const string RootExamples = """
        示例:
          新建 app.env，写入 DB_HOST=localhost。先检查配置，再取出主机名。
          kvx inspect app.env
          kvx get app.env DB_HOST
          其余读取示例需要对应格式的文件，app.ini 中请在 [database] 下设置 host。
          kvx get app.ini database.host
          kvx inspect --format toml app.toml
          kvx inspect --format auto app.toml
          kvx inspect --format yaml app.yaml
          模板 .env.example 中写入 PORT=，在 .env 中写入 PORT=8080。
          kvx check --template .env.example .env
          kvx completion bash
          kvx man
        """;

    internal const string InspectExamples = InspectCommand.Examples;
    internal const string GetExamples = GetCommand.Examples;
    internal const string CheckExamples = CheckCommand.Examples;
    internal const string DiffExamples = DiffCommand.Examples;
    internal const string CompletionExamples = CompletionCommand.Examples;
    internal const string ManExamples = ManCommand.Examples;

    /// <summary>退出码表（conventions §2；kvx 无自定义码段）。</summary>
    internal const string ExitCodeTable = """
        退出码:
          0    成功（inspect 解析成功；get 键存在；diff 映射相同；check 通过）
          1    结果为否（get 键不存在；diff 映射不同；check 未通过）
          2    用法错误（含 --format auto 遇到 stdin '-' 或 diff 两侧推断方言不同）
          3    输入无效（非法行 / 非法 UTF-8 / 非普通文件 / --format auto 不支持的后缀）
          4    资源不存在
          5    权限不足
        """;

    internal static string ExtraFor(string commandName)
    {
        string examples = commandName switch
        {
            "inspect" => InspectExamples,
            "get" => GetExamples,
            "diff" => DiffExamples,
            "check" => CheckExamples,
            "completion" => CompletionExamples,
            "man" => ManExamples,
            _ => RootExamples,
        };
        if (commandName == "check")
            return examples + "\n\n缺失或任一侧重复返回 1，全部通过返回 0。默认允许额外键和空值。类型只检查目标的文本，不推断模板值。\n模板和目标共用格式，使用规则文件时 --format 仅作用于目标。auto 不接受标准输入。\n规则必须列出 required 数组，可选 types 对象及 non_empty、reject_extra 布尔值。-v 和 --json 也不输出值，不能与 --reveal 同用。";
        return examples + (commandName == "get" ? "\n\n键存在返回0，不存在返回1。" : commandName == "diff" ? "\n\n映射相同返回0，有差异返回1。--keys-only 仅按键和出现次数判断，忽略值变化，-v 和 JSON 也不显示值。" : "");
    }
}
