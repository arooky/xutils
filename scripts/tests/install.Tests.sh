#!/usr/bin/env bash
# 参数为 Linux ZIP 目录。可追加一个工具名做局部复验。
set -euo pipefail
here=$(cd -P -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
packages=$(realpath -e -- "${1:?请指定 Linux ZIP 目录}")
tmp=$(mktemp -d /tmp/xutils-install.XXXXXXXX)
trap 'rm -rf -- "$tmp"' EXIT
export HOME="$tmp/home with spaces"
bin=$HOME/.local/bin
root=$HOME/.local/share/xutils
export PATH="$bin:/usr/bin:/bin"
mkdir -p -- "$bin"
run() { timeout 20 bash "$here/install.sh" "$@" >/dev/null; }
reject() {
    if run "$@" 2>"$tmp/error"; then
        printf '意外接受了 %s\n' "$*" >&2
        exit 1
    else
        result=$?
        [[ $result -lt 124 && -s $tmp/error ]]
    fi
}

if [[ -z ${2:-} ]]; then
    expected=$(awk -F '\t' '{print $1 "-" $2 "-linux-x64.zip"}' "$here/linux-x64.tsv" | LC_ALL=C sort)
    archives=$(find "$packages" -maxdepth 1 -type f -name '*-linux-x64.zip' -printf '%f\n' | LC_ALL=C sort)
    [[ $archives == "$expected" ]] || { echo 'Linux 清单与本批 ZIP 不符' >&2; exit 1; }
fi
count=0
while IFS=$'\t' read -r tool version digest tag; do
    if [[ -n ${2:-} && $tool != "$2" ]]; then continue; fi
    sample=$tool
    sample_version=$version
    run "$tool" --package-dir "$packages"
    [[ $(readlink -- "$bin/$tool") == "$root/$tool/$tool" ]]
    [[ $(timeout 10 "$bin/$tool" --version) == "$tool $version" ]]
    [[ -s $root/$tool/manifest.json && -s $root/$tool/LICENSE && -d $root/$tool/licenses ]]
    run "$tool" --action uninstall
    [[ ! -e $root/$tool && ! -L $bin/$tool && ! -e $bin/$tool ]]
    (( ++count ))
done < "$here/linux-x64.tsv"
[[ $count -gt 0 ]]

# 旧脚本只能离线运行，不允许继续下载已撤销的标签。
tool=$sample
version=$sample_version
expected_file=$tool-$version-linux-x64.zip
reject "$tool"
run "$tool" --package-dir "$packages"
target=$root/$tool
link=$bin/$tool
reject "$tool" --package-dir "$packages"
mkdir "$tmp/bad"
printf 'broken' > "$tmp/bad/$expected_file"
reject "$tool" --action update --package-dir "$tmp/bad"
[[ $(timeout 10 "$link" --version) == "$tool $version" ]]
run "$tool" --action update --package-dir "$packages"

printf '保留' > "$target/notes.txt"
reject "$tool" --action uninstall
reject "$tool" --action update --package-dir "$packages"
[[ $(< "$target/notes.txt") == 保留 ]]
rm -- "$target/notes.txt"
cp -- "$target/LICENSE" "$tmp/license"
printf '改动' >> "$target/LICENSE"
reject "$tool" --action uninstall
cp -- "$tmp/license" "$target/LICENSE"
ln -sfnT -- "$tmp/other" "$link"
reject "$tool" --action uninstall
[[ $(readlink -- "$link") == "$tmp/other" && -f $target/$tool ]]
ln -sfnT -- "$target/$tool" "$link"
run "$tool" --action uninstall

printf '已有' > "$link"
reject "$tool" --package-dir "$packages"
[[ $(< "$link") == 已有 ]]
chmod +x "$link"
reject "$tool" --package-dir "$packages" --bin-dir "$tmp/another"
rm -- "$link"
ln -s -- "$tmp/bad" "$tmp/symlink"
reject "$tool" --package-dir "$packages" --root "$tmp/symlink/subdir"
[[ ! -e $tmp/bad/subdir ]]
reject "$tool" --package-dir "$packages" --bin-dir relative
reject "../$tool" --package-dir "$packages"
custom=(--root "$tmp/custom root" --bin-dir "$tmp/custom bin")
run "$tool" --package-dir "$packages" "${custom[@]}"
[[ $(timeout 10 "$tmp/custom bin/$tool" --version) == "$tool $version" ]]
run "$tool" --action uninstall "${custom[@]}"
[[ ! -L "$tmp/custom bin/$tool" && ! -e "$tmp/custom root/$tool" ]]
mkdir "$target"
reject "$tool" --package-dir "$packages"
[[ -d $target && ! -e $target/$tool ]]
printf '通过：%d 个 Linux 工具的安装、版本与卸载，以及 %s 更新、下载参数与保护用例。\n' "$count" "$tool"
