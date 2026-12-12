#!/usr/bin/env bash
# Linux x64 单工具安装器。与同一发行版的 linux-x64.tsv 放在一起。
set -euo pipefail
umask 077
export LC_ALL=C
unset GLOBIGNORE UNZIP UNZIPOPT ZIPINFO ZIPINFOOPT

usage() {
    cat <<'EOF'
用法：bash install.sh 工具名 [--action install|update|uninstall]
      [--package-dir 本地ZIP目录] [--root 安装根目录] [--bin-dir 命令目录]
目录均用绝对路径。默认从 GitHub Release 下载，使用已登录的 gh。
默认安装到 ~/.local/share/xutils，在 ~/.local/bin 创建命令链接。
示例：
  bash "$HOME/Downloads/install.sh" whichx
  bash "$HOME/Downloads/install.sh" whichx --action update --package-dir "$HOME/Downloads"
  bash "$HOME/Downloads/install.sh" whichx --action uninstall
EOF
}
fail() { printf '错误：%s\n' "$1" >&2; exit "${2:-1}"; }
case ${1:-} in
    -h|--help) usage; exit 0 ;;
    '') usage >&2; exit 2 ;;
esac
tool=$1
shift
[[ $tool =~ ^[a-z][a-z0-9]*$ ]] || fail '工具名无效' 2
action=install
root=$HOME/.local/share/xutils
bin=$HOME/.local/bin
packages=
while (( $# )); do
    [[ $# -ge 2 && -n $2 ]] || fail "缺少参数值：$1" 2
    case $1 in
        --action) action=$2 ;;
        --package-dir) packages=$2 ;;
        --root) root=$2 ;;
        --bin-dir) bin=$2 ;;
        *) fail "未知参数：$1" 2 ;;
    esac
    shift 2
done
case $action in install|update|uninstall) ;; *) fail "未知操作：$action" 2 ;; esac
[[ $(uname -sm) == "Linux x86_64" ]] || fail '仅支持 Linux x64'

