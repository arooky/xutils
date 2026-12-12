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

count=0
while IFS=$'\t' read -r tool version digest tag; do
    if [[ -n ${2:-} && $tool != "$2" ]]; then continue; fi
    run "$tool" --package-dir "$packages"
    [[ $(readlink -- "$bin/$tool") == "$root/$tool/$tool" ]]
    [[ $(timeout 10 "$bin/$tool" --version) == "$tool $version" ]]
    [[ -s $root/$tool/manifest.json && -s $root/$tool/LICENSE && -d $root/$tool/licenses ]]
    run "$tool" --action uninstall
    [[ ! -e $root/$tool && ! -L $bin/$tool && ! -e $bin/$tool ]]
    (( ++count ))
done < "$here/linux-x64.tsv"
if [[ -n ${2:-} ]]; then [[ $count == 1 ]]; else [[ $count == 30 ]]; fi

# 隔离本机 PATH，用 gh 替身核验只请求指定标签与单个文件。
export expected_file expected_tag source_dir="$packages"
IFS=$'\t' read -r tool version digest expected_tag < <(awk -F '\t' '$1 == "whichx"' "$here/linux-x64.tsv")
expected_file=whichx-$version-linux-x64.zip
cat > "$bin/gh" <<'EOF'
#!/usr/bin/env bash
set -eu
[[ $# == 9 && $1 == release && $2 == download && $3 == "$expected_tag" &&
   $4 == -R && $5 == github.com/arooky/xutils && $6 == -p && $7 == "$expected_file" && $8 == -D ]]
cp -- "$source_dir/$7" "$9/$7"
EOF
chmod +x "$bin/gh"
run whichx
target=$root/whichx
link=$bin/whichx
reject whichx --package-dir "$packages"
mkdir "$tmp/bad"
printf 'broken' > "$tmp/bad/$expected_file"
reject whichx --action update --package-dir "$tmp/bad"
[[ $(timeout 10 "$link" --version) == "whichx $version" ]]
run whichx --action update --package-dir "$packages"

printf '保留' > "$target/notes.txt"
reject whichx --action uninstall
reject whichx --action update --package-dir "$packages"
[[ $(< "$target/notes.txt") == 保留 ]]
rm -- "$target/notes.txt"
cp -- "$target/LICENSE" "$tmp/license"
printf '改动' >> "$target/LICENSE"
reject whichx --action uninstall
cp -- "$tmp/license" "$target/LICENSE"
ln -sfnT -- "$tmp/other" "$link"
reject whichx --action uninstall
[[ $(readlink -- "$link") == "$tmp/other" && -f $target/whichx ]]
ln -sfnT -- "$target/whichx" "$link"
run whichx --action uninstall

printf '已有' > "$link"
reject whichx --package-dir "$packages"
[[ $(< "$link") == 已有 ]]
chmod +x "$link"
reject whichx --package-dir "$packages" --bin-dir "$tmp/another"
rm -- "$link"
ln -s -- "$tmp/bad" "$tmp/symlink"
reject whichx --package-dir "$packages" --root "$tmp/symlink/subdir"
[[ ! -e $tmp/bad/subdir ]]
reject whichx --package-dir "$packages" --bin-dir relative
reject ../whichx --package-dir "$packages"
custom=(--root "$tmp/custom root" --bin-dir "$tmp/custom bin")
run whichx --package-dir "$packages" "${custom[@]}"
[[ $(timeout 10 "$tmp/custom bin/whichx" --version) == "whichx $version" ]]
run whichx --action uninstall "${custom[@]}"
[[ ! -L "$tmp/custom bin/whichx" && ! -e "$tmp/custom root/whichx" ]]
mkdir "$target"
reject whichx --package-dir "$packages"
[[ -d $target && ! -e $target/whichx ]]
printf '通过：%d 个 Linux 工具的安装、版本与卸载，以及 whichx 更新、下载参数与保护用例。\n' "$count"
