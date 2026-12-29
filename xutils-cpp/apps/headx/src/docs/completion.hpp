#pragma once

#include <string>
#include <string_view>

namespace headx::docs {

inline constexpr std::string_view kBash = R"HEADX(# headx bash 补全脚本（由 `headx completion bash` 生成；假定 headx 在 PATH 中）
_headx_complete() {
    local cur
    COMPREPLY=()
    cur="${COMP_WORDS[COMP_CWORD]}"
    local flags="--json -q --quiet -v --verbose --no-color --preview --entries --diagnose --chunks --pe --sections --custom-names --load-commands --macho-links --pe-links --files0-from --hex -h --help -V --version"
    local i word cmd="" ended=0 value_pending=0 data=0 shell_seen=0
    for ((i = 1; i < COMP_CWORD; i++)); do
        word="${COMP_WORDS[i]}"
        if ((ended)); then
            [[ "$cmd" == completion ]] && shell_seen=1
            continue
        fi
        if [[ "$word" == -- ]]; then ended=1; value_pending=0; continue; fi
        if ((value_pending)); then
            [[ "$word" != = ]] && value_pending=0
            continue
        fi
        case "$word" in
            --files0-from) value_pending=2; data=1 ;;
            --hex) value_pending=1; data=1 ;;
            --hex=*|--files0-from=*) data=1 ;;
            --json|--preview|--entries|--diagnose|--chunks|--pe|--sections|--custom-names|--load-commands|--macho-links|--pe-links) data=1 ;;
            -*) ;;
            *) if [[ -z "$cmd" ]]; then cmd="$word"; else shell_seen=1; fi ;;
        esac
    done
    local value="$cur" attached=""
    if ((!ended)) && [[ "$cur" == --hex=* ]]; then
        attached=--hex=; value="${cur#--hex=}"; value_pending=1
    fi
    if ((!ended)) && [[ "$cur" == --files0-from=* ]]; then
        attached=--files0-from=; cur="${cur#--files0-from=}"; value_pending=2
    fi
    if ((value_pending == 2)); then
        ended=1
        [[ "$cur" == = ]] && cur=""
    elif ((value_pending)); then
        [[ "$value" == = ]] && value=""
        while IFS= read -r word; do COMPREPLY+=("$attached$word"); done < <(compgen -W "16 32 64 256 4096" -- "$value")
        return 0
    fi
    if [[ "$cmd" == "completion" ]]; then
        if ((!shell_seen)); then
            while IFS= read -r word; do COMPREPLY+=("$word"); done < <(compgen -W "bash zsh pwsh" -- "$cur")
        fi
        return 0
    fi
    if [[ "$cmd" == "man" ]]; then
        return 0
    fi
    if ((!ended)) && [[ "$cur" == -* ]]; then
        while IFS= read -r word; do COMPREPLY+=("$word"); done < <(compgen -W "$flags" -- "$cur")
        return 0
    fi
    if ((!ended && !data)) && [[ -z "$cmd" ]]; then
        while IFS= read -r word; do COMPREPLY+=("$word"); done < <(compgen -W "completion man" -- "$cur")
    fi
    # 文件名直接保存在数组，避免空格、换行与通配符被二次分词。
    local had_dotglob=0 had_nullglob=0 candidate search="$cur"
    # 只解析家目录前缀；不 eval 用户输入，文件名仍由带引号的 glob 生成。
    if [[ "$cur" == '~/'* ]]; then
        search="$HOME/${cur:2}"
    elif [[ "$cur" == '~'*/* ]]; then
        local account="${cur%%/*}" home="" entry name rest
        account="${account:1}"
        if [[ "$account" == + ]]; then home="$PWD"
        elif [[ "$account" == - ]]; then home="${OLDPWD:-}"
        elif command -v getent >/dev/null 2>&1; then
            entry=$(getent passwd "$account") || true
            IFS=: read -r name rest rest rest rest home rest <<< "$entry"
            [[ "$name" == "$account" ]] || home=""
        elif [[ -r /etc/passwd ]]; then
            while IFS=: read -r name rest rest rest rest entry rest; do
                if [[ "$name" == "$account" ]]; then home="$entry"; break; fi
            done < /etc/passwd
        fi
        [[ -n "$home" ]] && search="$home/${cur#*/}"
    fi
    shopt -q dotglob && had_dotglob=1
    shopt -q nullglob && had_nullglob=1
    shopt -s dotglob nullglob
    for candidate in "$search"*; do
        [[ -d "$candidate" ]] && candidate+='/'
        COMPREPLY+=("$attached$candidate")
    done
    ((had_dotglob)) || shopt -u dotglob
    ((had_nullglob)) || shopt -u nullglob
    compopt -o filenames 2>/dev/null || true
    return 0
}
complete -F _headx_complete headx
)HEADX";