here=$(cd -P -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
index=$here/linux-x64.tsv
[[ -f $index && ! -L $index ]] || fail "缺少可信清单：$index" 4
row=$(awk -F '\t' -v name="$tool" '$1 == name { if (NF != 4 || found++) exit 1; print }' "$index") ||
    fail '清单条目重复或格式错误' 3
IFS=$'\t' read -r name version sha tag <<< "$row"
[[ $name == "$tool" ]] || fail "清单中没有工具：$tool" 2
[[ $version =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ && $sha =~ ^[0-9a-f]{64}$ &&
   ( $tag =~ ^linux-x64-[0-9]{8}(\.[0-9]+)?$ || $tag == "$tool-v$version" ) ]] || fail '清单条目无效' 3

check_dir() {
    local path=$1
    [[ $path == /* && $path != / && $path != *$'\n'* && $(realpath -ms -- "$path") == "$path" ]] ||
        fail "请指定规范的绝对目录：$path" 2
    while [[ -n $path ]]; do
        [[ ! -L $path ]] || fail "目录含符号链接：$path"
        path=${path%/*}
    done
}
root=${root%/}
bin=${bin%/}
check_dir "$root"
check_dir "$bin"
if [[ -n $packages ]]; then check_dir "${packages%/}"; fi
target=$root/$tool
exe=$target/$tool
link=$bin/$tool
[[ $bin != "$root" && $bin != "$target" && $bin != "$target/"* && $root != "$link/"* && $root != "$link" ]] ||
    fail '安装目录与命令路径冲突' 2

# 记录安装位置、文件名、权限与内容。拒绝额外目录和特殊文件，检查硬链接计数。
fingerprint() (
    cd -- "$1" || exit 1
    [[ -d licenses && ! -L licenses && -x $tool && -f manifest.json ]] || exit 1
    shopt -s dotglob nullglob
    files=()
    for file in * licenses/*; do
        [[ $file != licenses && $file != .xutils-sha256 ]] || continue
        [[ -f $file && ! -L $file ]] || exit 1
        files+=("$file")
    done
    {
        printf '%s\0' "$exe" "$link"
        stat -c '%a %h' -- "${files[@]}" || exit 1
        sha256sum -- "${files[@]}"
    } | sha256sum
)

if [[ $action == install ]]; then mkdir -p -- "$root" "$bin"; fi
[[ -d $root && -d $bin ]] || fail "找不到安装：$target" 4
exec 9<"$root"
flock -n 9 || fail "安装目录正忙：$root"
if [[ $action == install ]]; then
    [[ ! -e $target && ! -L $target ]] || fail "目录已存在：$target；已有安装请用 --action update"
    [[ ! -e $link && ! -L $link ]] || fail "命令已存在：$link"
else
    marker=$target/.xutils-sha256
    [[ -d $target && ! -L $target && -f $marker && ! -L $marker &&
       -L $link && $(readlink -- "$link") == "$exe" ]] || fail '安装目录或命令链接不匹配，保留原状'
    current=$(fingerprint "$target") || fail '安装目录含未知内容，保留原状'
    [[ $current == "$(< "$marker")" ]] || fail '安装文件已变化，保留原状'
fi
if [[ $action != uninstall ]]; then
    command_path=$(command -v "$tool" || :)
    [[ -z $command_path || $command_path == "$link" ]] || fail "同名命令已在 PATH：$command_path"
fi

work=$(mktemp -d -- "$root/.install-$tool.XXXXXXXX")
cleanup() {
    if [[ -d $work/old ]]; then
        if [[ -e $target || -L $target ]] || ! mv -T -- "$work/old" "$target"; then
            printf '请保留并恢复 %s/old\n' "$work" >&2
            return 1
        fi
    fi
    rm -rf -- "$work"
}
trap cleanup EXIT
if [[ $action == uninstall ]]; then
    mv -T -- "$target" "$work/old"
    unlink -- "$link"
    mv -T -- "$work/old" "$work/removed"
    printf '已卸载 %s\n' "$tool"
    exit 0
fi

file=$tool-$version-linux-x64.zip
archive=$work/$file
if [[ -n $packages ]]; then
    [[ -f $packages/$file && ! -L $packages/$file ]] || fail "找不到普通文件：$packages/$file" 4
    cp -- "$packages/$file" "$archive"
else
    command -v gh >/dev/null || fail '请安装并登录 gh，或指定 --package-dir'
    gh release download "$tag" -R github.com/arooky/xutils -p "$file" -D "$work"
fi
[[ $(sha256sum < "$archive") == "$sha  -" ]] || fail "SHA256 校验失败：$file" 3
new=$work/new
(
    cd -- "$work"
    # 发行包只含根目录与 licenses 下的普通文件。
    unzip -Z -1 "$file" | awk '!/^(licenses\/)?[A-Za-z0-9][A-Za-z0-9_.+-]*$/ {exit 1}' ||
        fail '包内路径无效' 3
    unzip -Z -s "$file" | awk '/^l/ {exit 1}' || fail '包内禁止符号链接' 3
    unzip -qq "$file" -d new
)
[[ -f $new/$tool && ! -L $new/$tool && ! -e $new/.xutils-sha256 && ! -L $new/.xutils-sha256 ]] ||
    fail '包内程序或安装标记异常' 3
# ELF64、小端、EM_X86_64，再实跑工具核对身份和版本。
[[ $(od -An -tx1 -N6 "$new/$tool") == ' 7f 45 4c 46 02 01' &&
   $(od -An -tx1 -j18 -N2 "$new/$tool") == ' 3e 00' ]] || fail '包内程序不适用于 Linux x64' 3
fingerprint "$new" > "$new/.xutils-sha256" || fail '包内文件不符合安装要求' 3
actual=$(timeout 10 "$new/$tool" --version) || fail '无法运行包内程序' 3
[[ $actual == "$tool $version" ]] || fail "版本不匹配：$actual" 3

if [[ $action == update ]]; then
    checked=$(fingerprint "$target") || fail '更新期间安装目录发生变化'
    [[ $checked == "$current" && -L $link && $(readlink -- "$link") == "$exe" ]] ||
        fail '更新期间安装或命令链接发生变化'
    mv -T -- "$target" "$work/old"
    mv -T -- "$new" "$target"
    mv -T -- "$work/old" "$work/removed"
else
    mv -T -- "$new" "$target"
    if ! ln -sT -- "$exe" "$link"; then
        mv -T -- "$target" "$new"
        fail "无法创建命令链接：$link"
    fi
fi
printf '%s %s  %s\n' "$tool" "$version" "$link"
if [[ :$PATH: != *":$bin:"* ]]; then printf '提示：%s 尚未加入 PATH，可直接使用完整路径。\n' "$bin" >&2; fi
