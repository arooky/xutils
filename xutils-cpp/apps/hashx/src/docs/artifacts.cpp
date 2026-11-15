#include "artifacts.hpp"
#include "version.hpp"

namespace hashx::docs {
namespace {
constexpr std::string_view kBash = R"BASH(_hashx() {
  local cur="${COMP_WORDS[COMP_CWORD]}" prev="${COMP_WORDS[COMP_CWORD-1]}"
  local cmd='' word skip=0 ended=0 i
  local common='-h --help -V --version -q --quiet -v --verbose --no-color'
  COMPREPLY=()
  for ((i=1; i<COMP_CWORD; ++i)); do
    word="${COMP_WORDS[i]}"
    if ((skip)); then skip=0; continue; fi
    if [[ "$word" == -- ]]; then ended=1; break; fi
    case "$word" in
      -a|--algorithm|--files-from|--files0-from|--root|--exclude) skip=1 ;;
      hash|compare|manifest|verify|duplicates|diff|completion|man)
        if [[ -z "$cmd" ]]; then cmd="$word"; fi ;;
    esac
  done
  if ((!ended)); then
    local value="$cur" attached=''
    case "$cur" in
      --algorithm=*) attached='--algorithm='; value="${cur#--algorithm=}" ;;
      -a?*) attached='-a'; value="${cur#-a}" ;;
    esac
    if [[ -n "$attached" || "$prev" == -a || "$prev" == --algorithm || "$prev" == = ]]; then
      mapfile -t COMPREPLY < <(compgen -W 'md5 sha1 sha256 sha512 blake3' -- "$value")
      if [[ -n "$attached" ]]; then
        for i in "${!COMPREPLY[@]}"; do COMPREPLY[i]="$attached${COMPREPLY[i]}"; done
      fi
      return
    fi
    if [[ "$cmd" == completion ]]; then
      mapfile -t COMPREPLY < <(compgen -W "bash zsh pwsh $common" -- "$cur"); return
    fi
    if [[ "$cur" == -* ]]; then
      local flags="$common"
      [[ "$cmd" != completion && "$cmd" != man ]] && flags+=" --json -a --algorithm"
      [[ -n "$cmd" && "$cmd" != completion && "$cmd" != man ]] && flags+=' --progress'
      case "$cmd" in
        hash) flags+=' --files-from --files0-from' ;;
        compare) flags+=' --fast' ;;
        manifest) flags+=' -L --follow --exclude' ;;
        verify) flags+=' --root --strict --exclude' ;;
        duplicates) flags+=' --quick --exclude' ;;
        diff) flags+=' --exclude' ;;
      esac
      mapfile -t COMPREPLY < <(compgen -W "$flags" -- "$cur"); return
    fi
    if [[ -z "$cmd" && "$prev" != --files-from && "$prev" != --files0-from && "$prev" != --root && "$prev" != --exclude ]]; then
      mapfile -t COMPREPLY < <(compgen -W 'hash compare manifest verify duplicates diff completion man' -- "$cur"); return
    fi
    [[ "$cmd" == man ]] && return
  fi
  local had_dotglob=0 had_nullglob=0 candidate
  shopt -q dotglob && had_dotglob=1
  shopt -q nullglob && had_nullglob=1
  shopt -s dotglob nullglob
  for candidate in "$cur"*; do
    [[ -d "$candidate" ]] && candidate+='/'
    COMPREPLY+=("$candidate")
  done
  ((had_dotglob)) || shopt -u dotglob
  ((had_nullglob)) || shopt -u nullglob
  compopt -o filenames 2>/dev/null || true
}
complete -F _hashx hashx
)BASH";

constexpr std::string_view kZsh = R"ZSH(#compdef hashx
_hashx() {
  local context state state_descr line
  typeset -A opt_args
  local -a common data
  common=('-h[Help]' '--help[Help]' '-V[Version]' '--version[Version]'
          '-q[Quiet]' '--quiet[Quiet]' '*-v[Verbose]' '*--verbose[Verbose]' '--no-color[No color]')
  data=('--json[JSON output]' '-a[Algorithm]:algorithm:(md5 sha1 sha256 sha512 blake3)'
        '--algorithm[Algorithm]:algorithm:(md5 sha1 sha256 sha512 blake3)' '--progress[TTY stderr progress]')
  _arguments -C "${common[@]}" "${data[1,3]}" '1:command:->command' '*::argument:->argument'
  case $state in
    command) _values 'command' hash compare manifest verify duplicates diff completion man ;;
    argument)
      case $line[1] in
        completion) _arguments "${common[@]}" '1:shell:(bash zsh pwsh)' ;;
        man) _arguments "${common[@]}" ;;
        hash) _arguments "${common[@]}" "${data[@]}" '--files-from[Path list]:list:_files' '--files0-from[NUL path list]:list:_files' '*:file:_files' ;;
        compare) _arguments "${common[@]}" "${data[@]}" '--fast[Size precheck]' '1:left:_files' '2:right:_files' ;;
        manifest) _arguments "${common[@]}" "${data[@]}" '-L[Follow directory links]' '--follow[Follow directory links]' '*--exclude[Exclude glob]:glob:' '1:root:_files' ;;
        verify) _arguments "${common[@]}" "${data[@]}" '--root[Override root]:root:_files' '--strict[Reject extras]' '*--exclude[Exclude glob]:glob:' '1:manifest:_files' ;;
        duplicates) _arguments "${common[@]}" "${data[@]}" '--quick[Size buckets]' '*--exclude[Exclude glob]:glob:' '1:root:_files' ;;
        diff) _arguments "${common[@]}" "${data[@]}" '*--exclude[Exclude glob]:glob:' '1:left:_files' '2:right:_files' ;;
      esac ;;
  esac
}
_hashx "$@"
)ZSH";

