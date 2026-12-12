namespace Runx;

internal static class ManPage
{
    internal static string Text => $"""
        .TH RUNX 1 "2026-12-12" "runx {JsonOut.ToolVersion}" "用户命令"
        .mso zh.tmac
        .ad l
        .SH 名称
        runx \- 执行命令、保存记录并只读查看输出
        .SH 用法
        .nf
        runx [options] -- COMMAND [ARGS...]
        runx show <dir> [options]
        runx output <dir> [options]
        runx --completion <bash|zsh|pwsh>
        runx --man
        .fi
        .SH 执行
        不经shell，以argv启动一条命令。stdin继承；stdout/stderr捕获原始字节，stdout只放报告。
        --out保存stdout、stderr及v1 run.json，覆盖同名文件。记录不保存环境值与尾段；argv和捕获内容仍可能含秘密。
        run.json 按 UTF-8 字节计数，含末尾换行，最多 1 MiB。超限返回 3（invalid_out）。命令已执行，两路捕获已写入，旧记录如有则保持不变。重试前请检查执行结果。
        --timeout接受正时长，如500ms、5s、1m30s，覆盖等待与捕获排空。到期或取消终止仍可登记的进程树；不承诺控制任意脱离的daemon。未指定timeout不添加截止。
        --tee实时将两路输出UTF8替换解码到stderr，捕获字节不变。--env显式把继承环境加入当前JSON报告。--tail-bytes接受1..1048576，报告各流原始末尾字节、base64与替换解码文本。base64不是脱敏。
        --dry-run不启动、不写文件，但--env仍按要求读取环境。--json输出同一模型；-q仅退出码，-v增加命令与路径；--no-color禁用颜色，NO_COLOR及非TTY也禁色；-h帮助，-V版本。
        .SH 历史读取
        show只读记录，支持--tail-bytes/--json/-q/-v/--no-color；拒绝执行选项与执行分隔符。读取成功返回0，即使原命令失败或超时。
        output读取已存stdout或stderr；--stream默认stdout，--offset默认0，--limit默认4096。数值只接受ASCII十进制，offset最大Int64.MaxValue，limit限1..1048576。超EOF返回空范围。--raw必须重定向且不能与JSON组合，未指定limit时固定缓冲导出到EOF，原字节不转码。预览转义控制字符。-v元数据写stderr。
        output拒绝最终链接和非普通记录子项，核对schema、记录版本和捕获长度；记录来自单独文件，不保证整体原子快照或内容认证。中途失败已导出的字节不能撤回。不执行记录中的命令，不迁移或修改记录。
        .SH 机器输出
        envelope包含tool、 version、 command、 ok、 result、 error；JSON使用源生成。执行与show共用RunReport，包含command、 argv、 exit_code、 duration_ms、 stdout_bytes、 stderr_bytes、 out_dir、 timeout_ms、 timed_out、 cancelled、 dry_run；env及tail字段仅显式启用。output包含record_dir、 stream、 total_bytes、 offset、 bytes、 truncated、 base64、 text。记录格式保持v1。
        .SH 错误
        0成功；1子进程非零、取消或输出IO失败；2用法；3输入/记录无效；4命令/记录不存在；5权限；124超时。不透传子进程原始退出码。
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
        runx --completion bash > runx-completion.bash
        runx --man > runx.1
        .fi
        """.ReplaceLineEndings("\n") + "\n";
}
