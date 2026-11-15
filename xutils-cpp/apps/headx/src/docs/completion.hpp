#pragma once

#include <string>
#include <string_view>

namespace headx::docs {

inline constexpr std::string_view kBash = R"HEADX(# headx bash 补全脚本（由 `headx completion bash` 生成；假定 headx 在 PATH 中）
_headx_complete() {
    local cur prev
    COMPREPLY=()
    cur="${COMP_WORDS[COMP_CWORD]}"
    prev="${COMP_WORDS[COMP_CWORD-1]}"
    local flags="--json -q --quiet -v --verbose --no-color --entries --chunks --pe --sections --custom-names --load-commands --macho-links --pe-links --hex -h --help -V --version"
    local i cmd=""
    for ((i = 1; i < COMP_CWORD; i++)); do
        case "${COMP_WORDS[i]}" in
            --) break ;;
            -*) ;;
            *) cmd="${COMP_WORDS[i]}"; break ;;
        esac
    done
    if [[ "$prev" == "--hex" ]]; then
        COMPREPLY=( $(compgen -W "16 32 64 256 4096" -- "$cur") )
        return 0
    fi
    if [[ "$cmd" == "completion" ]]; then
        COMPREPLY=( $(compgen -W "bash zsh pwsh" -- "$cur") )
        return 0
    fi
    if [[ "$cmd" == "man" ]]; then
        return 0
    fi
    if [[ "$cur" == -* ]]; then
        COMPREPLY=( $(compgen -W "$flags" -- "$cur") )
        return 0
    fi
    COMPREPLY=( $(compgen -W "completion man" -- "$cur") )
    COMPREPLY+=( $(compgen -f -- "$cur") )
    return 0
}
complete -F _headx_complete headx
)HEADX";

inline constexpr std::string_view kZsh = R"HEADX(# headx zsh 补全脚本（由 `headx completion zsh` 生成；假定 headx 在 PATH 中）
#compdef headx
_headx() {
    local -a flags
    flags=(
        '--json[机器轨 JSON]'
        '(-q --quiet)'{-q,--quiet}'[只输出 kind]'
        '(-v --verbose)'{-v,--verbose}'[详细模式]'
        '--no-color[禁用颜色]'
        '--entries[列出 zip 中央目录文件名]'
        '--chunks[列出 png chunk]'
        '--pe[列出 PE 节表与导入 DLL]'
        '--sections[列出 wasm section]'
        '--custom-names[读取 wasm 自定义节名称]'
        '--load-commands[列出 thin Mach-O load command]'
        '--macho-links[列出依赖库、install name 与 rpath]'
        '--pe-links[列出 PE delay-load DLL 与导出摘要、名称]'
        '--hex[预览已读原始前缀]:N:(16 32 64 256 4096)'
        '(-h --help)'{-h,--help}'[帮助]'
        '(-V --version)'{-V,--version}'[版本]'
    )
    if (( CURRENT > 2 )); then
        local sub="${words[2]}"
        if [[ "$sub" == "completion" ]]; then
            _values 'shell' bash zsh pwsh
            return
        fi
        if [[ "$sub" == "man" ]]; then
            return
        fi
    fi
    _arguments -s -S $flags \
        '1:command or path:(completion man)' \
        '*:path:_files'
}
compdef _headx headx
)HEADX";

inline constexpr std::string_view kPwsh = R"HEADX(# headx PowerShell 补全脚本（由 `headx completion pwsh` 生成；面向 PowerShell 7+，假定 headx 在 PATH 中）
Register-ArgumentCompleter -Native -CommandName headx -ScriptBlock {
    param($wordToComplete, $commandAst, $cursorPosition)
    $flags = @(
        '--json','-q','--quiet','-v','--verbose','--no-color',
        '--entries','--chunks','--pe','--sections','--custom-names',
        '--load-commands','--macho-links','--pe-links','--hex','-h','--help','-V','--version'
    )
    $texts = @($commandAst.CommandElements | ForEach-Object { $_.Extent.Text } | Select-Object -Skip 1)
    $sub = $null
    foreach ($t in $texts) {
        if ($t -eq '--') { break }
        if ($t -like '-*') { continue }
        $sub = $t
        break
    }
    $cands = @()
    if ($sub -eq 'completion') {
        $cands = @('bash','zsh','pwsh')
    } elseif ($sub -eq 'man') {
        $cands = @()
    } elseif ($wordToComplete -like '-*') {
        $cands = $flags
    } else {
        $cands = @('completion','man')
    }
    $cands | Where-Object { $_ -like "$wordToComplete*" } | ForEach-Object {
        [System.Management.Automation.CompletionResult]::new($_, $_, 'ParameterValue', $_)
    }
}
)HEADX";

inline std::string completion_script(std::string_view shell) {
    std::string_view body;
    if (shell == "bash") {
        body = kBash;
    } else if (shell == "zsh") {
        body = kZsh;
    } else if (shell == "pwsh") {
        body = kPwsh;
    } else {
        return {};
    }
    std::string text;
    text.reserve(body.size() + 1);
    for (unsigned char c : body) {
        if (c != '\r') {
            text.push_back(static_cast<char>(c));
        }
    }
    if (text.empty() || text.back() != '\n') {
        text.push_back('\n');
    }
    return text;
}

}  // namespace headx::docs
