#pragma once

#include <string>
#include <string_view>

namespace encx::docs {

// 源文件在 Windows 上可能是 CRLF。工件 stdout 必须是 LF，不能把 CR 留到脚本里。
inline std::string lf_only(std::string_view in) {
    std::string out;
    out.reserve(in.size());
    for (unsigned char c : in) {
        if (c != '\r') {
            out.push_back(static_cast<char>(c));
        }
    }
    return out;
}

namespace {

// marker from=auto+encoding
// marker newline-to=lf crlf cr
// marker expect-newline=lf crlf cr none
inline constexpr std::string_view kBash = R"ENCX(# encx bash 补全脚本（由 `encx completion bash` 生成；假定 encx 在 PATH 中）
# 在当前进程 source 本文件。本工具不修改 shell profile。
# 分词保留引号和反斜杠里的空格；Unicode 不是分隔符。路径逐行读入，避免 IFS 把含空格的文件名拆开。
# marker from=auto+encoding
# marker newline-to=lf crlf cr
# marker expect-newline=lf crlf cr none
_encx_complete() {
    local line="${COMP_LINE-}"
    local point="${COMP_POINT-${#line}}"
    line="${line:0:point}"

    local -a words=()
    local cur_word="" char=""
    local -i i=0 n=${#line} mode=0 pending=0
    while (( i < n )); do
        char="${line:i:1}"
        if (( mode == 1 )); then
            if [[ "$char" == "'" ]]; then
                mode=0
            else
                cur_word+="$char"
            fi
            pending=0
        elif (( mode == 2 )); then
            if [[ "$char" == '\' ]]; then
                i=$((i + 1))
                char="${line:i:1}"
                cur_word+="$char"
            elif [[ "$char" == '"' ]]; then
                mode=0
            else
                cur_word+="$char"
            fi
            pending=0
        else
            if [[ "$char" == '\' ]]; then
                i=$((i + 1))
                char="${line:i:1}"
                cur_word+="$char"
                pending=0
            elif [[ "$char" == "'" ]]; then
                mode=1
                pending=0
            elif [[ "$char" == '"' ]]; then
                mode=2
                pending=0
            elif [[ "$char" == " " || "$char" == $'\t' ]]; then
                if [[ -n "$cur_word" ]]; then
                    words+=("$cur_word")
                    cur_word=""
                fi
                pending=1
            else
                cur_word+="$char"
                pending=0
            fi
        fi
        i=$((i + 1))
    done
    if [[ -n "$cur_word" || pending -eq 1 ]]; then
        words+=("$cur_word")
    fi

    local current="" previous=""
    if (( ${#words[@]} > 0 )); then
        current="${words[${#words[@]} - 1]}"
    fi
    if (( ${#words[@]} > 1 )); then
        previous="${words[${#words[@]} - 2]}"
    fi

    local subcmd="" token=""
    local -i k=1 skip=0 last=0 literal=0
    last=$(( ${#words[@]} - 1 ))
    while (( k < last )); do
        if (( skip )); then
            skip=0
            k=$((k + 1))
            continue
        fi
        token="${words[k]}"
        case "$token" in
            --) literal=1; subcmd="${subcmd:-inspect}"; break ;;
            --from|--to|--not|--files0-from|--exclude|--expect-encoding|--expect-newline)
                skip=1
                ;;
            -) subcmd="${subcmd:-inspect}" ;;
            -*)
                ;;
            *)
                if [[ -z "$subcmd" ]]; then
                    case "$token" in
                        inspect|find|convert|newline|completion|man) subcmd="$token" ;;
                        *) subcmd=inspect ;;
                    esac
                fi
                ;;
        esac
        k=$((k + 1))
    done

    local -a encodings=(utf-8 utf8 utf-8-bom utf8-bom utf-16le utf-16-le utf16le utf-16be utf-16-be utf16be gbk gb18030 gb-18030)
    local -a convert_encodings=(utf-8 utf8 utf-8-bom utf8-bom utf-16le utf-16-le utf16le utf-16be utf-16-be utf16be gbk gb18030 gb-18030 iso-8859-1 latin-1 latin1 shift-jis shift_jis sjis cp932 ms932 windows-1252 cp1252)
    local -a from_vals=(auto utf-8 utf8 utf-8-bom utf8-bom utf-16le utf-16-le utf16le utf-16be utf-16-be utf16be gbk gb18030 gb-18030)
    local -a convert_from=(auto utf-8 utf8 utf-8-bom utf8-bom utf-16le utf-16-le utf16le utf-16be utf-16-be utf16be gbk gb18030 gb-18030 iso-8859-1 latin-1 latin1 shift-jis shift_jis sjis cp932 ms932 windows-1252 cp1252)
    local -a newline_to=(lf crlf cr)
    local -a expect_nl=(lf crlf cr none)
    local -a shells=(bash zsh pwsh)
    local -a subcmds=(inspect find convert newline completion man)
    local -a global_opts=(--json --quiet -q --verbose -v --no-color --help -h --version -V)
    local -a artifact_opts=(--quiet -q --verbose -v --no-color --help -h --version -V)
    local -a inspect_opts=(--json --quiet -q --verbose -v --no-color --help -h --version -V --expect-encoding --expect-newline --control-characters --files0-from --exclude)
    local -a find_opts=(--json --quiet -q --verbose -v --no-color --help -h --version -V --not --files0-from --exclude)
    local -a convert_opts=(--json --quiet -q --verbose -v --no-color --help -h --version -V --from --to --dry-run --backup --exclude)
    local -a newline_opts=(--json --quiet -q --verbose -v --no-color --help -h --version -V --from --to --dry-run --backup --exclude)

    _encx_offer() {
        local want="$1"
        shift
        COMPREPLY=()
        local item
        for item in "$@"; do
            if [[ -z "$want" || "$item" == "$want"* ]]; then
                COMPREPLY+=("$item")
            fi
        done
    }

    _encx_files() {
        local fname
        while IFS= read -r fname; do
            [[ -n "$fname" ]] && COMPREPLY+=("$fname")
        done < <(compgen -f -- "$current")
        compopt -o filenames 2>/dev/null || true
        return 0
    }
    if (( literal )); then
        COMPREPLY=()
        [[ "$subcmd" == man || "$subcmd" == completion ]] || _encx_files
        return 0
    fi

    if [[ "$previous" == "--from" ]]; then
        if [[ "$subcmd" == "convert" ]]; then
            _encx_offer "$current" "${convert_from[@]}"
        elif [[ "$subcmd" == "newline" ]]; then
            _encx_offer "$current" "${from_vals[@]}"
        else
            COMPREPLY=()
        fi
        return 0
    fi
    if [[ "$previous" == "--to" ]]; then
        if [[ "$subcmd" == "newline" ]]; then
            _encx_offer "$current" "${newline_to[@]}"
        elif [[ "$subcmd" == "convert" ]]; then
            _encx_offer "$current" "${convert_encodings[@]}"
        else
            COMPREPLY=()
        fi
        return 0
    fi
    if [[ "$previous" == "--not" && "$subcmd" == "find" ]]; then
        _encx_offer "$current" "${encodings[@]}"
        return 0
    fi
    if [[ "$previous" == "--expect-encoding" && ( "$subcmd" == "inspect" || -z "$subcmd" ) ]]; then
        _encx_offer "$current" "${encodings[@]}"
        return 0
    fi
    if [[ "$previous" == "--expect-newline" && ( "$subcmd" == "inspect" || -z "$subcmd" ) ]]; then
        _encx_offer "$current" "${expect_nl[@]}"
        return 0
    fi
    if [[ "$previous" == "--files0-from" ]]; then
        COMPREPLY=()
        _encx_files
        return 0
    fi
    if [[ "$previous" == "--exclude" ]]; then
        COMPREPLY=()
        return 0
    fi

    if [[ "$subcmd" == "completion" ]]; then
        if [[ "$current" == -* ]]; then
            _encx_offer "$current" "${artifact_opts[@]}"
        else
            _encx_offer "$current" "${shells[@]}"
        fi
        return 0
    fi
    if [[ "$subcmd" == "man" ]]; then
        if [[ "$current" == -* ]]; then
            _encx_offer "$current" "${artifact_opts[@]}"
        else
            COMPREPLY=()
        fi
        return 0
    fi
    if [[ -z "$subcmd" ]]; then
        if [[ "$current" == -* ]]; then
            _encx_offer "$current" "${inspect_opts[@]}"
        else
            _encx_offer "$current" "${subcmds[@]}"
            _encx_files
        fi
        return 0
    fi
    if [[ "$current" == -* ]]; then
        case "$subcmd" in
            inspect) _encx_offer "$current" "${inspect_opts[@]}" ;;
            find) _encx_offer "$current" "${find_opts[@]}" ;;
            convert) _encx_offer "$current" "${convert_opts[@]}" ;;
            newline) _encx_offer "$current" "${newline_opts[@]}" ;;
            *) COMPREPLY=() ;;
        esac
        return 0
    fi

    COMPREPLY=()
    local fname
    while IFS= read -r fname; do
        if [[ -n "$fname" ]]; then
            COMPREPLY+=("$fname")
        fi
    done < <(compgen -f -- "$current")
    compopt -o filenames 2>/dev/null || true
    return 0
}
complete -F _encx_complete encx
)ENCX";

inline constexpr std::string_view kZsh = R"ENCX(# encx zsh 补全脚本（由 `encx completion zsh` 生成；假定 encx 在 PATH 中）
# 在 compinit 之后 source 本文件。本工具不修改 shell profile。
# words 由补全系统按词法给出，本函数不再按空格拆分。路径交给 _files，以保留空格和 Unicode。
# marker from=auto+encoding
# marker newline-to=lf crlf cr
# marker expect-newline=lf crlf cr none
_encx() {
    emulate -L zsh
    # 标准 _files 调用链需要扩展 glob；emulate 已把它恢复为关闭。
    setopt extendedglob
    local -a encodings convert_encodings from_vals convert_from newline_to expect_nl shells subcmds
    local -a global_opts artifact_opts inspect_opts find_opts convert_opts newline_opts
    encodings=(utf-8 utf8 utf-8-bom utf8-bom utf-16le utf-16-le utf16le utf-16be utf-16-be utf16be gbk gb18030 gb-18030)
    convert_encodings=(utf-8 utf8 utf-8-bom utf8-bom utf-16le utf-16-le utf16le utf-16be utf-16-be utf16be gbk gb18030 gb-18030 iso-8859-1 latin-1 latin1 shift-jis shift_jis sjis cp932 ms932 windows-1252 cp1252)
    from_vals=(auto utf-8 utf8 utf-8-bom utf8-bom utf-16le utf-16-le utf16le utf-16be utf-16-be utf16be gbk gb18030 gb-18030)
    convert_from=(auto utf-8 utf8 utf-8-bom utf8-bom utf-16le utf-16-le utf16le utf-16be utf-16-be utf16be gbk gb18030 gb-18030 iso-8859-1 latin-1 latin1 shift-jis shift_jis sjis cp932 ms932 windows-1252 cp1252)
    newline_to=(lf crlf cr)
    expect_nl=(lf crlf cr none)
    shells=(bash zsh pwsh)
    subcmds=(inspect find convert newline completion man)
    global_opts=(--json --quiet -q --verbose -v --no-color --help -h --version -V)
    artifact_opts=(--quiet -q --verbose -v --no-color --help -h --version -V)
    inspect_opts=(--json --quiet -q --verbose -v --no-color --help -h --version -V --expect-encoding --expect-newline --control-characters --files0-from --exclude)
    find_opts=(--json --quiet -q --verbose -v --no-color --help -h --version -V --not --files0-from --exclude)
    convert_opts=(--json --quiet -q --verbose -v --no-color --help -h --version -V --from --to --dry-run --backup --exclude)
    newline_opts=(--json --quiet -q --verbose -v --no-color --help -h --version -V --from --to --dry-run --backup --exclude)

    local subcmd="" prev="" cur="${words[CURRENT]}"
    if (( CURRENT >= 2 )); then
        prev="${words[CURRENT - 1]}"
    fi
    local -i i=2 skip=0 literal=0
    local w=""
    for (( i = 2; i < CURRENT; i++ )); do
        if (( skip )); then
            skip=0
            continue
        fi
        w="${words[i]}"
        case "$w" in
            --) literal=1; subcmd="${subcmd:-inspect}"; break ;;
            -) subcmd="${subcmd:-inspect}" ;;
            --from|--to|--not|--files0-from|--exclude|--expect-encoding|--expect-newline) skip=1 ;;
            -*) ;;
            *)
                if [[ -z "$subcmd" ]]; then
                    case "$w" in
                        inspect|find|convert|newline|completion|man) subcmd="$w" ;;
                        *) subcmd=inspect ;;
                    esac
                fi ;;

        esac
    done

    if (( literal )); then
        [[ "$subcmd" == man || "$subcmd" == completion ]] || _files
        return 0
    fi
    local -a chosen=()
    if [[ "$prev" == "--from" ]]; then
        if [[ "$subcmd" == "convert" ]]; then
            chosen=("${convert_from[@]}")
        elif [[ "$subcmd" == "newline" ]]; then
            chosen=("${from_vals[@]}")
        fi
    elif [[ "$prev" == "--to" ]]; then
        if [[ "$subcmd" == "newline" ]]; then
            chosen=("${newline_to[@]}")
        elif [[ "$subcmd" == "convert" ]]; then
            chosen=("${convert_encodings[@]}")
        fi
    elif [[ "$prev" == "--not" && "$subcmd" == "find" ]]; then
        chosen=("${encodings[@]}")
    elif [[ "$prev" == "--expect-encoding" && ( "$subcmd" == "inspect" || -z "$subcmd" ) ]]; then
        chosen=("${encodings[@]}")
    elif [[ "$prev" == "--expect-newline" && ( "$subcmd" == "inspect" || -z "$subcmd" ) ]]; then
        chosen=("${expect_nl[@]}")
    elif [[ "$prev" == "--files0-from" ]]; then
        _files
        return
    elif [[ "$prev" == "--exclude" ]]; then
        return 0
    elif [[ "$subcmd" == "completion" ]]; then
        if [[ "$cur" == -* ]]; then
            chosen=("${artifact_opts[@]}")
        else
            chosen=("${shells[@]}")
        fi
    elif [[ "$subcmd" == "man" ]]; then
        if [[ "$cur" == -* ]]; then
            chosen=("${artifact_opts[@]}")
        else
            return 0
        fi
    elif [[ -z "$subcmd" ]]; then
        if [[ "$cur" == -* ]]; then
            chosen=("${inspect_opts[@]}")
        else
            chosen=("${subcmds[@]}")
            _files
        fi
    elif [[ "$cur" == -* ]]; then
        case "$subcmd" in
            inspect) chosen=("${inspect_opts[@]}") ;;
            find) chosen=("${find_opts[@]}") ;;
            convert) chosen=("${convert_opts[@]}") ;;
            newline) chosen=("${newline_opts[@]}") ;;
            *) return 0 ;;
        esac
    else
        _files
        return 0
    fi

    local -a matched=()
    local item
    for item in "${chosen[@]}"; do
        if [[ -z "$cur" || "$item" == "$cur"* ]]; then
            matched+=("$item")
        fi
    done
    if (( ${#matched} )); then
        compadd -- "${matched[@]}"
    fi
    return 0
}
compdef _encx encx
)ENCX";

inline constexpr std::string_view kPwsh = R"ENCX(# encx PowerShell 补全脚本（由 `encx completion pwsh` 生成；面向 PowerShell 7+，假定 encx 在 PATH 中）
# 在当前进程点源本文件。本工具不修改 $PROFILE。
# CommandElements 已是词法单元，不再按空格拆开。
# 路径候选一律作为单个字面参数插入：CompletionText 单引号包裹，内部单引号双写；
# ListItemText / ToolTip 是未加引号的路径。已有引号前缀先剥掉，目录分隔符沿用用户输入。
# marker from=auto+encoding
# marker newline-to=lf crlf cr
# marker expect-newline=lf crlf cr none
Register-ArgumentCompleter -Native -CommandName encx -ScriptBlock {
    param($wordToComplete, $commandAst, $cursorPosition)

    $encodings = @('utf-8','utf8','utf-8-bom','utf8-bom','utf-16le','utf-16-le','utf16le','utf-16be','utf-16-be','utf16be','gbk','gb18030','gb-18030')
    $convertEncodings = @('utf-8','utf8','utf-8-bom','utf8-bom','utf-16le','utf-16-le','utf16le','utf-16be','utf-16-be','utf16be','gbk','gb18030','gb-18030','iso-8859-1','latin-1','latin1','shift-jis','shift_jis','sjis','cp932','ms932','windows-1252','cp1252')
    $fromVals = @('auto','utf-8','utf8','utf-8-bom','utf8-bom','utf-16le','utf-16-le','utf16le','utf-16be','utf-16-be','utf16be','gbk','gb18030','gb-18030')
    $convertFrom = @('auto','utf-8','utf8','utf-8-bom','utf8-bom','utf-16le','utf-16-le','utf16le','utf-16be','utf-16-be','utf16be','gbk','gb18030','gb-18030','iso-8859-1','latin-1','latin1','shift-jis','shift_jis','sjis','cp932','ms932','windows-1252','cp1252')
    $newlineTo = @('lf','crlf','cr')
    $expectNl = @('lf','crlf','cr','none')
    $shells = @('bash','zsh','pwsh')
    $subcommands = @('inspect','find','convert','newline','completion','man')
    $globalOpts = @('--json','--quiet','-q','--verbose','-v','--no-color','--help','-h','--version','-V')
    $artifactOpts = @('--quiet','-q','--verbose','-v','--no-color','--help','-h','--version','-V')
    $inspectOpts = $globalOpts + @('--expect-encoding','--expect-newline','--control-characters','--files0-from','--exclude')
    $findOpts = $globalOpts + @('--not','--files0-from','--exclude')
    $convertOpts = $globalOpts + @('--from','--to','--dry-run','--backup','--exclude')
    $newlineOpts = $globalOpts + @('--from','--to','--dry-run','--backup','--exclude')
    $valueOpts = @('--from','--to','--not','--files0-from','--exclude','--expect-encoding','--expect-newline')

    function Unquote-Encx([string]$text) {
        if ([string]::IsNullOrEmpty($text)) { return '' }
        if ($text.Length -ge 2) {
            $head = $text[0]
            $tail = $text[$text.Length - 1]
            if (($head -eq "'" -and $tail -eq "'") -or ($head -eq '"' -and $tail -eq '"')) {
                $inner = $text.Substring(1, $text.Length - 2)
                if ($head -eq "'") { return ($inner -replace "''", "'") }
                return $inner
            }
        }
        return $text
    }

    function PathPrefix-Encx([string]$text) {
        if ([string]::IsNullOrEmpty($text)) { return '' }
        $unquoted = Unquote-Encx $text
        if ($unquoted -ne $text) { return $unquoted }
        $head = $text[0]
        if ($head -eq "'" -or $head -eq '"') {
            $inner = $text.Substring(1)
            if ($head -eq "'") { return $inner.Replace("''", "'") }
            return $inner
        }
        return $text
    }

    function Quote-EncxLiteral([string]$path) {
        if ($null -eq $path) { $path = '' }
        return "'" + $path.Replace("'", "''") + "'"
    }

    $texts = @($commandAst.CommandElements | ForEach-Object { $_.Extent.Text } | Select-Object -Skip 1)
    $current = Unquote-Encx ([string]$wordToComplete)
    if ($texts.Count -gt 0) {
        $lastRaw = [string]$texts[-1]
        $last = Unquote-Encx $lastRaw
        if ($lastRaw -eq $wordToComplete -or $last -eq $current) {
            if (-not [string]::IsNullOrEmpty($wordToComplete) -or $lastRaw -eq '') {
                $texts = @($texts | Select-Object -SkipLast 1)
            }
        }
    }

    $sub = $null
    $literal = $false
    $skip = $false
    foreach ($token in $texts) {
        $raw = Unquote-Encx ([string]$token)
        if ($skip) { $skip = $false; continue }
        if ($raw -eq '--') { $literal = $true; if (-not $sub) { $sub = 'inspect' }; break }
        if ($raw -eq '-') { if (-not $sub) { $sub = 'inspect' }; continue }
        if ($valueOpts -contains $raw) { $skip = $true; continue }
        if ($raw.StartsWith('-')) { continue }
        if (-not $sub) { $sub = if ($subcommands -contains $raw) { $raw } else { 'inspect' } }
    }

    $prev = $null
    if ($texts.Count -gt 0) { $prev = Unquote-Encx ([string]$texts[-1]) }

    $cands = $null
    $fileMode = $false
    $suppressFiles = $false
    if ($literal) { $fileMode = $sub -notin @('completion','man'); $cands = @() }
    elseif ($prev -eq '--from') {
        if ($sub -eq 'convert') { $cands = $convertFrom }
        elseif ($sub -eq 'newline') { $cands = $fromVals }
        else { $cands = @() }
    }
    elseif ($prev -eq '--to') {
        if ($sub -eq 'newline') { $cands = $newlineTo }
        elseif ($sub -eq 'convert') { $cands = $convertEncodings }
        else { $cands = @() }
    }
    elseif ($prev -eq '--not' -and $sub -eq 'find') { $cands = $encodings }
    elseif ($prev -eq '--expect-encoding' -and ($sub -eq 'inspect' -or -not $sub)) { $cands = $encodings }
    elseif ($prev -eq '--expect-newline' -and ($sub -eq 'inspect' -or -not $sub)) { $cands = $expectNl }
    elseif ($prev -eq '--files0-from') { $fileMode = $true; $cands = @() }
    elseif ($prev -eq '--exclude') { $cands = @() }
    elseif ($sub -eq 'completion') {
        if ($current.StartsWith('-')) { $cands = $artifactOpts } else { $cands = $shells }
        $suppressFiles = $true
    }
    elseif ($sub -eq 'man') {
        $cands = $artifactOpts
        $suppressFiles = $true
    }
    elseif (-not $sub) {
        if ($current.StartsWith('-')) { $cands = $inspectOpts } else { $cands = $subcommands; $fileMode = $true }
    }
    elseif ($current.StartsWith('-')) {
        if ($sub -eq 'inspect') { $cands = $inspectOpts }
        elseif ($sub -eq 'find') { $cands = $findOpts }
        elseif ($sub -eq 'convert') { $cands = $convertOpts }
        elseif ($sub -eq 'newline') { $cands = $newlineOpts }
        else { $cands = @() }
    }
    else { $fileMode = $true }

    if ($fileMode) {
        foreach ($cand in @($cands)) {
            if ($null -ne $cand -and $cand.StartsWith($current, [System.StringComparison]::Ordinal)) {
                [System.Management.Automation.CompletionResult]::new($cand, $cand, 'ParameterValue', $cand)
            }
        }
        # 引号前缀不属于路径。剥掉后再切目录，插入时只包一层单引号。
        $prefix = PathPrefix-Encx ([string]$wordToComplete)
        $dir = '.'
        $leaf = $prefix
        $lastSep = [Math]::Max($prefix.LastIndexOf('\'), $prefix.LastIndexOf('/'))
        if ($lastSep -ge 0) {
            $dir = $prefix.Substring(0, $lastSep)
            if ([string]::IsNullOrEmpty($dir)) { $dir = $prefix.Substring($lastSep, 1) }
            $leaf = $prefix.Substring($lastSep + 1)
        }
        $items = @(Get-ChildItem -LiteralPath $dir -Force -ErrorAction SilentlyContinue)
        foreach ($item in $items) {
            if ($leaf -and -not $item.Name.StartsWith($leaf, [System.StringComparison]::Ordinal)) { continue }
            $shown = if ($lastSep -ge 0) { $prefix.Substring(0, $lastSep + 1) + $item.Name } else { $item.Name }
            $insert = Quote-EncxLiteral $shown
            [System.Management.Automation.CompletionResult]::new($insert, $shown, 'ProviderItem', $shown)
        }
        return
    }

    $emitted = $false
    foreach ($cand in @($cands)) {
        if ($null -ne $cand -and $cand -like "$current*") {
            $emitted = $true
            [System.Management.Automation.CompletionResult]::new($cand, $cand, 'ParameterValue', $cand)
        }
    }
    if ($suppressFiles -and -not $emitted -and -not [string]::IsNullOrEmpty($current)) {
        [System.Management.Automation.CompletionResult]::new($current, $current, 'ParameterValue', $current)
    }
}
)ENCX";

}  // namespace

inline std::string completion_script(std::string_view shell) {
    std::string_view raw;
    if (shell == "bash") {
        raw = kBash;
    } else if (shell == "zsh") {
        raw = kZsh;
    } else if (shell == "pwsh") {
        raw = kPwsh;
    } else {
        return {};
    }
    std::string text = lf_only(raw);
    if (text.empty() || text.back() != '\n') {
        text.push_back('\n');
    }
    return text;
}

}  // namespace encx::docs
