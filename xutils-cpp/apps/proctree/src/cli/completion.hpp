#pragma once

#include <string_view>

namespace proctree::cli {
inline constexpr std::string_view kBashCompletion = R"COMP(# proctree Bash 补全；用 source 加载本文件。
_proctree_complete() {
    local cur="${COMP_WORDS[COMP_CWORD]}" word pending='' prefix='' values='' i
    COMPREPLY=()
    for ((i=1; i<COMP_CWORD; i++)); do
        word="${COMP_WORDS[i]}"
        if [[ -n "$pending" ]]; then
            [[ "$word" == = ]] && continue
            [[ "$pending" == --completion ]] && return 0
            pending=''; continue
        fi
        case "$word" in
            --|--man|--help|-h|--version|-V|--completion=*) return 0 ;;
            --pid|--name|--depth|--show|--format|--interval|--timeout|--completion) pending="$word" ;;
        esac
    done
    case "$cur" in
        --pid=*|--name=*|--depth=*|--show=*|--format=*|--interval=*|--timeout=*|--completion=*)
            pending="${cur%%=*}"; prefix="$pending="; cur="${cur#*=}" ;;
    esac
    [[ "$cur" == = && -n "$pending" ]] && cur=''
    case "$pending" in
        --pid|--name) return 0 ;;
        --depth) values='0 1 2 3' ;;
        --format) values='dot' ;;
        --interval) values='100ms 500ms 1s 5s' ;;
        --timeout) values='0 1s 5s 1m' ;;
        --completion) values='bash zsh pwsh' ;;
        --show)
            values='path memory user'
            if [[ "$cur" == *,* ]]; then prefix+="${cur%,*},"; cur="${cur##*,}"; fi ;;
        '') values='--pid --name --ancestors --depth --show --format --watch --once --interval --timeout --json --minimal --full --diagnostics -q --quiet -v --verbose --no-color -h --help -V --version --completion --man' ;;
    esac
    while IFS= read -r word; do COMPREPLY+=("$prefix$word"); done < <(compgen -W "$values" -- "$cur")
    return 0
}
complete -F _proctree_complete proctree proctree.exe
)COMP";

inline constexpr std::string_view kZshCompletion = R"COMP(#compdef proctree proctree.exe
# proctree Zsh 补全；在 compinit 后 source 本文件。
_proctree() {
    local i word pending=''
    for ((i=2; i<CURRENT; i++)); do
        word="${words[i]}"
        if [[ -n "$pending" ]]; then
            [[ "$pending" == --completion ]] && return
            pending=''; continue
        fi
        case "$word" in
            --|--man|--help|-h|--version|-V|--completion=*) return ;;
            --pid|--name|--depth|--show|--format|--interval|--timeout|--completion) pending="$word" ;;
        esac
    done
    _arguments -s -S \
        '(--name)--pid=[查看此 PID 的子树]:PID:' \
        '(--pid)--name=[按名称匹配]:进程名称:' \
        '--ancestors[包含父进程链]' \
        '--depth=[从展示根开始的层数]:层数:(0 1 2 3)' \
        '--show=[附加字段]:字段:_values -s , 字段 path memory user' \
        '--format=[输出 Graphviz]:格式:(dot)' \
        '--watch[重复采集进程树]' '--once[采集一次后退出]' \
        '--interval=[刷新间隔]:间隔:(100ms 500ms 1s 5s)' \
        '--timeout=[一次采集的超时]:超时:(0 1s 5s 1m)' \
        '--json[输出 JSON 或 JSONL]' '--minimal[精简 JSON]' '--full[完整 JSON 及图]' '--diagnostics[说明字段状态]' \
        '(-q --quiet)'{-q,--quiet}'[减少说明]' \
        '(-v --verbose)'{-v,--verbose}'[详细诊断]' \
        '--no-color[禁用颜色]' \
        '(-h --help)'{-h,--help}'[用法与常见任务]' \
        '(-V --version)'{-V,--version}'[版本]' \
        '--completion=[生成补全脚本]:shell:(bash zsh pwsh)' \
        '--man[输出完整手册]'
}
compdef _proctree proctree proctree.exe
)COMP";

inline constexpr std::string_view kPwshCompletion = R"COMP(# proctree PowerShell 7 补全；用点调用加载本文件。
Register-ArgumentCompleter -Native -CommandName proctree,proctree.exe -ScriptBlock {
    param($wordToComplete, $commandAst, $cursorPosition)
    $start = $cursorPosition - $wordToComplete.Length
    $tokens = @($commandAst.CommandElements | Where-Object { $_.Extent.EndOffset -lt $start } | Select-Object -Skip 1 | ForEach-Object {
        if ($_ -is [System.Management.Automation.Language.StringConstantExpressionAst]) { $_.Value } else { $_.Extent.Text }
    })
    $pending = ''; $prefix = ''; $cur = $wordToComplete
    $valued = @('--pid','--name','--depth','--show','--format','--interval','--timeout','--completion')
    foreach ($token in $tokens) {
        if ($pending) {
            if ($pending -eq '--completion') { return }
            $pending = ''; continue
        }
        if ($token -in @('--','--man','--help','-h','--version','-V') -or $token.StartsWith('--completion=')) { return }
        if ($token -in $valued) { $pending = $token }
    }
    if ($cur -match '^(--pid|--name|--depth|--show|--format|--interval|--timeout|--completion)=(.*)$') {
        $pending = $Matches[1]; $prefix = $pending + '='; $cur = $Matches[2]
    }
    # PowerShell 把未加引号的逗号列表解析成 ArrayLiteralAst，当前词只含逗号后的部分。
    # 仅判断当前 AST 的参数前缀，不求值，也不重复已经留在命令行中的前半段。
    $active = @($commandAst.CommandElements | Where-Object {
        $_.Extent.StartOffset -le $start -and $_.Extent.EndOffset -ge $cursorPosition
    })
    if ($active.Count -eq 1 -and $active[0] -is [System.Management.Automation.Language.ArrayLiteralAst] -and
        $active[0].Extent.Text.StartsWith('--show=') -and $start -gt $active[0].Extent.StartOffset) {
        $pending = '--show'; $prefix = ''
    }
    $values = switch ($pending) {
        '--pid' { @() }
        '--name' { @() }
        '--depth' { '0','1','2','3' }
        '--format' { 'dot' }
        '--interval' { '100ms','500ms','1s','5s' }
        '--timeout' { '0','1s','5s','1m' }
        '--completion' { 'bash','zsh','pwsh' }
        '--show' {
            $comma = $cur.LastIndexOf(',')
            if ($comma -ge 0) { $prefix += $cur.Substring(0,$comma+1); $cur = $cur.Substring($comma+1) }
            'path','memory','user'
        }
        default { '--pid','--name','--ancestors','--depth','--show','--format','--watch','--once','--interval','--timeout','--json','--minimal','--full','--diagnostics','-q','--quiet','-v','--verbose','--no-color','-h','--help','-V','--version','--completion','--man' }
    }
    foreach ($value in $values) {
        if ($value.StartsWith($cur,[StringComparison]::Ordinal)) {
            $text = $prefix + $value
            [System.Management.Automation.CompletionResult]::new($text,$text,'ParameterValue',$text)
        }
    }
}
)COMP";

inline std::string_view completion(std::string_view shell) {
    if (shell == "bash") return kBashCompletion;
    if (shell == "zsh") return kZshCompletion;
    if (shell == "pwsh") return kPwshCompletion;
    return {};
}
}  // namespace proctree::cli