constexpr std::string_view kPwsh = R"PWSH(Register-ArgumentCompleter -Native -CommandName hashx -ScriptBlock {
  param($wordToComplete, $commandAst, $cursorPosition)
  $commands = @('hash','compare','manifest','verify','duplicates','diff','completion','man')
  $common = @('-h','--help','-V','--version','-q','--quiet','-v','--verbose','--no-color')
  $data = @('--json','-a','--algorithm','--progress')
  $before = @($commandAst.CommandElements | Where-Object { $_.Extent.EndOffset -lt $cursorPosition - $wordToComplete.Length })
  $words = @($before | ForEach-Object { $_.Extent.Text.Trim("'", '"') })
  $cmd = $null; $skip = $false; $ended = $false
  for ($i = 1; $i -lt $words.Count; $i++) {
    $w = $words[$i]
    if ($skip) { $skip = $false; continue }
    if ($w -eq '--') { $ended = $true; break }
    if ($w -in @('-a','--algorithm','--files-from','--files0-from','--root','--exclude')) { $skip = $true; continue }
    if (-not $cmd -and $w -in $commands) { $cmd = $w }
  }
  $prev = if ($words.Count) { $words[-1] } else { '' }
  $choices = @(); $attached = ''; $value = $wordToComplete
  if (-not $ended) {
    if ($wordToComplete -match '^(--algorithm=|-a)(.+)$') {
      $attached = $Matches[1]; $value = $Matches[2]
      $choices = @('md5','sha1','sha256','sha512','blake3')
    }
    elseif ($prev -in @('-a','--algorithm')) { $choices = @('md5','sha1','sha256','sha512','blake3') }
    elseif ($cmd -eq 'completion') { $choices = @('bash','zsh','pwsh') + $common }
    elseif ($wordToComplete.StartsWith('-')) {
      $choices = $common
      if ($cmd -notin @('completion','man')) { $choices += $data[0..2] }
      if ($cmd -and $cmd -notin @('completion','man')) { $choices += '--progress' }
      switch ($cmd) {
        hash { $choices += @('--files-from','--files0-from') }
        compare { $choices += '--fast' }
        manifest { $choices += @('-L','--follow','--exclude') }
        verify { $choices += @('--root','--strict','--exclude') }
        duplicates { $choices += @('--quick','--exclude') }
        diff { $choices += '--exclude' }
      }
    }
    elseif (-not $cmd -and $prev -notin @('--files-from','--files0-from','--root','--exclude')) { $choices = $commands }
    elseif ($cmd -eq 'man') { return }
  }
  if ($choices.Count -gt 0) {
    $choices | Where-Object { $_.StartsWith($value, [StringComparison]::OrdinalIgnoreCase) } | ForEach-Object {
      [System.Management.Automation.CompletionResult]::new($attached + $_, $_, 'ParameterValue', $_)
    }
    return
  }
  $prefix = $wordToComplete.Trim("'", '"')
  $parent = if ($prefix) { Split-Path -Path $prefix -Parent } else { '.' }
  if (-not $parent) { $parent = '.' }
  $leaf = if ($prefix) { Split-Path -Path $prefix -Leaf } else { '' }
  Get-ChildItem -LiteralPath $parent -ErrorAction SilentlyContinue | Where-Object { $_.Name.StartsWith($leaf, [StringComparison]::OrdinalIgnoreCase) } | ForEach-Object {
    $path = if ($parent -eq '.') { $_.Name } else { Join-Path $parent $_.Name }
    if ($_.PSIsContainer) { $path += [IO.Path]::DirectorySeparatorChar }
    $quoted = "'" + $path.Replace("'", "''") + "'"
    [System.Management.Automation.CompletionResult]::new($quoted, $_.Name, 'ProviderItem', $path)
  }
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
