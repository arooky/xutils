#!/usr/bin/env bash
set -euo pipefail
executable=$1
temporary=$(mktemp -d)
cleanup() {
  local path
  for path in "${created_files[@]}"; do rm -f -- "$temporary/$path"; done
  for path in account-home 'literal[dir]' 'space dir'; do
    [[ ! -d "$temporary/$path" ]] || rmdir -- "$temporary/$path"
  done
  rmdir -- "$temporary"
}
created_files=(completion.bash)
trap cleanup EXIT
if [[ -n "${2:-}" ]]; then
  # 实现阶段可提取模板轻量检查；CTest 不传此参数，必须从实际产物导出。
  cp -- "$2" "$temporary/completion.bash"
else
  "$executable" completion bash > "$temporary/completion.bash"
fi
bash -n "$temporary/completion.bash"
source "$temporary/completion.bash"
pushd "$temporary" > /dev/null
for name in 'space name.txt' "single'quote.txt" 'dollar$money.txt' 'tick`name.txt' \
  '中文文件.txt' '--path.txt' '--algorithm' 'sh-file.txt' 'bad-enum.txt' \
  'normal.txt' 'completion-file.txt' 'equal=name.txt' '[literal].txt' \
  '$(touch HASHX_UNSAFE).txt'; do
  : > "$name"
  created_files+=("$name")
done
mkdir 'space dir' 'literal[dir]'
: > 'space dir/nested file.txt'
: > 'literal[dir]/nested.txt'
created_files+=('space dir/nested file.txt' 'literal[dir]/nested.txt')
# NTFS 不接受换行文件名；Linux 门禁必须运行，不以 Windows 成功替代。
if [[ "$OSTYPE" != msys* && "$OSTYPE" != cygwin* ]]; then
  : > $'line\nbreak.txt'
  created_files+=($'line\nbreak.txt')
