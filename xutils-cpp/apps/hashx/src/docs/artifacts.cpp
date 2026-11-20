#include "artifacts.hpp"
#include "version.hpp"

namespace hashx::docs {
namespace {
constexpr std::string_view kBash = R"BASH(_hashx() {
  # Bash 传入的第二参数只到光标；COMP_WORDS 仍可能含光标后的文本。
  local cur="${2-${COMP_WORDS[COMP_CWORD]}}"
  local cmd='' word pending='' equals=0 ended=0 shell_seen=0 i
  local replaced='' line start=0 quote='' char next raw split_equals=1
  local -a history=("${COMP_WORDS[@]:0:COMP_CWORD}")
  if [[ -n "${COMP_LINE+x}" && -n "${COMP_POINT+x}" ]]; then
    local LC_ALL=C
    history=(); split_equals=0
    line="${COMP_LINE:0:COMP_POINT}"
    for ((i=0; i<${#line}; ++i)); do
      char="${line:i:1}"
      if [[ "$quote" == "'" ]]; then
        [[ "$char" != "'" ]] || quote=''
      elif [[ "$char" == '\' ]]; then
        i=$((i+1))
      elif [[ "$char" == '"' ]]; then
        if [[ "$quote" == '"' ]]; then quote=''; else quote='"'; fi
      elif [[ "$char" == "'" && -z "$quote" ]]; then quote="'"
      elif [[ -z "$quote" && "$char" == [$' \t\n'] ]]; then
        ((i == start)) || history+=("${line:start:i-start}")
        start=$((i+1))
      fi
    done
    raw="${line:start}"
    if [[ "$raw" == *"$cur" ]]; then
      replaced="${raw:0:${#raw}-${#cur}}"
      cur="$raw"
    fi
  fi
  local raw_cur="$cur" search='' text count=${#history[@]}
  local -a decoded=()
  # 有限词法去引用，不执行变量、命令替换或算术展开。
  for text in "${history[@]}" "$cur" "$replaced"; do
    search=''; quote=''
    for ((i=0; i<${#text}; ++i)); do
      char="${text:i:1}"
      if [[ "$quote" == "'" ]]; then
        if [[ "$char" == "'" ]]; then quote=''; else search+="$char"; fi
      elif [[ "$char" == "\\" && "$quote" != "'" ]]; then
        next="${text:i+1:1}"
        if [[ -z "$quote" || "$next" == [\$\`\"\\] ]]; then
          search+="$next"; i=$((i+1))
        else search+="$char"; fi
      elif [[ "$char" == '"' ]]; then
        if [[ "$quote" == '"' ]]; then quote=''; else quote='"'; fi
      elif [[ "$char" == "'" && -z "$quote" ]]; then quote="'"
      else search+="$char"; fi
    done
    decoded+=("$search")
  done
  history=("${decoded[@]:0:count}")
  cur="${decoded[count]}"; replaced="${decoded[count+1]}"
  local common='-h --help -V --version -q --quiet -v --verbose --no-color'
  COMPREPLY=()
  for ((i=1; i<${#history[@]}; ++i)); do
    word="${history[i]}"
    # 待消费值优先，包括像命令或 -- 的值；等号分词不能丢失所属选项。
    if [[ -n "$pending" ]]; then
      if [[ "$word" == = ]] && ((split_equals && !equals)); then equals=1; continue; fi
      pending=''; equals=0; continue
    fi
    if ((ended)); then shell_seen=1; continue; fi
    if [[ "$word" == -- ]]; then ended=1; continue; fi
    case "$word" in
      -a|--algorithm|--files-from|--files0-from|--root|--exclude) pending="$word" ;;
      --*=*|-a?*|-*) ;;
      *) if [[ -z "$cmd" ]]; then cmd="$word"; else shell_seen=1; fi ;;
    esac
  done
  local value="$cur" attached='' choices='' paths=0
  if ((!ended)) && { [[ -z "$pending" ]] || [[ "$cur" == "$pending="* ]]; }; then
    case "$cur" in
      --algorithm=*|--files-from=*|--files0-from=*|--root=*|--exclude=*)
        pending="${cur%%=*}"; attached="$pending="; value="${cur#*=}" ;;
      -a?*) pending=-a; attached=-a; value="${cur#-a}" ;;
    esac
  elif [[ -n "$pending" ]] && ((!equals)); then
    case "$cur" in
      =) value='' ;;
      =*) attached='='; value="${cur#=}" ;;
    esac
  fi
  if [[ -n "$pending" ]]; then
    [[ "$cmd" == completion || "$cmd" == man ]] && return 0
    case "$pending" in
      -a|--algorithm) choices='md5 sha1 sha256 sha512 blake3' ;;
      --root|--files-from|--files0-from) paths=1 ;;
      --exclude) return 0 ;;
    esac
  elif ((!ended)) && [[ "$cur" == -* ]]; then
    choices="$common"
    [[ "$cmd" != completion && "$cmd" != man ]] && choices+=' --json -a --algorithm'
    [[ -n "$cmd" && "$cmd" != completion && "$cmd" != man ]] && choices+=' --progress'
    case "$cmd" in
      hash) choices+=' --files-from --files0-from' ;;
      compare) choices+=' --fast' ;;
      manifest) choices+=' -L --follow --exclude' ;;
      verify) choices+=' --root --strict --exclude' ;;
      duplicates) choices+=' --quick --exclude' ;;
      diff) choices+=' --exclude' ;;
    esac
  elif [[ "$cmd" == completion ]]; then
    ((shell_seen)) && return 0
    choices='bash zsh pwsh'
  elif [[ "$cmd" == man ]]; then
    return 0
  elif [[ -z "$cmd" ]] && ((!ended)); then
    choices='hash compare manifest verify duplicates diff completion man'
  else
    paths=1
  fi
  if ((!paths)); then
    # 只对静态候选做前缀比较；枚举无匹配时不能回退到文件补全。
    local -a candidates
    local candidate prefix="$value"
    [[ "$pending" != -a && "$pending" != --algorithm ]] || prefix="${value,,}"
    read -r -a candidates <<< "$choices"
    for word in "${candidates[@]}"; do
      candidate="$attached$word"
      [[ "$word" == "$prefix"* ]] && COMPREPLY+=("${candidate#"$replaced"}")
    done
    return 0
  fi
  search="$value"
  local original_search="$search" raw_value="$raw_cur"
  [[ -z "$attached" ]] || raw_value="${raw_value#"$attached"}"
  # 只展开未引用的家目录前缀，账户数据库查询不能用 HOME 猜测 ~user。
  if [[ "$raw_value" == '~/'* ]]; then
    search="$HOME/${search:2}"
  elif [[ "$raw_value" == '~'*/* ]]; then
    local account="${search%%/*}" home='' entry name rest
    account="${account:1}"
    if [[ "$account" == + ]]; then home="$PWD"
    elif [[ "$account" == - ]]; then home="${OLDPWD:-}"
    elif command -v getent >/dev/null 2>&1; then
      entry=$(getent passwd "$account") || true
      IFS=: read -r name rest rest rest rest home rest <<< "$entry"
      [[ "$name" == "$account" ]] || home=''
    elif [[ -r /etc/passwd ]]; then
      while IFS=: read -r name rest rest rest rest entry rest; do
        if [[ "$name" == "$account" ]]; then home="$entry"; break; fi
      done < /etc/passwd
    fi
    [[ -n "$home" ]] && search="$home/${search#*/}"
  fi
  if [[ "$search" != "$original_search" && "$replaced" == "$attached${original_search%%/*}/"* ]]; then
    replaced="$attached${search%"${original_search#*/}"}${replaced#"$attached${original_search%%/*}/"}"
  fi
  local had_dotglob=0 had_nullglob=0 candidate
  shopt -q dotglob && had_dotglob=1
  shopt -q nullglob && had_nullglob=1
  shopt -s dotglob nullglob
  for candidate in "$search"*; do
    [[ -d "$candidate" ]] && candidate+='/'
    candidate="$attached$candidate"
    COMPREPLY+=("${candidate#"$replaced"}")
  done
  ((had_dotglob)) || shopt -u dotglob
  ((had_nullglob)) || shopt -u nullglob
  compopt -o filenames 2>/dev/null || true
  return 0
}
complete -F _hashx hashx
)BASH";

constexpr std::string_view kZsh = R"ZSH(#compdef hashx
_hashx() {
  local cmd='' pending='' word cur="$PREFIX" ended=0 shell_seen=0 i
  local -a flags algorithms commands shells
  flags=(-h --help -V --version -q --quiet -v --verbose --no-color)
  algorithms=(md5 sha1 sha256 sha512 blake3)
  commands=(hash compare manifest verify duplicates diff completion man)
  shells=(bash zsh pwsh)
  # zsh 不按等号分词；Q 仅去引用，不执行用户内容。
  for ((i=2; i<CURRENT; ++i)); do
    word="${(Q)words[i]}"
    if [[ -n "$pending" ]]; then pending=''; continue; fi
    if ((ended)); then shell_seen=1; continue; fi
    if [[ "$word" == -- ]]; then ended=1; continue; fi
    case "$word" in
      -a|--algorithm|--files-from|--files0-from|--root|--exclude) pending="$word" ;;
      -*) ;;
      *) if [[ -z "$cmd" ]]; then cmd="$word"; else shell_seen=1; fi ;;
    esac
  done
  if ((!ended)) && [[ -z "$pending" ]]; then
    case "$cur" in
      --algorithm=*|--files-from=*|--files0-from=*|--root=*|--exclude=*)
        pending="${cur%%=*}"; compset -P "${pending}=" ;;
      -a?*) pending=-a; compset -P '-a' ;;
    esac
  fi
  if [[ -n "$pending" ]]; then
    [[ "$cmd" == completion || "$cmd" == man ]] && return
    case "$pending" in
      -a|--algorithm) compadd -M 'm:{A-Z}={a-z}' -a algorithms ;;
      --root|--files-from|--files0-from) _files ;;
      --exclude) return ;;
    esac
    return
  fi
  if ((!ended)) && [[ "$cur" == -* ]]; then
    [[ "$cmd" != completion && "$cmd" != man ]] && flags+=(--json -a --algorithm)
    case "$cmd" in
      hash|compare|manifest|verify|duplicates|diff) flags+=(--progress) ;;
    esac
    case "$cmd" in
      hash) flags+=(--files-from --files0-from) ;;
      compare) flags+=(--fast) ;;
      manifest) flags+=(-L --follow --exclude) ;;
      verify) flags+=(--root --strict --exclude) ;;
      duplicates) flags+=(--quick --exclude) ;;
      diff) flags+=(--exclude) ;;
    esac
    compadd -a flags
  elif [[ "$cmd" == completion ]]; then
    ((shell_seen)) || compadd -a shells
  elif [[ "$cmd" == man ]]; then
    return
  elif [[ -z "$cmd" ]] && ((!ended)); then
    compadd -a commands
  else
    _files
  fi
}
_hashx "$@"
)ZSH";

constexpr std::string_view kPwsh = R"PWSH(Register-ArgumentCompleter -Native -CommandName hashx -ScriptBlock {
  param($wordToComplete, $commandAst, $cursorPosition)
  $commands = @('hash','compare','manifest','verify','duplicates','diff','completion','man')
  $common = @('-h','--help','-V','--version','-q','--quiet','-v','--verbose','--no-color')
  $valueOptions = @('-a','--algorithm','--files-from','--files0-from','--root','--exclude')
  # 以 AST 的实际范围定位当前词，不能用完整词长度推算行中光标。
  $elements = @($commandAst.CommandElements | Select-Object -Skip 1)
  $current = $elements | Where-Object { $_.Extent.StartOffset -lt $cursorPosition -and $_.Extent.EndOffset -ge $cursorPosition } | Select-Object -First 1
  $start = $cursorPosition
  if ($current) {
    $start = $current.Extent.StartOffset
    $wordToComplete = $current.Extent.Text.Substring(0, $cursorPosition - $start)
  }
  $words = @($elements | Where-Object { $_.Extent.EndOffset -le $start } | ForEach-Object {
    if ($_ -is [Management.Automation.Language.StringConstantExpressionAst]) { $_.Value } else { $_.Extent.Text }
  })
  $cmd = ''; $pending = ''; $ended = $false; $shellSeen = $false
  foreach ($w in $words) {
    if ($pending) { $pending = ''; continue }
    if ($ended) { $shellSeen = $true; continue }
    if ($w -ceq '--') { $ended = $true; continue }
    if ($w -cin $valueOptions) { $pending = $w; continue }
    if ($w.StartsWith('-')) { continue }
    if (-not $cmd) { $cmd = $w } else { $shellSeen = $true }
  }
  $choices = @(); $attached = ''; $value = $wordToComplete; $paths = $false
  $tokens = $null; $errors = $null
  $parsed = [Management.Automation.Language.Parser]::ParseInput('hashx ' + $value, [ref]$tokens, [ref]$errors)
  $literalCommand = $parsed.Find({ param($node) $node -is [Management.Automation.Language.CommandAst] }, $true)
  if ($literalCommand -and $literalCommand.CommandElements.Count -eq 2) {
    $literal = $literalCommand.CommandElements[1]
    if ($literal -is [Management.Automation.Language.StringConstantExpressionAst] -or
        $literal -is [Management.Automation.Language.ExpandableStringExpressionAst]) { $value = $literal.Value }
  }
  if (-not $ended -and -not $pending) {
    if ($value -cmatch '(?s)^(--algorithm|--files-from|--files0-from|--root|--exclude)=(.*)$') {
      $pending = $Matches[1]; $attached = $pending + '='; $value = $Matches[2]
    } elseif ($value -cmatch '^-a(.+)$') {
      $pending = '-a'; $attached = '-a'; $value = $Matches[1]
    }
  }
  if ($pending) {
    if ($cmd -cnotin @('completion','man')) {
      switch -CaseSensitive ($pending) {
        { $_ -cin @('-a','--algorithm') } { $choices = @('md5','sha1','sha256','sha512','blake3') }
        { $_ -cin @('--root','--files-from','--files0-from') } { $paths = $true }
      }
    }
  } elseif (-not $ended -and $value.StartsWith('-')) {
    $choices = $common
    if ($cmd -cnotin @('completion','man')) { $choices += @('--json','-a','--algorithm') }
    if ($cmd -cin @('hash','compare','manifest','verify','duplicates','diff')) { $choices += '--progress' }
    switch -CaseSensitive ($cmd) {
      hash { $choices += @('--files-from','--files0-from') }
      compare { $choices += '--fast' }
      manifest { $choices += @('-L','--follow','--exclude') }
      verify { $choices += @('--root','--strict','--exclude') }
      duplicates { $choices += @('--quick','--exclude') }
      diff { $choices += '--exclude' }
    }
  } elseif ($cmd -ceq 'completion') {
    if (-not $shellSeen) { $choices = @('bash','zsh','pwsh') }
  } elseif ($cmd -ceq 'man') {
    $choices = @()
  } elseif (-not $cmd -and -not $ended) {
    $choices = $commands
  } else { $paths = $true }
  $results = @(
    $comparison = if ($pending -cin @('-a','--algorithm')) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
    foreach ($choice in $choices) {
      if ($choice.StartsWith($value, $comparison)) {
        [Management.Automation.CompletionResult]::new($attached + $choice, $choice, 'ParameterValue', $choice)
      }
    }
    if ($paths) {
      $prefix = $value
      # 仅 ~/ 或 ~\ 前缀使用家目录；其余内容按文件系统字面值处理。
      if ($prefix -eq '~') { $prefix = $HOME + [IO.Path]::DirectorySeparatorChar }
      elseif ($prefix.StartsWith('~/') -or $prefix.StartsWith('~\')) { $prefix = $HOME + $prefix.Substring(1) }
      $separator = $prefix.LastIndexOf('/')
      if ([IO.Path]::DirectorySeparatorChar -eq '\') { $separator = [Math]::Max($separator, $prefix.LastIndexOf('\')) }
      $parent = if ($separator -ge 0) { $prefix.Substring(0, $separator + 1) } else { '.' }
      $leaf = $prefix.Substring($separator + 1)
      $comparison = if ([IO.Path]::DirectorySeparatorChar -eq '\') { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
      Get-ChildItem -LiteralPath $parent -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name.StartsWith($leaf, $comparison) } | ForEach-Object {
        $path = if ($separator -ge 0) { $parent + $_.Name } else { $_.Name }
        if ($_.PSIsContainer) { $path += [IO.Path]::DirectorySeparatorChar }
        # 整个参数单引号包裹，等号附着值也不执行插值，嵌入单引号加倍。
        $quoted = "'" + ($attached + $path).Replace("'", "''") + "'"
        [Management.Automation.CompletionResult]::new($quoted, $_.Name, 'ProviderItem', $path)
      }
    }
  )
  if ($results.Count) { $results; return }
  # 原生 completer 零输出会触发 PowerShell 的文件兜底；用字面原词作无操作占位。
  # 空词用空白（不插入新参数），非空词只改变引用，不改变参数字节。
  $unchanged = if ($wordToComplete.Length) { "'" + ($attached + $value).Replace("'", "''") + "'" } else { ' ' }
  [Management.Automation.CompletionResult]::new($unchanged, '(no matches)', 'Text', 'No matching hashx completion')
})PWSH";

constexpr std::string_view kMan = R"MAN(.SH NAME
hashx \- read-only file hashes and directory manifests
.SH SYNOPSIS
.B hashx
[global options] command [command options] [paths]
.SH COMMANDS
.TP
.B hash paths... | hash --files-from list | hash --files0-from list
Hash files; exact - reads stdin content or a path list respectively.
.TP
.B compare [--fast] path-a path-b
Compare content. --fast skips hashing when file sizes differ.
.TP
.B manifest [-L|--follow] [--exclude glob] root
Generate a sorted manifest. Follow directory symlinks/junctions only with --follow.
.TP
.B verify [--root directory] [--strict] [--exclude glob] manifest-file
Verify JSON or GNU checksums. Exact - reads stdin. --strict also rejects extra regular files.
.TP
.B duplicates [--quick] [--exclude glob] root
Group identical regular files. --quick hashes only non-singleton size buckets.
.TP
.B diff [--exclude glob] root-a root-b
Compare relative paths and content hashes in two trees.
.TP
.B completion bash|zsh|pwsh
Print an embedded shell completion script with LF endings. No installation and no --json.
.TP
.B man
Print this embedded roff page with LF endings. No installation and no --json.
.SH OPTIONS
.TP
.B -h, --help
Show help and runnable examples.
.TP
.B -V, --version
Show the current version.
.TP
.B --json
Structured output for the six data commands only; diagnostics remain on stderr.
.TP
.B -q, --quiet
Result-only output; disables progress.
.TP
.B -v, --verbose
Detailed diagnostics; repeat for more detail.
.TP
.B --no-color
Disable color, taking precedence over NO_COLOR and non-TTY detection.
.TP
.B -a, --algorithm md5|sha1|sha256|sha512|blake3
Hash algorithm (default sha256); not accepted by completion or man.
.TP
.B --progress
Opt-in for hash, compare, manifest, verify, duplicates and diff only.
TTY stderr displays one carriage-return line at most 10 times per second;
quiet or redirected stderr silently disables it. Compatible with --json.
Known totals display [completed/total] read/total bytes (percent) current path.
Unknown totals (stdin, including verify -) display read bytes only.
Progress is cleared before other diagnostics and on completion.
.TP
.B --exclude glob
Repeatable relative-path filter for manifest, strict verify, duplicates and diff.
.TP
.B --files-from list, --files0-from list
Hash paths from a newline or NUL-delimited list; mutually exclusive with positional paths.
.TP
.B --fast, -L, --follow, --root directory, --strict, --quick
Command-specific switches described above; not global options.
.SH EXIT STATUS
.TP
.B 0
Success (including static artifacts).
.TP
.B 1
Unequal content, verification failure, partial scan failure or general negative result.
.TP
.B 2
Usage error, including unknown completion shell and --json on static artifacts.
.TP
.B 3
Invalid input.
.TP
.B 4
Resource not found.
.TP
.B 5
Permission denied.
.TP
.B 10-63
Reserved tool-specific codes; none currently assigned.
.TP
.B 124
Timeout (reserved).
.SH EXAMPLES
.nf
hashx hash samples/fixtures/tree/src/main.cpp
hashx compare samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
hashx manifest samples/fixtures/tree --json
hashx hash --progress samples/fixtures/tree/src/main.cpp
hashx completion bash
hashx man
.fi
.SH LIMITATIONS
Read-only; no file output, new algorithms or empty-directory manifest entries.
)MAN";

std::string lf_text(std::string_view text) {
    std::string result;
    result.reserve(text.size() + 1);
    for (char c : text) {
        if (c != '\r') {
            result += c;
        }
    }
    if (result.empty() || result.back() != '\n') {
        result += '\n';
    }
    return result;
}
}  // namespace

std::string completion_script(std::string_view shell) {
    if (shell == "bash") return lf_text(kBash);
    if (shell == "zsh") return lf_text(kZsh);
    if (shell == "pwsh") return lf_text(kPwsh);
    return {};
}

std::string man_page() {
    return lf_text(std::string(".TH HASHX 1 \"2026-11-16\" \"hashx ") + hashx::kToolVersion + "\"\n" + std::string(kMan));
}
}  // namespace hashx::docs
