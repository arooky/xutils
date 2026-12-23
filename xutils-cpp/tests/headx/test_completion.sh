#!/usr/bin/env bash
set -euo pipefail
executable=$1
temporary=$(mktemp -d)
trap 'rm -rf "$temporary"' EXIT
if [[ -n "${2:-}" ]]; then
  # 实现阶段可使用已提取模板；CTest 默认从实际产物生成。
  cp -- "$2" "$temporary/completion.bash"
else
  "$executable" completion bash > "$temporary/completion.bash"
fi
bash -n "$temporary/completion.bash"
source "$temporary/completion.bash"
pushd "$temporary" > /dev/null
: > 'space name.txt'
: > $'line\nbreak.txt'
: > "single'quote.txt"
: > 'dollar$money.txt'
: > '--path.txt'
: > '--hex'
: > 'normal.txt'
: > 'completion-file.txt'
check() {
  local expected=$1 candidate
  shift
  COMP_WORDS=(headx "$@")
  COMP_CWORD=$((${#COMP_WORDS[@]}-1))
  _headx_complete
  for candidate in "${COMPREPLY[@]}"; do
    if [[ "$candidate" == "$expected" ]]; then
      printf 'PASS %q\n' "$expected"
      return
    fi
  done
  printf '缺少候选 %q\n' "$expected" >&2
  return 1
}
reject() {
  local unexpected=$1 candidate
  shift
  COMP_WORDS=(headx "$@")
  COMP_CWORD=$((${#COMP_WORDS[@]}-1))
  _headx_complete
  for candidate in "${COMPREPLY[@]}"; do
    if [[ "$candidate" == "$unexpected" ]]; then
      printf '误荐候选 %q\n' "$unexpected" >&2
      return 1
    fi
  done
  printf 'PASS 无误荐 %q\n' "$unexpected"
}
check 16 --hex ''
check 32 --hex 3
check --hex=32 --hex=3
check 32 --hex = 3
check normal.txt --hex 16 n
check '--path.txt' -- --p
reject --pe -- --p
check normal.txt -- --hex n
reject 16 -- --hex ''
check pwsh completion p
check pwsh -q completion -- p
reject pwsh completion pwsh ''
check completion-file.txt normal.txt c
reject completion normal.txt c
reject completion --json c
check 'space name.txt' sp
check $'line\nbreak.txt' li
check "single'quote.txt" si
check 'dollar$money.txt' do
check 'space name.txt' ''
# 在自建目录中验证家目录展开，不读取真实用户文件。
original_home=$HOME
HOME=$temporary
check "$temporary/space name.txt" '~/sp'
# 命名用户查询账户数据库，不能被 HOME 覆盖。隔离 stub 不读取真实用户文件。
mkdir account-home
: > 'account-home/account file.txt'
getent() {
  if [[ "$1" == passwd && "$2" == headx_fixture_account ]]; then
    printf 'headx_fixture_account:x:123:123:fixture:%s/account-home:/bin/sh\n' "$temporary"
  else
    return 2
  fi
}
# 同时把命名账户设为当前 USER，精确覆盖曾误用 HOME 的快捷分支。
original_user=${USER-}
had_user=${USER+x}
USER=headx_fixture_account
check "$temporary/account-home/account file.txt" '~headx_fixture_account/ac'
reject "$temporary/account-home/account file.txt" '~unknown_headx_account/ac'
if [[ -n "$had_user" ]]; then USER=$original_user; else unset USER; fi
unset -f getent
HOME=$original_home
COMP_WORDS=(headx --hex 3 normal.txt)
COMP_CWORD=2
_headx_complete
[[ " ${COMPREPLY[*]} " == *' 32 '* ]] || { printf '行中数值补全失败\n' >&2; exit 1; }
COMP_WORDS=(headx --p normal.txt)
COMP_CWORD=1
_headx_complete
[[ " ${COMPREPLY[*]} " == *' --pe-links '* ]] || { printf '行中选项补全失败\n' >&2; exit 1; }
printf 'PASS 行中光标\n'
check '--diagnose' '--entries' '--diag'
check '--files0-from' '--files0-f'
check 'normal.txt' '--files0-from' 'norm'
check '--files0-from=normal.txt' '--files0-from=norm'
popd > /dev/null
