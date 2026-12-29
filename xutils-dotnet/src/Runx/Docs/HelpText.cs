namespace Runx;

internal static class HelpText
{
    internal const string Quick = """
        runx  运行命令，查看退出码、耗时和两路输出大小

        用法  runx [选项] -- 命令 [参数...]

        示例  确认 runx 在 PATH 中，先预览再运行
          runx --dry-run -- runx --version
          runx -- runx --version

        --dry-run    只预览，不启动命令
        --tee        同时查看两路输出
        --out 目录   保存记录，写文件前请选新目录
        --context    另记工作目录、平台和程序路径依据
        --json       输出机器可读报告

        记录中的参数和输出可能含秘密，请妥善保管。
        子进程失败时 runx 返回 1，原退出码见报告。

        完整选项看 runx --help，比较记录看 runx compare --help
        """;

    internal const string Root = """
        运行一条命令并报告结果。用 --out 保存记录，之后可查看或导出输出。

        用法:
          runx [选项] -- COMMAND [ARGS...]
          runx show <dir> [选项]
          runx output <dir> [选项]
          runx compare BEFORE AFTER [--byte-diff] [--text-diff] [--json]
          runx --completion <bash|zsh|pwsh>
          runx --man

        示例:
          先确认 runx 在 PATH 中。第一条会启动一次 runx 查询版本。
          runx -- runx --version
          以下执行示例需要 dotnet，启动前请确认命令安全。
          runx -- dotnet --version
          runx --json -- dotnet --version
          runx --tee -- dotnet --version
          --env 会显示环境变量，可能包含密钥。
          runx --env --json -- dotnet --version
          runx --tail-bytes 256 --json -- dotnet --version
          runx --tail-bytes 256 -- dotnet --version
          每次保存请使用新目录。show 和 output 只读取这次记录。
          runx --out runx-out -- dotnet --version
          以下示例另存工作目录、平台和映像路径，路径可能敏感。
          runx --context --out before -- dotnet --version
          runx show runx-out --json
          runx output runx-out --stream stdout --offset 0 --limit 4 --json
          runx output runx-out --stream stderr -q
          下列重定向会创建或覆盖文件。
          runx --completion bash > runx-completion.bash
          runx --man > runx.1

        执行选项:
          --out <dir>        保存 stdout、stderr 和 run.json，已有同名项时拒绝启动
          --timeout <时长>   到期停止命令，如500ms、5s、1m30s
          --context          用 -v 或 --json 查看启动目录、平台、路径和依据，随记录保存
          --tee              实时把两路输出作为UTF8文本显示到stderr
          --env              显式把继承环境加入JSON报告，可能含秘密
          --tail-bytes <N>    报告每一路最后N字节，1..1048576；可能含秘密
          --dry-run          检查已有目录的冲突，不启动、不写记录
          --json             输出JSON报告
          -q, --quiet        只输出子进程退出码
          -v, --verbose      显示命令和记录路径
          --no-color         禁用颜色
          -h                 查看简明用法
          --help             查看完整选项和示例
          -V, --version      查看版本

        执行成功返回0，子进程失败或取消返回1，超时返回124；不透传子进程退出码。
        -- 后的命令不经 shell 解释。用 --out 保存原始字节。
        run.json 超过 1 MiB 时返回 3。命令已执行，本次记录未保存。
        记录中的argv可能含秘密。show/output/compare只读历史，不重新执行命令。
        run.json 编码损坏时返回 3（invalid_record），不会导出捕获内容。
        已有同名项或 .runx-incomplete 时返回 3，请改用新目录。
        若命令已启动但记录失败，请保留现场、核对执行结果，不要自动重跑。
        新版记录核验两路内容，旧记录仅验长度。
        compare 比较命令、参数和退出状态，默认定位两路输出的首差字节，忽略耗时波动。
        可给 compare 提供 Driftx 和 Whichx 报告做脱敏诊断，参见 runx compare --help。
        """;