fi
run() {
  COMP_WORDS=(hashx "$@")
  COMP_CWORD=$((${#COMP_WORDS[@]}-1))
  _hashx
}
contains() {
  local expected=$1 candidate
  for candidate in "${COMPREPLY[@]}"; do
    [[ "$candidate" == "$expected" ]] && return 0
  done
  return 1
}
check() {
  local expected=$1
  shift
  run "$@"
  contains "$expected" || { printf '缺少候选 %q，实际：' "$expected" >&2; printf '%q ' "${COMPREPLY[@]}" >&2; return 1; }
  printf 'PASS 候选 %q\n' "$expected"
}
reject() {
  local unexpected=$1
  shift
  run "$@"
  if contains "$unexpected"; then printf '误荐候选 %q\n' "$unexpected" >&2; return 1; fi
  printf 'PASS 无误荐 %q\n' "$unexpected"
}
empty() {
  run "$@"
  if ((${#COMPREPLY[@]})); then printf '应无候选：%q\n' "${COMPREPLY[@]}" >&2; return 1; fi
  printf 'PASS 空候选\n'
}
check hash ha
check hash --json ha
check hash -a sha256 ha
check hash --algorithm = sha256 ha
check hash --algorithm=sha256 ha
check hash -asha256 ha
# 等号默认分词、空值、短选项附着和大小写不敏感算法。
for option in -a --algorithm; do
  check sha256 hash "$option" sh
  check sha256 hash "$option" ''
  check sha256 hash "$option" = sh
  check sha256 hash "$option" = ''
  check sha256 hash "$option" =
  check =sha256 hash "$option" =sh
  check sha256 hash "$option" SH
  empty hash "$option" bad
  empty hash "$option" --p
  check --files-from hash "$option" completion --f
  check --files-from hash "$option" man --f
  check --files-from hash "$option" -- --f
 done
check --algorithm=sha256 hash --algorithm=sh
check --algorithm=sha256 hash --algorithm=
check -asha256 hash -ash
empty hash --algorithm=bad
empty hash -abad
# 路径选项：前词 = 不能无条件当算法，值优先于命令和旗标。
for spec in 'verify --root' 'hash --files-from' 'hash --files0-from'; do
  read -r command option <<< "$spec"
  check sh-file.txt "$command" "$option" sh
  reject sha256 "$command" "$option" sh
  check sh-file.txt "$command" "$option" = sh
  reject sha256 "$command" "$option" = sh
  check sh-file.txt "$command" "$option" =
  check sh-file.txt "$command" "$option" = ''
  check '=sh-file.txt' "$command" "$option" =sh
  check "$option=sh-file.txt" "$command" "$option=sh"
  check "$option=sh-file.txt" "$command" "$option="
  check '--path.txt' "$command" "$option" --p
  check normal.txt "$command" "$option" completion n
  check normal.txt "$command" "$option" = man n
  check normal.txt "$command" "$option=completion" n
  check "space name.txt" "$command" "$option" sp
  check "$option=space name.txt" "$command" "$option=sp"
  check normal.txt "$command" "$option" '' n
 done
check --directories manifest --d
check --manifests diff --m
check --renames diff --manifests --r
empty manifest --exclude ''
empty manifest --exclude=sp
empty verify --strict --exclude = sh
check normal.txt verify --strict --exclude completion n
check normal.txt --files-from = completion hash n
# 工件命令只有一个 shell 参数，不提供数据旗标，也不回退到路径。
check pwsh completion p
check pwsh -q completion -- p
check --help completion --h
check --help man --h
empty completion bad
empty completion bash ''
empty completion -- bash ''
empty completion --progress
empty completion --algorithm sh
empty man ''
empty man -- ''
empty man --algorithm sh
check --follow manifest --f
check --fast compare --f
check --quick duplicates --q
check --exclude diff --e
# -- 后负号只是路径；选项值或后续位置路径不重新识别为命令。
check --path.txt hash -- --p
reject --progress hash -- --p
check normal.txt hash -- --algorithm n
check normal.txt hash completion n
check normal.txt hash man n
check --strict verify --root -- --s
empty hash --algorithm bad
# 路径引用、特殊字节及字面通配符。
check 'space name.txt' hash sp
check 'space name.txt' hash "'spa"
check 'space name.txt' hash '"spa'
check 'space name.txt' hash 'space\ n'
check "single'quote.txt" hash si
check "single'quote.txt" hash "single\\'qu"
check 'dollar$money.txt' hash do
check 'tick`name.txt' hash ti
check '中文文件.txt' hash 中
check 'equal=name.txt' hash eq
check '[literal].txt' hash '['
check 'literal[dir]/nested.txt' hash 'literal[dir]/ne'
check 'space dir/nested file.txt' hash 'space\ dir/ne'
check 'space name.txt' hash ''
check '$(touch HASHX_UNSAFE).txt' hash '$('
[[ ! -e HASHX_UNSAFE ]]
if [[ "$OSTYPE" != msys* && "$OSTYPE" != cygwin* ]]; then
  check $'line\nbreak.txt' hash li
  check $'line\nbreak.txt' hash $'line\nb'
fi
# 家目录全用自建夹具；~user 必须查询账户数据库，不误用当前 HOME。
original_home=$HOME
HOME=$temporary
check "$temporary/space name.txt" hash '~/sp'
check "--files-from=$temporary/space name.txt" hash '--files-from=~/sp'
mkdir account-home
: > 'account-home/account file.txt'
created_files+=('account-home/account file.txt')
getent() {
  if [[ "$1" == passwd && "$2" == hashx_fixture_account ]]; then
    printf 'hashx_fixture_account:x:123:123:fixture:%s/account-home:/bin/sh\n' "$temporary"
  else return 2; fi
}
original_user=${USER-}
had_user=${USER+x}
USER=hashx_fixture_account
check "$temporary/account-home/account file.txt" hash '~hashx_fixture_account/ac'
empty hash '~unknown_hashx_fixture/ac'
check "$temporary/space name.txt" hash '~+/sp'
if [[ -n "$had_user" ]]; then USER=$original_user; else unset USER; fi
unset -f getent
HOME=$original_home
# 行中光标忽略后续命令/--；Bash 原生传入的第二参数才是当前词前缀。
COMP_WORDS=(hashx verify --root = sh completion --)
COMP_CWORD=4
_hashx
contains sh-file.txt
if contains sha256; then
  printf '误荐候选 sha256：行中光标的路径值\n' >&2
  exit 1
fi
COMP_WORDS=(hashx hash --algorithm sha512 normal.txt)
COMP_CWORD=3
_hashx hashx sh --algorithm
contains sha256
COMP_WORDS=(hashx completion pwsh normal.txt)
COMP_CWORD=2
_hashx hashx p completion
contains pwsh
COMP_WORDS=(hashx ha --algorithm sha256)
COMP_CWORD=1
_hashx hashx ha hashx
contains hash
printf 'PASS 行中光标及安全性\n'
for option in '' '--files-from=' '--files0-from='; do
  COMP_LINE="hashx hash ${option}equal=n"
  COMP_POINT=${#COMP_LINE}
  COMP_WORDS=(hashx hash)
  if [[ -n "$option" ]]; then COMP_WORDS+=("${option%=}" =); fi
  COMP_WORDS+=(equal = n)
  COMP_CWORD=$((${#COMP_WORDS[@]}-1))
  _hashx hashx n =
  contains name.txt
  if contains normal.txt; then
    printf '误荐候选 normal.txt：等号路径仅替换后缀\n' >&2
    exit 1
  fi
  printf 'PASS 等号路径保留前缀且只替换后缀\n'
done
for line in 'hashx hash equal=-- --alg' "hashx hash 'equal=--' --alg" 'hashx hash "equal=--" --alg' 'hashx hash equal\=-- --alg'; do
  COMP_LINE="$line"
  COMP_POINT=${#COMP_LINE}
  COMP_WORDS=(hashx hash equal = -- --alg)
  COMP_CWORD=5
  _hashx hashx --alg --
  contains --algorithm
  printf 'PASS 历史路径等号不是参数结束边界\n'
done
COMP_LINE='hashx hash equal=-- --algorithm completion --root'
cursor_line='hashx hash equal=-- --alg'
COMP_POINT=${#cursor_line}
COMP_WORDS=(hashx hash equal = -- --algorithm completion --root)
COMP_CWORD=5
_hashx hashx --alg --
contains --algorithm
COMP_LINE='hashx verify --root equal=-- --s'
COMP_POINT=${#COMP_LINE}
COMP_WORDS=(hashx verify --root equal = -- --s)
COMP_CWORD=6
_hashx hashx --s --
contains --strict
unset COMP_LINE COMP_POINT
check normal.txt no
check normal.txt normal.txt no
check normal.txt -- no
check normal.txt --files-from no
check --files-from --files
popd > /dev/null
