namespace Pathx;

/// <summary>
/// --help 附加段落：示例与退出码表（conventions §1.3 / §2）。
/// 每条示例都真实可运行且有对应测试（示例即契约，conventions §6）。
/// </summary>
public static class HelpText
{
    /// <summary>退出码表（设计文档 §3；4 / 5 仅由 resolve 与 same --physical 产生）。</summary>
    public const string ExitCodeTable = """
        退出码:
          0   成功（含 same 判定为“相同”、isabs 判定为“绝对”、relative --base 回退输出绝对路径、man 成功输出、--read0 空流 0 条记录）
          1   结果为否（same 不同；isabs 相对；relative 跨根无相对路径，含 --base 下 from/to 跨根）
          2   用法错误（未知子命令、缺少必需参数、非法 flag、互斥选项组合含 -0 与 --json 并用、向不适用命令传 --as/-0/--json、--strip 空值或重复、非批处理或不适用命令传 --read0、man 多余参数）
          3   输入无效（空路径或空 base、--read0 空记录、不支持的转换组合、非 file URI、非法 URI 编码、符号链接循环、cmd 下不可引用）
          4   资源不存在（resolve / same --physical 的路径含中间组件不存在）
          5   权限不足（resolve / same --physical 遇到无权访问的中间目录）
        """;

    /// <summary>root 命令的示例段。</summary>
    public const string RootExamples = """
        示例:
          pathx normalize "./src/../src/main.cpp"              # → src/main.cpp
          pathx split "D:\Project\src\main.cpp" --json         # 结构拆分的机器轨输出
        """;

    /// <summary>normalize 的示例段（v0.4 追加全 NUL 管道一条，设计文档 §2.6 --read0 代码块）。</summary>
    public const string NormalizeExamples = """
        示例:
          pathx normalize "./src/../src/main.cpp"              # → src/main.cpp
          pathx normalize "C:\proj\.\a\..\b\"                  # → C:\proj\b
          pathx normalize "C:/proj/./a/../b" --as windows      # → C:\proj\b
          find . -name '*.cpp' -print0 | pathx normalize - --read0 -0 | xargs -0 -n1 echo
        """;

    /// <summary>absolute 的示例段。</summary>
    public const string AbsoluteExamples = """
        示例:
          pathx absolute "src\Program.cs" --base "D:\Project"  # → D:\Project\src\Program.cs
          pathx absolute "D:\data\..\logs" --base "C:\ignored" # 已带根仅规范化 → D:\logs
        """;

    /// <summary>relative 的示例段（v0.3 追加 --base 两条，设计文档 §2.4）。</summary>
    public const string RelativeExamples = """
        示例:
          pathx relative "D:\Project\src" "D:\Project\tests"   # → ..\tests
          pathx relative "/a/b" "/a/c/d"                       # → ../c/d
          pathx relative "D:\proj\src" "D:\proj\docs" --base "D:\proj"   # → ..\docs（to 在 base 下）
          pathx relative "D:\proj\src" "D:\other\lib" --base "D:\proj"   # → D:\other\lib（回退绝对，退出码 0）
        """;

    /// <summary>split 的示例段。</summary>
    public const string SplitExamples = """
        示例:
          pathx split "D:\Project\src\main.cpp"                # 人类轨：对齐的键值块
          pathx split "archive.tar.gz" --json                  # extensions 为 ["tar","gz"]
        """;

    /// <summary>isabs 的示例段。</summary>
    public const string IsAbsExamples = """
        示例:
          pathx isabs "C:\proj\a"                              # → true（退出码 0）
          pathx isabs "../x"                                   # → false（退出码 1）
          pathx isabs "C:\a" --as unix                         # → false（POSIX 规则下是单一相对组件）
        """;

    /// <summary>same 的示例段。</summary>
    public const string SameExamples = """
        示例:
          pathx same "C:\X\a" "c:\x\a"                         # 词法模式 → same（退出码 0）
          pathx same "/A" "/a" --ci                            # 强制忽略大小写 → same
          pathx same "/A" "/a"                                 # Unix 根默认大小写敏感 → different（退出码 1）
        """;

    /// <summary>resolve 的示例段。</summary>
    public const string ResolveExamples = """
        示例:
          pathx resolve "."                                    # → 当前目录的物理绝对路径
          pathx resolve "./current" --json                     # is_symlink 标识输入本身是否为链接
        """;

    /// <summary>convert 的示例段。</summary>
    public const string ConvertExamples = """
        示例:
          pathx convert "C:\Users\User\Project" --to wsl        # → /mnt/c/Users/User/Project
          pathx convert "/mnt/d/data" --to windows             # → D:\data
          pathx convert "D:\x" --to wsl --preserve-case        # → /mnt/D/x
        """;

