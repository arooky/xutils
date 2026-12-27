namespace Timex;

/// <summary>完整手册；选项/业务边界与任务帮助分开，版本同源。</summary>
internal static class ManPage
{
    internal static string Text => ($".TH TIMEX 1 \"2026-12-13\" \"timex {JsonOut.ToolVersion}\" \"xutils\"\n" + Body).ReplaceLineEndings("\n");
    private const string Body = """
        .SH NAME
        timex \- 给外部命令计时、预热和重复测量
        .SH SYNOPSIS
        .B timex
        [options] \-\- COMMAND [ARGS...]
        .br
        .B timex \-\-completion
        bash|zsh|pwsh
        .br
        .B timex \-\-man
        .SH DESCRIPTION
        先执行预热轮，再逐轮计时；固定轮数或累计测量到目标时长。
        .br
        计时完成返回0。被测命令非0仍记录，不把其退出码透传为timex退出码。
        .br
        命令及其参数通过系统参数列表直接执行，不隐式调用shell。
        .br
        shell内建需明确经其shell运行，例如PowerShell用pwsh、POSIX用sh。
        .SH OPTIONS
        .TP
        .B \-\-discard\-child\-output
        丢弃被测程序的标准输出与错误，保留标准输入。与保存模式互斥，均需用 \-\- 分隔命令。
        .TP
        .B \-\-child\-output\-dir DIR
        在已有可信目录独占新建 stdout.bin 和 stderr.bin，按流保存预热及测量轮的原始字节，不加分隔符。
        不覆盖已有文件，超时或失败后可能留下部分内容。请妥善保管文件。
        .TP
        .B \-\-runs N
        固定测量轮数，正整数，默认1。
        .br
        只按实际完成轮数保存结果，不在首轮前为全部请求轮次预分配数组。
        .TP
        .B \-\-warmup N
        先预热N轮，默认0。照常执行命令，但不计入统计或采样预算。
        .TP
        .B \-\-timeout duration
        单轮时限；超时终止被测进程树并返回124，不输出部分成功结果。
        .TP
        .B \-\-min\-time duration
        累计测量目标；必须与 \-\-max\-runs 成对，不能与显式 \-\-runs 同用。
        .TP
        .B \-\-max\-runs N
        自动采样轮次上限，1..100000。累计时长达到目标或轮次到上限即停。
        .br
        预热不计预算，非0退出仍消耗预算；达到轮次上限也是正常完成。
        .TP
        .B \-\-resources
        采集CPU和峰值内存。Windows/Linux/macOS字段按平台提供，未知项为null。
        .br
        Linux存活期VmHWM是直接子进程高水位下界；Unix历史ru_maxrss不能逐轮做差。
        .br
        资源采集是尽力而为，不能将未采到的单轮峰值称作精确测量。
        .TP
        .B \-\-exclude\-failures
        记录非 0 退出轮次，从耗时统计中排除。保留总轮数、统计轮数与非 0 退出轮数，不补成功轮。
        .br
        无可统计轮次时，count 与 total_ms 为 0，其他耗时指标为 null。计时完成仍返回 0。
        .TP
        .B \-q, \-\-quiet
        只输出平均毫秒数，无可统计轮次时显示 N/A。抑制 timex 的配置与进度提示。
        .TP
        .B \-v, \-\-verbose
        显示执行配置、失败轮次与环境信息；\-vv追加逐轮资源提示。
        .TP
        .B \-\-json
        标准输出只写一份 JSON 报告。默认将被测命令的标准输出转到标准错误。
        .TP
        .B \-\-no\-color
        不使用颜色；尊重NO_COLOR，重定向时自动禁色。
        .TP
        .B \-\-completion bash|zsh|pwsh
        单独生成补全脚本，不执行命令、不写profile。
        .TP
        .B \-\-man
        单独输出本手册，不执行命令。
        .TP
        .B \-h, \-\-help / \-V, \-\-version
        显示帮助或版本。
        .SH DURATION
        正时长可用500ms、5s、1.5s、1m30s；各段单位为ms、s或m。
        .br
        累计时长至少为 0.0001ms。负值、无单位、非有限值、超过TimeSpan的单段/累计时长均拒绝。
        .br
        每轮启动前检查取消与单轮时限。已取消返回 1，已到期返回 124。
        .SH ARGUMENTS
        计时选项必须放在命令前，用命令行中的 \-\- 分隔命令及其参数。
        .br
        分隔符后的空参数、引号、@名称及等号选项均原样交给子进程。
        .br
        旧脚本请在被测命令前补上 \-\-，响应文件仅用于传入计时选项。
        .SH STANDARD STREAMS
        标准输入始终继承。文本模式默认继承两路输出。
        .br
        JSON 模式下，result.child_output 表明子进程输出的去向。
        默认 stderr 转发标准输出的原始字节，标准错误直接继承。两路可交错，请勿合并到报告。
        .br
        discard 丢弃两路输出，files 按流分别保存。转发、丢弃和保存时间都计入测量。
        .br
        直接子进程结束后最多等 3 秒收尾。单轮时限仍适用。timex 不解释重定向符。
        .br
        timex自身文本在Windows真终端使用Unicode，重定向/Unix为无BOM UTF8。
        .br
        不改变宿主代码页或控制台模式，也不改变被测命令自身的编码行为。
        .SH RESULTS
        JSON保留command、runs、warmup_runs、timings、statistics、resources及environment。
        .br
        自动采样时另有sampling；未启用时该字段不出现。
        .br
        耗时单位毫秒；统计为min/max/avg/median/样本stddev/total。
        .br
        p95/p99采用线性插值，少于20个统计样本时为null。
        .SH EXIT STATUS
        .TP
        .B 0
        计时完成；被测命令可能非0，退出码记录在逐轮结果。
        .TP
        .B 1
        命令无法启动、取消、子进程输出隔离失败、标准流读写失败或入口兜底失败。
        .TP
        .B 2
        缺少命令、用法错误或选项组合无效。
        .TP
        .B 3
        时长或自动采样上限无效。
        .TP
        .B 4
        全局保留：资源不存在。本工具不直接产生，命令启动失败沿用1。
        .TP
        .B 5
        全局保留：权限不足。本工具不直接产生，命令启动权限不足沿用1。
        .TP
        .B 10\-63
        工具自定义范围，当前无占用。
        .TP
        .B 124
        单轮超时。
        .SH EXAMPLES
        .nf
        timex -- git --version
        timex --runs 5 --warmup 1 -- git --version
        timex --timeout 5s -- git --version
        timex --min-time 500ms --max-runs 20 -- git --version
        timex --json -- git --version
        timex --json --discard-child-output -- git --version
        timex --json --child-output-dir . -- git --version
        timex --completion bash > timex-completion.bash
        timex --man > timex.1
        .fi
        .PP
        在Git工作区以静默子命令生成JSON：
        .nf
        timex --json --runs 3 -- git diff --quiet
        .fi
        """;
}
