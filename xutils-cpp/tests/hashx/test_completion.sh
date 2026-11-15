#!/usr/bin/env bash
set -euo pipefail
executable=$1
temporary=$(mktemp -d)
trap 'rm -rf "$temporary"' EXIT
"$executable" completion bash > "$temporary/completion.bash"
bash -n "$temporary/completion.bash"
source "$temporary/completion.bash"
pushd "$temporary" > /dev/null
: > 'space name.txt'
: > $'line\nbreak.txt'
: > "single'quote.txt"
check() {
  local expected=$1 candidate
  shift
  COMP_WORDS=(hashx "$@")
  COMP_CWORD=$((${#COMP_WORDS[@]}-1))
  _hashx
  for candidate in "${COMPREPLY[@]}"; do
    if [[ "$candidate" == "$expected" ]]; then
      printf 'PASS %q\n' "$expected"
      return
    fi
  done
  printf 'Missing completion %q\n' "$expected" >&2
  return 1
}
check pwsh completion p
check sha256 hash --algorithm sh
check --algorithm=sha256 hash --algorithm=sh
check -asha256 hash -ash
check --follow manifest --f
check 'space name.txt' hash sp
check $'line\nbreak.txt' hash li
check "single'quote.txt" hash si
check 'space name.txt' hash ''
popd > /dev/null