inline constexpr std::string_view kZsh = R"HEADX(# headx zsh 补全脚本（由 `headx completion zsh` 生成；假定 headx 在 PATH 中）
#compdef headx
_headx() {
    local -a flags
    flags=(
        '--json[输出 JSON]'
        '(-q --quiet)'{-q,--quiet}'[只输出文件类型]'
        '(-v --verbose)'{-v,--verbose}'[详细模式]'
        '--no-color[禁用颜色]'
        '--preview[显示开头字节和文本首行]'
        '--entries[列出 ZIP 内的文件名]'
        '--diagnose[配合 --entries 查看 ZIP 目录状态]'
        '--chunks[列出 PNG 数据块]'
        '--pe[列出 PE 节表与导入 DLL]'
        '--sections[列出 WASM 节]'
        '--custom-names[显示 WASM 自定义节名称]'
        '--load-commands[列出单架构 Mach-O 加载命令]'
        '--macho-links[列出依赖库和搜索路径]'
        '--pe-links[列出 PE 延迟加载 DLL 和导出信息]'
        '--files0-from[读取 NUL 路径清单]:清单:_files'
        '--hex[预览文件开头字节]:N:(16 32 64 256 4096)'
        '(-h --help)'{-h,--help}'[帮助]'
        '(-V --version)'{-V,--version}'[版本]'
    )
    local i word cmd='' ended=0 value_pending=0 data=0 shell_seen=0
    for ((i = 2; i < CURRENT; i++)); do
        word="${words[i]}"
        if ((ended)); then
            [[ "$cmd" == completion ]] && shell_seen=1
            continue
        fi
        if [[ "$word" == -- ]]; then ended=1; value_pending=0; continue; fi
        if ((value_pending)); then value_pending=0; continue; fi
        case "$word" in
            --files0-from) value_pending=2; data=1 ;;
            --hex) value_pending=1; data=1 ;;
            --hex=*|--files0-from=*) data=1 ;;
            --json|--preview|--entries|--diagnose|--chunks|--pe|--sections|--custom-names|--load-commands|--macho-links|--pe-links) data=1 ;;
            -*) ;;
            *) if [[ -z "$cmd" ]]; then cmd="$word"; else shell_seen=1; fi ;;
        esac
    done
    if ((!ended)) && [[ "${words[CURRENT]}" == --hex=* ]]; then
        compset -P '--hex='
        value_pending=1
    fi
    if ((!ended)) && [[ "${words[CURRENT]}" == --files0-from=* ]]; then
        compset -P '--files0-from='
        value_pending=2
    fi
    if ((value_pending == 2)); then _files; return; fi
    if ((value_pending)); then _values 'N' 16 32 64 256 4096; return; fi
    if [[ "$cmd" == completion ]]; then
        ((shell_seen)) || _values 'shell' bash zsh pwsh
        return
    fi
    [[ "$cmd" == man ]] && return
    if ((ended)); then _files; return; fi
    if [[ "${words[CURRENT]}" == -* ]]; then
        _arguments -s -S "${flags[@]}" '*:path:_files'
    elif [[ -z "$cmd" ]] && ((!data)); then
        _alternative 'commands:command:(completion man)' 'files:file:_files'
    else
        _files
    fi
}
compdef _headx headx
)HEADX";