    internal const string Compare = """
        比较两次执行的命令、参数、退出状态和两路原始输出。只读记录，不重跑或展示正文。

        用法:
          runx compare BEFORE AFTER [选项]

        先看退出状态，再看 stdout 和 stderr。即使长度相同也按内容比较。
        默认分别给出首差字节偏移，从 0 开始，与 output --offset 一致。
        一侧是另一侧的完整前缀时取短流长度。相同流的 JSON 偏移为 null。

        选项:
          --byte-diff        兼容旧用法，首差偏移已默认提供
          --text-diff        每路检查前 65536 字节，给出首个差异行号，略过含 NUL 或无效 UTF-8 的前缀
          --drift-report FILE  读取 driftx diff --json 的单份结果，仅显示范围与差异摘要
          --which-before FILE  前次 whichx --json 查找结果，查询名须与前次 argv[0] 相同
          --which-after FILE   后次查找结果，须成对提供，查询名须与后次 argv[0] 相同
          --json             输出结构化比较结果
          -q, --quiet        仅显示一致或有差异
          -v, --verbose      增加记录版本
          --no-color         禁用颜色
          -h, --help         查看用法和示例

        一致返回 0，差异返回 1。耗时变化仅作参考。v1 仅验长度，v2 校验两路完整内容。
        仅离线读取显式提供的报告，每份最多 1 MiB。报告诊断不影响结论，不显示路径或变量名值。
        查找路径按原文比较，大小写也有区别。拼写不同不能证明是不同文件。
        未采集的上下文无法事后补齐。未知用 null，不能据此推断目录或程序路径相同。
        没有环境基线时，可用 driftx verify 核对项目要求。查找报告应在当时用 whichx --json 生成。
        只报告上下文变化和路径来源，上下文不影响结论。
        用法错误 2，记录无效或未发布 3，记录不存在 4，权限不足 5，比较读写失败 10。
        """ + "\n\n" + CompareCommand.Examples;

    internal const string Show = """
        查看已有执行记录，可附带捕获输出的最后几个字节。

        用法:
          runx show <dir> [选项]

        选项:
          --tail-bytes <N>    读取每一路最后N字节，1..1048576；可能含秘密
          --json             输出JSON报告
          -q, --quiet        只输出记录中的子进程退出码
          -v, --verbose      显示记录中的命令与路径
          --no-color         禁用颜色
          -h, --help         查看用法和示例

        示例（先运行 runx --out runx-out -- dotnet --version）:
          runx show runx-out --json
          runx show runx-out --tail-bytes 256

        -v 或 --json 可查看已有上下文。process_image 为观察到的映像，explicit_path 仅按参数推断。
        只读记录，不启动命令。记录即使显示失败或超时，读取成功仍返回0。
        """;

    internal const string Output = """
        预览或导出记录目录中的历史输出。

        用法:
          runx output <dir> [选项]

        选项:
          --stream <stdout|stderr>  选择捕获流，默认stdout
          --offset <N>              起始字节偏移，默认0
          --limit <N>               最多读取1..1048576字节，预览默认4096
          --raw                     向管道或文件导出原字节；省略limit时到EOF
          --json                    输出范围、base64和文本，与raw互斥
          -q, --quiet               只显示转义后的预览文本
          -v, --verbose             向stderr显示读取元数据
          --no-color                禁用颜色
          -h, --help                查看用法和示例

        示例（先运行 runx --out runx-out -- dotnet --version）:
          runx output runx-out --stream stdout --offset 0 --limit 4 --json
          runx output runx-out --stream stderr -q
          runx output runx-out --raw > captured.bin

        raw不能直接写终端。读取成功返回0，不透传历史命令的退出码。
        预览和base64可能含秘密；raw中途失败时已输出字节无法撤回。
        """;

    internal const string ExitCodeTable = """
        退出码:
          0    执行成功、dry-run或历史读取成功
          1    子进程失败、取消或输出I/O失败
          2    用法错误
          3    输入或记录无效
          4    命令或记录不存在
          5    权限不足
          124  超时
        """;
}