    /// <summary>uri 的示例段。</summary>
    public const string UriExamples = """
        示例:
          pathx uri "D:\a b.txt"                               # → file:///D:/a%20b.txt
          pathx uri --decode "file:///D:/a%20b.txt"            # → D:\a b.txt
          pathx uri "\\server\share\x"                         # → file://server/share/x
        """;

    /// <summary>quote 的示例段。</summary>
    public const string QuoteExamples = """
        示例:
          pathx quote "D:\Program Files\App" --shell powershell # → 'D:\Program Files\App'
          pathx quote "/tmp/a b's file" --shell bash           # → '/tmp/a b'\''s file'
          pathx quote "a b" --shell bash --raw                 # → a\ b
        """;

    /// <summary>basename 的示例段（设计文档 §2.4 basename 代码块；v0.4 追加 NUL 读入 + JSONL 一条，§2.6）。</summary>
    public const string BasenameExamples = """
        示例:
          pathx basename "src/archive.tar.gz" --strip .gz      # → archive.tar
          pathx basename "C:\proj\Main.TXT" --strip .txt       # → Main.TXT（Ordinal，不移除）
          find . -name '*.cpp' | pathx basename - --strip .cpp -0 | xargs -0 -n1 echo
          find . -print0 | pathx basename - --read0 --json     # NUL 读入 + JSONL
        """;

    /// <summary>completion 的示例段（设计文档 §2.4 completion 代码块）。</summary>
    public const string CompletionExamples = """
        示例:
          pathx completion bash >> ~/.bashrc        # 写入 profile
          pathx completion pwsh >> $PROFILE         # PowerShell 7+ profile
        """;

    /// <summary>man 的示例段（设计文档 §2.6 man 代码块）。</summary>
    public const string ManExamples = """
        示例:
          pathx man > pathx.1                       # 生成 man 页源文件
          pathx man | man -l -                      # Linux 下直接预览（man-db 的 -l 读 stdin）
        """;

    /// <summary>
    /// 不接受 --as 的命令在帮助中显式声明：全局 --as 对所有子命令可见（以支持
    /// `pathx --as unix normalize ...` 的前置写法），但向不适用命令传入仍以退出码 2 报错（§2.3 适用矩阵）。
    /// </summary>
    public const string AsUnsupportedNote = """
        注意:
          本命令不接受 --as（全局选项对所有子命令可见）：显式传入将以退出码 2 报用法错误。
        """;

    /// <summary>completion 不接受任何输入/输出形态选项：输出是脚本工件而非路径数据（§2.4/§2.6 适用矩阵）。</summary>
    public const string CompletionUnsupportedNote = """
        注意:
          本命令不接受 --json / --as / -0 / --read0（输出是脚本工件）：显式传入将以退出码 2 报用法错误。
        """;

    /// <summary>man 同 completion 同组同规则：输出是文档工件而非路径数据（§2.6 适用矩阵）。</summary>
    public const string ManUnsupportedNote = """
        注意:
          本命令不接受 --json / --as / -0 / --read0（输出是文档工件）：显式传入将以退出码 2 报用法错误。
        """;

    /// <summary>按命令名取"示例 + 退出码表"附加段。</summary>
    public static string ExtraFor(string commandName)
    {
        string examples = commandName switch
        {
            "normalize" => NormalizeExamples,
            "absolute" => AbsoluteExamples,
            "relative" => RelativeExamples,
            "split" => SplitExamples,
            "isabs" => IsAbsExamples,
            "same" => SameExamples,
            "resolve" => ResolveExamples,
            "convert" => ConvertExamples,
            "uri" => UriExamples,
            "quote" => QuoteExamples,
            "basename" => BasenameExamples,
            "completion" => CompletionExamples,
            "man" => ManExamples,
            _ => RootExamples,
        };
        // resolve / convert / uri / quote 不接受 --as（same 仅 --physical 模式不接受，已写入选项描述）；
        // completion / man 连 --json / -0 / --read0 也不接受（§2.4/§2.6 适用矩阵）
        string note = commandName switch
        {
            "resolve" or "convert" or "uri" or "quote" => $"\n\n{AsUnsupportedNote}",
            "completion" => $"\n\n{CompletionUnsupportedNote}",
            "man" => $"\n\n{ManUnsupportedNote}",
            _ => "",
        };
        return $"{examples}{note}\n\n{ExitCodeTable}";
    }
}
