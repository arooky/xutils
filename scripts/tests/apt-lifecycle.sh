#!/usr/bin/env bash
# 用法：apt-lifecycle.sh APT目录 对应的Linux便携目录 [--previous 上次已发布的APT目录]
set -euo pipefail
[[ ( $# == 2 || ( $# == 4 && $3 == --previous ) ) && -f $2/versions.json ]] || {
    echo "需要本次 APT 目录和已核验的 Linux 便携目录，可加 --previous 上次目录" >&2; exit 2; }

# 只测试已核验的本地软件源。拒绝真实 root，安装及运行均在断网命名空间。
if [[ $(id -u) != 0 ]]; then
    exec timeout 220 unshare -Urn env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin \
        XUTILS_PARENT_NET="$(readlink /proc/self/ns/net)" bash "$0" "$@"
fi
read -r inside outside size < /proc/self/uid_map
[[ $inside == 0 && $outside != 0 && $size == 1 && -n ${XUTILS_PARENT_NET:-} &&
   $XUTILS_PARENT_NET != "$(readlink /proc/self/ns/net)" ]] || { echo "请以普通用户运行，须能创建断网命名空间" >&2; exit 2; }
repo_source=$(realpath "$1")
payload=$(realpath "$2")
scripts=$(realpath "$(dirname "$0")/..")
previous=""
if [[ $# == 4 ]]; then previous=$(realpath "$4"); fi
work=$(mktemp -d /tmp/xutils-apt.XXXXXXXX)
export HOME="$work" TMPDIR="$work" LC_ALL=C.UTF-8
cleanup() {
    [[ "$work" =~ ^/tmp/xutils-apt\.[A-Za-z0-9]{8}$ && $(realpath "$work") == "$work" ]] && rm -rf -- "$work"
}
trap cleanup EXIT
trap 'echo "APT 验收失败，行号 $LINENO" >&2' ERR
cd "$work"

# 篡改测试只能操作临时副本。
repo=$work/apt
[[ -z $(find "$repo_source" -type l -print -quit) ]]
cp -R "$repo_source" "$repo"
# 只复制系统已安装依赖状态。APT 配置、索引、锁、日志及 dpkg 根目录均在临时目录内。
root=$work/root
mkdir -p "$root/var/lib/dpkg/updates" "$root/var/lib/dpkg/info" etc/{apt.conf.d,sources.list.d,preferences.d} \
         state/lists/partial cache/archives/partial log
# 只导入新旧索引实际需要的系统包，不继承宿主事务、其他安装或维护脚本。
packages=dists/stable/main/binary-amd64/Packages
index=$repo/$packages
indices=("$index")
if [[ -n $previous ]]; then indices+=("$previous/$packages"); fi
awk -F ', ' '/^Depends: / {
    sub(/^Depends: /, "")
    for (i=1; i<=NF; ++i) {
        split($i, dep, " ")
        if (dep[1] !~ /^xutils-/) print dep[1]
    }
}' "${indices[@]}" | sort -u > dependencies
status=$root/var/lib/dpkg/status
: > "$status"
while read -r dep; do
    pkg=$(dpkg-query -W -f='${binary:Package}' -- "$dep")
    [[ $(dpkg-query -W -f='${Status}' -- "$pkg") == 'install ok installed' ]]
    dpkg-query -W -f='Package: ${Package}\nStatus: ${Status}\nVersion: ${Version}\nArchitecture: ${Architecture}\nMulti-Arch: ${Multi-Arch}\nMaintainer: ${Maintainer}\nDescription: ${binary:Summary}\n\n' -- "$pkg" >> "$status"
    cp "/var/lib/dpkg/info/$pkg.list" "$root/var/lib/dpkg/info/"
done < dependencies
export APT_CONFIG="$work/apt.conf"
cat > "$APT_CONFIG" <<CONF
Dir::Etc "$work/etc";
Dir::State "$work/state";
Dir::State::status "$root/var/lib/dpkg/status";
Dir::Cache "$work/cache";
Dir::Log "$work/log";
// 断网用户命名空间只映射 root，保留 stdout 和 dpkg 日志，不生成须 chown 给 adm 的副本。
Dir::Log::Terminal "";
APT::Sandbox::User "root";
Acquire::Languages "none";
DPkg::Options { "--root=$root"; "--log=$work/log/dpkg.log"; };
CONF

apt_test() {
    apt-get -y -q -o APT::Update::Error-Mode=any "$@"
}

use_repo() {
    # 先核对正式配置，只把地址改为本地路径。原公钥由 APT 实际验证签名。
    python3 -I -B - "$1" "$scripts/../distribution.toml" > etc/sources.list.d/xutils.sources <<'PY'
from pathlib import Path
import sys, tomllib

repo, config = map(Path, sys.argv[1:])
owner, project = tomllib.loads(config.read_text('utf-8'))['repo'].split('/')
uri = f'https://{owner}.github.io/{project}/apt'
source = (repo / 'xutils.sources').read_text('utf-8')
header, _, key = source.partition('Signed-By:\n')
assert header == f'Types: deb\nURIs: {uri}\nSuites: stable\nComponents: main\nArchitectures: amd64\n', 'APT 软件源配置错误'
assert key.startswith(' -----BEGIN PGP PUBLIC KEY BLOCK-----\n') and key.endswith(' -----END PGP PUBLIC KEY BLOCK-----\n')
assert all(line.startswith(' ') for line in key.splitlines()), '内嵌公钥外存在额外配置'
sys.stdout.write(source.replace(uri, repo.as_uri(), 1))
PY
    apt_test update
}
verify_installed() {
    python3 -I -B - "$1" "$packages" "$root" "$payload" "$previous" "${2:-}" "$scripts" <<'PY'
from email.parser import Parser
import hashlib, json, subprocess, sys
from pathlib import Path
sys.path.insert(0, sys.argv[7])
from channels import linux

repo, packages, root, payload = map(Path, sys.argv[1:5])
previous = Path(sys.argv[5]) if sys.argv[5] else None
only = sys.argv[6]

def index(folder):
    rows = (folder / packages).read_text('utf-8').strip().split('\n\n')
    entries = {row['Package']: row for row in map(Parser().parsestr, rows)}
    assert len(entries) == len(rows), 'APT 索引包名重复'
    return entries

entries = index(repo)
old = index(previous) if previous and repo != previous else {}
expected = {'xutils-' + row['tool']: row for row in json.loads((payload / 'versions.json').read_bytes())['tools']}
if repo != previous:
    assert set(entries) == {*expected, 'xutils-all'}, 'APT 索引与本次套件的工具集合不符'
for name, entry in entries.items():
    version = entry['Version']
    if only and only != name:
        continue
    installed = subprocess.check_output(['dpkg-query', '--admindir=' + str(root / 'var/lib/dpkg'),
                                         '-W', '-f=${Version}', name], text=True)
    assert installed == version, (name, version, installed)
    doc = root / 'usr/share/doc' / name
    reused = name in old and old[name]['Version'] == version
    if reused:
        assert (repo / entry['Filename']).read_bytes() == (previous / old[name]['Filename']).read_bytes(), name
    fresh = repo != previous and not reused
    license_data = (doc / 'copyright').read_bytes()
    assert license_data and (not fresh or license_data == (payload / 'LICENSE').read_bytes()), name
    if name == 'xutils-all':
        continue
    tool = name.removeprefix('xutils-')
    row, = json.loads((doc / 'versions.json').read_bytes())['tools']
    assert row['tool'] == tool and row['version'] + '-1' == version
    binary = root / 'usr/bin' / tool
    assert hashlib.sha256(binary.read_bytes()).hexdigest() == row['sha256'], name
    if repo != previous:
        assert row['version'] == expected[name]['version'], name
    if fresh:
        assert row == expected[name] and binary.read_bytes() == (payload / row['path']).read_bytes(), name
        assert (doc / 'README.zh-CN.md').read_bytes() == linux.readme(tool, row['version']), name
        source = payload / 'materials' / tool
        installed_materials = {p.relative_to(doc) for p in (doc / 'materials').rglob('*') if p.is_file()}
        assert installed_materials == {p.relative_to(payload) for p in source.rglob('*') if p.is_file()}, name
        for path in installed_materials:
            assert (doc / path).read_bytes() == (payload / path).read_bytes(), path
    assert subprocess.check_output([binary, '--version'], timeout=10).decode().strip() == tool + ' ' + row['version']
    assert subprocess.check_output([binary, '--help'], timeout=10).strip()
PY
}

single=$(awk '/^Package: xutils-/ && $2 != "xutils-all" {print $2; exit}' "$index")
tool=${single#xutils-}
[[ -n $tool ]]
use_repo "$repo"
apt_test install "$single"
[[ -x $root/usr/bin/$tool && $(find "$root/usr/bin" -type f | wc -l) == 1 ]]
apt_test purge "$single"

if [[ -n $previous ]]; then
    use_repo "$previous"
    apt_test install xutils-all
    verify_installed "$previous"
    use_repo "$repo"
    # 单品升级选实际发生变化的交集，新增项随元包安装，撤下项不应被卸载。
    changed=$(awk '/^Package: / {pkg=$2}
        /^Version: / && pkg!="xutils-all" {
            if (NR==FNR) old[pkg]=$2
            else if (pkg in old && old[pkg]!=$2) {print pkg; exit}
        }' "$previous/$packages" "$index")
    if [[ -n $changed ]]; then
        apt_test install --only-upgrade --no-remove "$changed"
        verify_installed "$repo" "$changed"
    fi
    apt_test install --only-upgrade --no-remove xutils-all
else
    apt_test install xutils-all
fi
verify_installed "$repo"
apt-mark manual "$single"
apt_test purge --auto-remove xutils-all
[[ -x $root/usr/bin/$tool && $(find "$root/usr/bin" -type f | wc -l) == 1 ]]
apt_test purge "$single"
[[ ! -d "$root/usr/bin" || -z $(ls -A "$root/usr/bin") ]]
[[ ! -d "$root/usr/share/doc" || -z $(ls -A "$root/usr/share/doc") ]]

# 同样长度的 deb 被替换、签名正文被改写时，APT 均应拒绝。
version=$(awk -v pkg="$single" '$1=="Package:" {match_pkg=($2==pkg)} match_pkg && $1=="Version:" {print $2; exit}' "$index")
printf X | dd of="$repo/pool/main/x/${single}_${version}_amd64.deb" conv=notrunc status=none
if apt_test install "$single" >log/package-error 2>&1; then exit 1; fi
grep -qi 'Hash Sum mismatch' log/package-error || { cat log/package-error; exit 1; }
[[ ! -e "$root/usr/bin/$tool" ]]
sed -i 's/^Label: xutils$/Label: forged-index/' "$repo/dists/stable/InRelease"
if apt_test update >log/signature-error 2>&1; then exit 1; fi
grep -Eiq 'signature|BADSIG' log/signature-error || { cat log/signature-error; exit 1; }
echo '已通过 APT 签名、单品及套件安装、程序实跑、保留手动安装、卸载和篡改拒绝检查。'
if [[ -n $previous ]]; then echo '已从上一版软件源安装并切换到本次版本。'; fi