inline constexpr std::string_view kPwsh = R"HEADX(# headx PowerShell 补全脚本（由 `headx completion pwsh` 生成；面向 PowerShell 7+，假定 headx 在 PATH 中）
Register-ArgumentCompleter -Native -CommandName headx -ScriptBlock {
    param($wordToComplete, $commandAst, $cursorPosition)
    $flags = @(
        '--json','-q','--quiet','-v','--verbose','--no-color',
        '--preview','--entries','--diagnose','--chunks','--pe','--sections','--custom-names',
        '--load-commands','--macho-links','--pe-links','--files0-from','--hex','-h','--help','-V','--version'
    )
    # 排除当前词及光标之后的参数，避免在行中补全时误读后续路径。
    $start = $cursorPosition - $wordToComplete.Length
    $texts = @($commandAst.CommandElements | Where-Object { $_.Extent.EndOffset -lt $start } | Select-Object -Skip 1 | ForEach-Object {
        if ($_ -is [System.Management.Automation.Language.StringConstantExpressionAst]) { $_.Value } else { $_.Extent.Text }
    })
    $sub = $null
    $listPending = $false
    $ended = $false; $valuePending = $false; $data = $false; $shellSeen = $false
    foreach ($t in $texts) {
        if ($ended) {
            if ($sub -eq 'completion') { $shellSeen = $true }
            continue
        }
        if ($t -eq '--') { $ended = $true; $valuePending = $false; continue }
        if ($valuePending) { $valuePending = $false; continue }
        if ($listPending) { $listPending = $false; continue }
        if ($t -eq '--files0-from') { $listPending = $true; $data = $true; continue }
        if ($t.StartsWith('--files0-from=')) { $data = $true; continue }
        if ($t -eq '--hex') { $valuePending = $true; $data = $true; continue }
        if ($t.StartsWith('--hex=') -or $t -in @('--json','--preview','--entries','--diagnose','--chunks','--pe','--sections','--custom-names','--load-commands','--macho-links','--pe-links')) {
            $data = $true; continue
        }
        if ($t -like '-*') { continue }
        if ($null -eq $sub) { $sub = $t } else { $shellSeen = $true }
    }
    $cands = @(); $attached = ''; $value = $wordToComplete; $paths = $false
    if (-not $ended -and $wordToComplete.StartsWith('--hex=')) {
        $attached = '--hex='; $value = $wordToComplete.Substring(6); $valuePending = $true
    }
    if ($listPending) {
        $paths = $true
    } elseif (-not $ended -and $wordToComplete.StartsWith('--files0-from=')) {
        $prefix = '--files0-from='
        foreach ($item in [System.Management.Automation.CompletionCompleters]::CompleteFilename($wordToComplete.Substring($prefix.Length))) {
            [System.Management.Automation.CompletionResult]::new($prefix + $item.CompletionText, $item.ListItemText, $item.ResultType, $item.ToolTip)
        }
    } elseif ($valuePending) {
        $cands = @('16','32','64','256','4096')
    } elseif ($sub -eq 'completion') {
        if (-not $shellSeen) { $cands = @('bash','zsh','pwsh') }
    } elseif ($sub -eq 'man') {
        $cands = @()
    } elseif (-not $ended -and $wordToComplete.StartsWith('-')) {
        $cands = $flags
    } else {
        if (-not $ended -and -not $data -and $null -eq $sub) { $cands = @('completion','man') }
        $paths = $true
    }
    $cands | Where-Object { $_.StartsWith($value, [StringComparison]::OrdinalIgnoreCase) } | ForEach-Object {
        [System.Management.Automation.CompletionResult]::new($attached + $_, $_, 'ParameterValue', $_)
    }
    if ($paths) { [System.Management.Automation.CompletionCompleters]::CompleteFilename($wordToComplete) }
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
