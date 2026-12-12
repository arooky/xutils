#pragma once

#include <string_view>

namespace ownx::cli {

// 静态补全只检查已经分词的命令行，不运行 ownx 或用户的命令文本。
inline constexpr std::string_view completion_script(std::string_view shell) {
    if (shell == "bash") return R"bash(_ownx() {
    local cur="${COMP_WORDS[COMP_CWORD]}" prev="" token word i action="" options="--diagnostics --explain --json --quiet --verbose --no-color --help --version --completion -q -v -h -V"
    COMPREPLY=()
    for ((i=1; i<COMP_CWORD; ++i)); do
        token="${COMP_WORDS[i]}"
        [[ "$token" == -- ]] && return 0
        [[ "$token" == -* ]] || action="$token"
        prev="$token"
    done
    local words=""
    if [[ "$prev" == --completion ]]; then
        words="bash zsh pwsh"
    elif [[ "$cur" == -* ]]; then
        words="$options"
    elif [[ -z "$action" ]]; then
        words="port udp file dll pid socket files maps service"
    fi
    for word in $words; do
        [[ "$word" == "$cur"* ]] && COMPREPLY+=("$word")
    done
    return 0
}
complete -F _ownx ownx
)bash";
    if (shell == "zsh") return R"zsh(#compdef ownx
_ownx() {
    local i action=""
    for ((i=2; i<CURRENT; ++i)); do
        [[ "${words[i]}" == -- ]] && return 0
        [[ "${words[i]}" == -* ]] || action="${words[i]}"
    done
    if [[ "${words[CURRENT-1]}" == --completion ]]; then
        compadd -- bash zsh pwsh
    elif [[ "$PREFIX" == -* ]]; then
        compadd -- --diagnostics --explain --json --quiet --verbose --no-color --help --version --completion -q -v -h -V
    elif [[ -z "$action" ]]; then
        compadd -- port udp file dll pid socket files maps service
    fi
}
compdef _ownx ownx
)zsh";
    if (shell == "pwsh") return R"pwsh(Register-ArgumentCompleter -Native -CommandName ownx -ScriptBlock {
    param($wordToComplete, $commandAst, $cursorPosition)
    $previous = ''
    $hasAction = $false
    foreach ($e in $commandAst.CommandElements) {
        if ($e -eq $commandAst.CommandElements[0] -or $e.Extent.EndOffset -ge $cursorPosition) { continue }
        $previous = $e.Extent.Text
        if ($previous -ceq '--') { return }
        if (!$previous.StartsWith('-')) { $hasAction = $true }
    }
    if ($previous -ceq '--completion') {
        $items = 'bash','zsh','pwsh'
    } elseif ($wordToComplete.StartsWith('-')) {
        $items = '--diagnostics','--explain','--json','--quiet','--verbose','--no-color','--help','--version','--completion','-q','-v','-h','-V'
    } elseif (!$hasAction) {
        $items = 'port','udp','file','dll','pid','socket','files','maps','service'
    } else { return }
    foreach ($item in $items) {
        if ($item.StartsWith($wordToComplete, [StringComparison]::Ordinal)) {
            [System.Management.Automation.CompletionResult]::new($item, $item, 'ParameterValue', $item)
        }
    }
}
)pwsh";
    return {};
}

}  // namespace ownx::cli
