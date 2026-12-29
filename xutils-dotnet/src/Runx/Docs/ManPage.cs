namespace Runx;

internal static class ManPage
{
    internal static string Text => $"""
        .TH RUNX 1 "2026-12-29" "runx {JsonOut.ToolVersion}" "用户命令"
        .mso zh.tmac
        .ad l
        .SH 名称
        runx \- 执行命令、保存记录并只读查看输出
        .SH 用法
        .nf
        runx [options] -- COMMAND [ARGS...]
        runx show <dir> [options]
        runx output <dir> [options]
        runx compare BEFORE AFTER [--byte-diff] [--text-diff] [options]
        runx --completion <bash|zsh|pwsh>
        runx --man
        .fi
        .SH 执行
        不经shell，以argv启动一条命令。stdin继承；stdout/stderr捕获原始字节，stdout只放报告。
        --out保存stdout、stderr及v2 run.json。已有任一同名项或 .runx-incomplete 时返回 3（invalid_out），不启动命令，请改用新目录。记录不保存环境值与尾段；argv和捕获内容仍可能含秘密。
        run.json 按 UTF-8 字节计数，含末尾换行，最多 1 MiB。超限返回 3（invalid_out）。命令已执行，两路捕获已写入。重试前请检查执行结果。
        --context 在报告和记录中附加 context，含 working_directory、platform、executable_path 和 path_source。用 -v 或 --json 查看，路径可能敏感。process_image 为观察到的映像（可能是解释器），explicit_path 仅按命令参数推断，unavailable 表示未知。
        --timeout接受低于4294967295毫秒的正时长，如500ms、5s、1m30s，覆盖等待与捕获排空。到期或取消终止仍可登记的进程树；不承诺控制任意脱离的daemon。未指定timeout不添加截止。
        --tee实时将两路输出UTF8替换解码到stderr，捕获字节不变。--env显式把继承环境加入当前JSON报告。--tail-bytes接受1..1048576，报告各流原始末尾字节、base64与替换解码文本。base64不是脱敏。
        --dry-run检查已有目录的同名项，不启动、不写文件，但--env仍按要求读取环境。--json输出同一模型；-q仅退出码，-v增加命令与路径；--no-color禁用颜色，NO_COLOR及非TTY也禁色；-V版本。
        单独 runx -h 显示一屏简明用法，可同时指定 --no-color。runx --help 显示完整参考。子命令的 -h 与 --help 显示本级帮助。
        写入前独占目录并设置 .runx-incomplete，发布后移除。中断或失败后请保留现场，检查命令副作用。确认需要重试时改用新目录。
        .SH 历史读取
        run.json 按 UTF-8 严格读取，兼容 UTF-8 BOM 和带 BOM 的 UTF-16、UTF-32。编码损坏返回 3（invalid_record），不导出捕获内容。捕获文件可包含任意字节。
        show只读记录，支持--tail-bytes/--json/-q/-v/--no-color；拒绝执行选项与执行分隔符。读取成功返回0，即使原命令失败或超时。
        output读取已存stdout或stderr；--stream默认stdout，--offset默认0，--limit默认4096。数值只接受ASCII十进制，offset最大Int64.MaxValue，limit限1..1048576。超EOF返回空范围。--raw必须重定向且不能与JSON组合，未指定limit时固定缓冲导出到EOF，原字节不转码。预览转义控制字符。-v元数据写stderr。
        output拒绝最终链接和非普通记录子项，核对schema、记录版本和捕获长度；记录来自单独文件，不保证整体原子快照或内容认证。中途失败已导出的字节不能撤回。不执行记录中的命令，不迁移或修改记录。
        关键字段重复、时间为负或超时、取消、退出码和错误相互冲突时拒绝记录。
        新记录使用 stdout_sha256 和 stderr_sha256 校验完整内容。v1 旧记录只校验长度。摘要不能证明来源。
        .SH 比较
        compare 只读两个已有目录，拒绝链接子项。不重跑，不显示正文。命令、argv、退出码、超时取消状态、双流内容参与判定。耗时变化不影响结论。
        result.context 只显示变化和路径来源。未采集的来源和无法判断的变化为 null。路径来源不同不推断路径变化，既不补采也不影响结论。
        --drift-report FILE 接收 driftx diff 的单份 JSON，按范围报告系统、架构、PATH、工具和环境变量变化。
        .PP
        --which-before FILE 与 --which-after FILE 成对接收 whichx 的单份 JSON，按 argv 首项核对命令名，比较选中路径和记录路径。
        .PP
        报告每份最多 1 MiB，必须为 UTF-8 普通文件，不能是链接。只按显式文件离线诊断，不调用上游，不显示路径、命令和变量名值。result.diagnostics 内的 drift 和 resolution 不参与执行记录是否相同的判断。无效报告 invalid_report 返回 3，缺报告 report_not_found 返回 4。
        .PP
        默认在两路完整输出中分别定位首差字节，从 0 开始计数，与 output --offset 一致。一侧是另一侧的完整前缀时取短流长度。内容相同则 byte_diff.first_changed_offset 为 null。兼容旧选项 --byte-diff。
        .PP
        --text-diff 只查每侧前 65536 字节，按 LF 给出首个差异行号，含 NUL 或无效 UTF-8 时跳过摘要。-q 只给结论，-v 增加记录版本。
        .SH 机器输出
        envelope包含tool、 version、 command、 ok、 result、 error；JSON使用源生成。执行与show共用RunReport，包含command、 argv、 exit_code、 duration_ms、 stdout_bytes、 stderr_bytes、 out_dir、 timeout_ms、 timed_out、 cancelled、 dry_run；env及tail字段仅显式启用。output包含record_dir、 stream、 total_bytes、 offset、 bytes、 truncated、 base64、 text。比较结果包括 equal、 command_changed、 argv_changed、 before、 after、 duration_delta_ms、 context、 stdout、 stderr，双流各含 before_bytes、 after_bytes、 content_changed、 byte_diff 和可选 text_diff。
        .SH 错误
        0成功；1子进程非零、取消或输出IO失败；2用法；3输入/记录无效；4命令/记录不存在；5权限；124超时。不透传子进程原始退出码。
        比较时 0 一致，1 有差异（different，保留结果），10 比较读写失败（compare_io）。
        常见error.code包括usage、 invalid_duration、 invalid_out、 invalid_tail_bytes、 invalid_stream、 invalid_range、 invalid_record、 record_not_found、 permission_denied、 output_io；实际执行错误沿用命令启动、非零、取消和超时分类。
        .SH 补全
        --completion生成bash、zsh或pwsh脚本，由用户显式加载，不写profile、不执行候选。物理--之后只将第一个位置作为外部命令，其余交外部工具，不建议runx选项。手册与补全单独使用，不能混业务选项或输入。
        .SH 示例
        .nf
        runx --out runx-out -- dotnet --version
        runx show runx-out --json
        runx show runx-out --tail-bytes 256
        runx output runx-out --stream stdout --offset 0 --limit 4 --json
        runx output runx-out --stream stderr -q
        runx output runx-out --raw > captured.bin
        runx --out after -- dotnet --version
        runx compare runx-out after --text-diff
        runx --completion bash > runx-completion.bash
        runx --man > runx.1
        .fi
        """.ReplaceLineEndings("\n") + "\n";
}
