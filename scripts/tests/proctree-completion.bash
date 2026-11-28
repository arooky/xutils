#!/usr/bin/env bash
# 用真实 Bash 补全函数检查词边界；不运行被补全的业务命令。
set -euo pipefail
source "$1"
check() {
    local expected="$1"; shift
    COMP_WORDS=("$@")
    COMP_CWORD=$((${#COMP_WORDS[@]} - 1))
    _proctree_complete
    local actual
    printf -v actual '%s|' "${COMPREPLY[@]}"
    if [[ "$actual" != "$expected|" ]]; then
        printf '补全不符：%s；期望 %s；实际 %s\n' "${COMP_WORDS[*]}" "$expected" "$actual" >&2
        exit 1
    fi
}
check --completion proctree --complet
check bash proctree --completion b
check --completion=zsh proctree --completion=z
check dot proctree --format d
check --format=dot proctree --format=d
check dot proctree --format = d
check path,memory proctree --show path,m
check --show=path,memory proctree --show=path,m
check 5s proctree --interval 5s
check 1m proctree --timeout 1m
check 0 proctree --depth 0
check --ancestors proctree --name proctree --anc
check '' proctree -- --complet
check '' proctree --man --complet
check '' proctree --completion bash --complet
check '' proctree --name --complet
check '' proctree --pid --complet
printf 'Bash 实际补全消费：17 项通过\n'
