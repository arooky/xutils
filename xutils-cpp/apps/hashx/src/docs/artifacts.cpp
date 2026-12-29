#include "artifacts.hpp"
#include "version.hpp"

namespace hashx::docs {
namespace {
constexpr std::string_view kBash = R"BASH(_hashx() {
  # Bash 传入的第二参数只到光标；COMP_WORDS 仍可能含光标后的文本。
  local cur="${2-${COMP_WORDS[COMP_CWORD]}}"
  local cmd='' word pending='' equals=0 ended=0 shell_seen=0 offer_commands=0 i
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
      *) if [[ -z "$cmd" ]]; then
           case "$word" in hash|compare|manifest|verify|duplicates|diff|completion|man) cmd="$word" ;; *) cmd=hash ;; esac
         else shell_seen=1; fi ;;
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
    [[ "$cmd" != completion && "$cmd" != man ]] && choices+=' --progress'
    case "$cmd" in
      ''|hash) choices+=' --files-from --files0-from' ;;
      compare) choices+=' --fast' ;;
      manifest) choices+=' -L --follow --directories --exclude' ;;
      verify) choices+=' --root --strict --exclude' ;;
      duplicates) choices+=' --quick --exclude' ;;
      diff) choices+=' --exclude --manifests --renames' ;;
    esac
  elif [[ "$cmd" == completion ]]; then
    ((shell_seen)) && return 0
    choices='bash zsh pwsh'
  elif [[ "$cmd" == man ]]; then
    return 0
  elif [[ -z "$cmd" ]] && ((!ended)); then
    choices='hash compare manifest verify duplicates diff completion man'
    offer_commands=1; paths=1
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
  if ((offer_commands)); then
    for word in $choices; do [[ "$word" != "$value"* ]] || COMPREPLY+=("$word"); done
  fi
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
      *) if [[ -z "$cmd" ]]; then
           case "$word" in hash|compare|manifest|verify|duplicates|diff|completion|man) cmd="$word" ;; *) cmd=hash ;; esac
         else shell_seen=1; fi ;;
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
      ''|hash|compare|manifest|verify|duplicates|diff) flags+=(--progress) ;;
    esac
    case "$cmd" in
      ''|hash) flags+=(--files-from --files0-from) ;;
      compare) flags+=(--fast) ;;
      manifest) flags+=(-L --follow --directories --exclude) ;;
      verify) flags+=(--root --strict --exclude) ;;
      duplicates) flags+=(--quick --exclude) ;;
      diff) flags+=(--exclude --manifests --renames) ;;
    esac
    compadd -a flags
  elif [[ "$cmd" == completion ]]; then
    ((shell_seen)) || compadd -a shells
  elif [[ "$cmd" == man ]]; then
    return
  elif [[ -z "$cmd" ]] && ((!ended)); then
    compadd -a commands
    _files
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
    if (-not $cmd) { $cmd = if ($w -cin $commands) { $w } else { 'hash' } } else { $shellSeen = $true }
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
    if ($cmd -cin @('','hash','compare','manifest','verify','duplicates','diff')) { $choices += '--progress' }
    if (-not $cmd) { $choices += @('--files-from','--files0-from') }
    switch -CaseSensitive ($cmd) {
      hash { $choices += @('--files-from','--files0-from') }
      compare { $choices += '--fast' }
      manifest { $choices += @('-L','--follow','--directories','--exclude') }
      verify { $choices += @('--root','--strict','--exclude') }
      duplicates { $choices += @('--quick','--exclude') }
      diff { $choices += @('--exclude','--manifests','--renames') }
    }
  } elseif ($cmd -ceq 'completion') {
    if (-not $shellSeen) { $choices = @('bash','zsh','pwsh') }
  } elseif ($cmd -ceq 'man') {
    $choices = @()
  } elseif (-not $cmd -and -not $ended) {
    $choices = $commands
    $paths = $true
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

constexpr std::string_view kMan = R"MAN(.SH 名称
hashx \- 计算文件摘要，比较内容，生成并核对目录清单
.SH 用法
.nf
hashx [选项] 文件...
hashx 操作 [选项] 对象...
.fi
.SH 常用任务
直接传入一个或多个文件计算SHA-256。用 - 读取标准输入内容，用 -q 只输出摘要。
第一个对象与操作同名时使用 -- 或 ./ 前缀，例如 hashx -- hash。
用 manifest 生成目录清单，用 verify 核对；结果写标准输出，可重定向保存。
.SH 操作
.TP
.B hash 文件... | hash --files-from 清单 | hash --files0-from 清单
与默认摘要入口相同。路径清单逐行或按NUL分隔，精确的 - 从标准输入读取清单。
NUL 清单须非空，每条路径都要以 NUL 结尾。零字节、空项或缺失末尾 NUL 时返回 3。
先检查上游退出码。已收到的完整记录不能证明上游扫描成功。
文件列表、--files-from、--files0-from互斥。列表先完整校验再读取文件；多个文件读取失败后仍处理其余文件。
.TP
.B compare [--fast] 文件甲 文件乙
比较文件内容；0表示相同，1表示不同。--fast 在大小不同时直接判为不同。
.TP
.B manifest [-L|--follow] [--directories] [--exclude 模式] 目录
生成按路径排序的清单。默认不进入目录链接，--follow进入并检测循环。
--directories 记录空目录和中间目录，配合 --json 保存为 v2 清单。
--json 要求根路径和清单中的路径均为合法 UTF-8。无法无损保存时返回 3，result 为 null。
.TP
.B verify [--root 目录] [--strict] [--exclude 模式] 清单
接受JSON目录清单或GNU校验和行；精确的 - 从标准输入读取。
GNU 行的文件名不能含 NUL，Windows 还要求合法 UTF-8。违反时整份清单返回 3。
下载后先从可信渠道取得 SHA256SUMS。每行是完整的 SHA-256 摘要、两个空格和文件名。
先检查路径。--root 指定相对路径的起点，不限制绝对路径。内容相符不能证明来源可信。
每项显示 OK 或 FAILED。用 -v 在标准错误查看失败原因，或在 JSON 的 result.files 中区分 mismatch 与 missing。
0 表示全部通过，1 表示不一致或部分失败。JSON 中声明的大小也会核对。--strict 还检查未收录文件，v2 同时核对目录。--exclude 仅筛选额外扫描。严格核对的根目录不存在返回 4，无权列举返回 5。
.TP
.B duplicates [--quick] [--exclude 模式] 目录
列出内容相同的普通文件，不删除文件。--quick先按大小分组。
.TP
.B diff [--exclude 模式] 目录甲 目录乙
按相对路径和内容比较，报告新增、删除和变化；0表示相同，1表示不同。
.TP
.B diff --manifests [--renames] 旧清单 新清单
只读取两个同格式、同算法的 JSON 清单，按相对路径比较，v2 另报告目录变化。
--renames 将相同摘要及大小的删除和新增文件分组，仅表示候选。不能与 --progress 或 --exclude 同用。
.TP
.B completion bash|zsh|pwsh
输出对应shell的补全脚本，不修改配置。文件候选按字面值引用，不执行文件名中的内容。
.TP
.B man
输出本手册，可保存为hashx.1后用man阅读。
.SH 选项
.TP
.B -h, --help
显示当前操作的用法及例子。
.TP
.B -V, --version
显示版本。
.TP
.B --json
输出JSON结果；提示、错误诊断和进度仍写标准错误。六个数据操作采用同一结果模型。
.TP
.B -q, --quiet
只输出结果，关闭进度。
.TP
.B -v, --verbose
增加诊断，可重复使用。
.TP
.B --no-color
禁用颜色，优先于NO_COLOR；非终端自动无色。
.TP
.B -a, --algorithm md5|sha1|sha256|sha512|blake3
选择算法，默认sha256。MD5和SHA-1仅用于兼容已有清单，不应用于抵御恶意篡改。
.TP
.B --progress
显示终端读取进度，仅用于数据操作。标准错误不是终端或启用quiet时隐藏；与JSON兼容。
读取总量未知时显示已读字节；结束及其他诊断前清除进度。
.TP
.B --exclude 模式
可重复的相对路径过滤，适用于manifest、strict verify、duplicates和diff。
.TP
.B --files-from 清单, --files0-from 清单
逐行或按NUL分隔读取UTF-8路径。NUL列表必须以NUL结尾；路径中的换行保留。
.TP
.B --fast, -L, --follow, --root 目录, --strict, --quick
对应操作的专属选项，含义见上。
.SH 退出状态
0 成功；1 比较不同、核对失败或部分失败；2 用法错误；3 输入无效；4 资源不存在；5 权限不足。
.SH 示例
把可信清单和其中列出的文件放在当前目录，先核对下载内容。
.nf
hashx verify --root . SHA256SUMS
hashx verify --root . -v SHA256SUMS
.fi
在当前目录准备文件 before.txt、它的副本 copy.txt 和一个含文件的 demo 目录。
.nf
hashx before.txt
hashx -q before.txt
hashx hash --progress before.txt
hashx compare before.txt copy.txt
hashx manifest demo --json | hashx verify -
hashx completion bash
hashx man
.fi
.SH 安全与边界
业务文件只读，不覆盖、删除或自动修复。大型清单使用自动清理的私有临时工作区，需要可用磁盘空间。
特殊文件拒绝，目录使用manifest。
文件摘要按原始字节流式读取，不修改编码和换行；目录快照不能阻止扫描期间文件变化。
JSON清单拒绝绝对文件路径和..分量；GNU清单允许绝对路径，核对前应检查来源是否可信。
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
