namespace Envx;

/// <summary>任务示例与变量查询的业务结果；完整错误表放手册。</summary>
internal static class HelpText
{
    internal const string Examples = RootCommand.Examples;
    internal static string Extra => $"{Examples}\n\n查询结果：0 已设置（含空值），1 未设置。\n减号开头的变量名放在 -- 后。\n--file - 读到输入结束；Windows终端可按 Ctrl+Z 后回车结束。";
}
