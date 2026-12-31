namespace Jsoncheck;

/// <summary>
/// --help 附加段落：示例与退出码表（conventions §1.3 / §2）。
/// 每条示例都是真实可运行形态且有对应测试（示例即契约，conventions §6）。
/// </summary>
internal static class HelpText
{
    internal const string Short = """
        jsoncheck  检查JSON文件或管道，提取字段

        用法  jsoncheck [选项] 文件，或用 - 读取管道

        示例  将 {"name":"demo"} 保存为 config.json
          jsoncheck config.json
          jsoncheck --get /name config.json

        第一条检查语法，第二条输出 "demo"。
        提取的值可能含敏感信息，分享前请核对。

          --assert 指针         检查指定节点是否存在
          --input-format jsonl  逐行检查，空行也会报错
          --quality             汇总 JSONL 整批质量
          --json                输出校验报告

        退出码 0 表示通过。失败时先排查，再处理原文。
        更多示例、规则和退出码见 jsoncheck --help
        """;

    /// <summary>示例段（转发 RootCommand.Examples，就近维护于命令装配处，conventions §14.2）。</summary>
    internal const string Examples = RootCommand.Examples;

    /// <summary>退出码表（conventions §2；jsoncheck 无自定义码段）。</summary>
    internal const string ExitCodeTable = """
        退出码:
          0    成功（结构相同；合法 JSON；多文件或 JSONL 则全部成功；空 JSONL 默认成功）
          1    结构不同或校验不通过（非法 JSON / 重复键 / 根类型不符 / 记录数不足 / 节点断言未通过 / Pointer 不存在或成员不唯一 / stdout 写失败）
          2    用法错误（含 --expect-type 缺值、非法值或重复指定；--sort-keys 缺 --pretty；--input-format 缺值、非法值或重复指定；jsonl 不能与 --pretty / --sort-keys 同用）
          3    输入无效（比较时语法错误、重名、两侧未找到子树 / 非法 UTF-8 / 连续缓冲超限 / 空路径 / 非法路径 / 非普通文件 / 非法 Pointer / 质量规则无效或越界）
          4    资源不存在
          5    权限不足
          多文件与 JSONL 最终退出码取各结果最大值
        """;

    /// <summary>"示例 + 退出码表"附加段。</summary>
    internal static string Extra => $"{Examples}\n\n省略文件或单独 - 读取标准输入；- 不与文件混用，-- 后可写减号开头的文件名。\n诊断中的键名、指针和摘录会转义控制字符与反斜杠。用 --json 读取原始字段。\n--pretty 仅用于单份JSON，与 --get 互斥；JSONL不支持美化或排序。\n--assert 可重复，检查节点存在或类型。值为 null 也算存在。不能与 --get、--pretty 或 --sort-keys 同用。\n--quality 配合 --input-format jsonl，按 --assert 或 --rules 汇总，省略断言则统计根类型。与 --baseline、--get 互斥。只显示输入序号、行号、声明的指针和错误码。\n--rules 只读一个普通文件，不能用 - 或混用 --assert、--expect-type、--duplicate-keys。可设 min_records 限制整批最低行数，non_empty 检查非空字符串，enums 限制可选字符串。格式与限额见 --man。\n--baseline 只读一份 JSON 基准，逐份比较文件。逐行比较请加 --input-format jsonl。仅显示路径和类型，键名可能敏感。\ndiff 只比较两个 JSON 文件的结构，数组按下标比较。相同返回 0，不同返回 1，输入无效返回 3。\n校验返回 0 表示全部通过，1 表示校验未通过；多文件/JSONL出错后继续处理。";
}
