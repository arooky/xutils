#!/usr/bin/env bash
# 用法：apt-lifecycle.sh 已核验的Linux目录 [site] [--previous-payload 旧Linux目录]
# 传入本地审核件的 site 时须同时设置已核准的 XUTILS_APT_FINGERPRINT。
# --previous-payload 需要已核验的旧包，recentx 和 waitx 均须早于待测版本。
set -euo pipefail
[[ $# -ge 1 && -f "$1/versions.json" ]] || { echo "需要已核验的 Linux 便携目录" >&2; exit 2; }

# 包括生成临时密钥在内的全部操作均置于断网用户命名空间。拒绝真实 root。
if [[ $(id -u) != 0 ]]; then
    exec timeout 220 unshare -Urn env -i PATH=/usr/sbin:/usr/bin:/sbin:/bin \
        XUTILS_PARENT_NET="$(readlink /proc/self/ns/net)" XUTILS_APT_FINGERPRINT="${XUTILS_APT_FINGERPRINT:-}" \
        XUTILS_SUITE_VERSION="${XUTILS_SUITE_VERSION:-}" bash "$0" "$@"
fi
read -r inside outside size < /proc/self/uid_map
[[ $inside == 0 && $outside != 0 && $size == 1 && -n ${XUTILS_PARENT_NET:-} &&
   $XUTILS_PARENT_NET != "$(readlink /proc/self/ns/net)" ]] || { echo "请以普通用户运行，须能创建断网命名空间" >&2; exit 2; }
scripts=$(cd "$(dirname "$0")/.." && pwd)
payload=$(realpath "$1")
site=""
previous=""
shift
if [[ $# -gt 0 && $1 != --previous-payload ]]; then site=$(realpath "$1"); shift; fi
if [[ $# -gt 0 ]]; then
    [[ $# == 2 && $1 == --previous-payload && -f "$2/versions.json" ]] || { echo "需要 --previous-payload 旧Linux目录" >&2; exit 2; }
    previous=$(realpath "$2")
fi
work=$(mktemp -d /tmp/xutils-apt.XXXXXXXX)
export HOME="$work" GNUPGHOME="$work/gnupg" TMPDIR="$work" LC_ALL=C.UTF-8
mkdir -m 700 "$GNUPGHOME"
cleanup() {
    gpgconf --homedir "$GNUPGHOME" --kill all || :
    [[ "$work" =~ ^/tmp/xutils-apt\.[A-Za-z0-9]{8}$ && $(realpath "$work") == "$work" ]] && rm -rf -- "$work"
}
trap cleanup EXIT
trap 'echo "APT 验收失败，行号 $LINENO" >&2' ERR
cd "$work"
repo=$work/stage/site/apt
if [[ -n $site ]]; then
    # 只篡改私有副本，不改传入的站点。
    [[ -d "$site/apt" && ! -L "$site/apt" && -z $(find "$site/apt" -type l -print -quit) ]]
    mkdir -p "$work/stage/site"
    cp -R "$site/apt" "$repo"
    [[ $XUTILS_APT_FINGERPRINT =~ ^[A-F0-9]{40}$ ]] || { echo "缺少已核准的公钥指纹" >&2; exit 2; }
else
    gpg --no-options --batch --pinentry-mode loopback --passphrase '' \
        --quick-gen-key 'xutils private test only <apt@example.invalid>' ed25519 sign 1d
    XUTILS_APT_FINGERPRINT=$(gpg --batch --with-colons --list-secret-keys | awk -F: '/^fpr:/ {print $10; exit}')
    export XUTILS_APT_FINGERPRINT
fi

python3 -I -B - "$scripts" "$payload" "$site" "$repo" "$previous" <<'PY'
from pathlib import Path
import json, os, re, sys, tarfile, tomllib
sys.path.insert(0, sys.argv[1])
from channels import linux

scripts, payload, site, repo, previous = map(Path, sys.argv[1:])
catalog = tomllib.loads((scripts.parent / 'distribution.toml').read_text('utf-8'))
owner, name = catalog['repo'].split('/')
date = os.environ['XUTILS_SUITE_VERSION']
if not date:
    date = json.loads((site.parent / 'review.json').read_bytes())['version'] if sys.argv[3] else '2026.12.19'
config = dict(suite_version=date, publisher=owner, site_url=f'https://{owner}.github.io/{name}',
              descriptions={t: d for group in catalog['tools'].values() for t, d in group.items()})
if not sys.argv[3]:
    linux.generate(payload, Path('stage'), config)
    site = repo.parent
rows = linux.validate(payload, config)
versions = {row['tool']: row['version'] for row in rows}
linux.verify_repository(repo, os.environ['XUTILS_APT_FINGERPRINT'], versions, date)
assert (repo / 'xutils.sources').read_bytes() == linux.apt_source(config).encode()
Path('suite-version').write_text(date + '-1')
Path('recentx-version').write_text(versions['recentx'] + '-1')
for row in rows:
    tool = row['tool']
    binary, docs = linux.files_for(payload, row)
    needed = json.loads(docs[f'materials/{tool}/dependencies.json'])['needed']
    dynamic = linux.run('readelf', '-dW', payload / row['executable']).decode()
    assert sorted(re.findall(r'\(NEEDED\)\s+Shared library: \[(.*?)\]', dynamic)) == sorted(needed), tool
    if (site.parent / 'assets').is_dir():
        path = site.parent / 'assets' / f"{tool}-{row['version']}-linux-x64.tar.gz"
    else:
        path = site / 'downloads' / tool / row['version'] / 'linux-x64.tar.gz'
    with tarfile.open(path) as tar:
        expected = {row['executable']: binary, **docs}
        assert tar.getnames() == list(expected)
        for entry in tar:
            assert entry.isfile() and entry.mode == (0o755 if entry.name == row['executable'] else 0o644)
            assert tar.extractfile(entry).read() == expected[entry.name]

# 优先使用已核验的旧版程序和许可。没有原件时只验证本地合成包的升级事务。
old_rows = {r['tool']: r for r in linux.validate(previous, config)} if sys.argv[5] else {}
old_versions = {}
for tool in ('recentx', 'waitx'):
    if old_rows:
        old = old_rows[tool]
        binary, docs = linux.files_for(previous, old)
        version = old['version']
    else:
        binary = f'#!/bin/sh\necho {tool} 0.0.0\n'.encode()
        docs = {'LICENSE': b'fixture', f'materials/{tool}/dependencies.json': b'{"needed":[]}'}
        version = '0.0.0'
    linux.run('dpkg', '--compare-versions', version, 'lt', versions[tool])
    old_versions[tool] = version
    Path('old-' + tool).write_text(version)
    linux.deb(Path.cwd(), config, 'xutils-' + tool, version + '-1', docs, executable=binary)
# 旧元包模拟依赖较低版本的套装，单品 recentx 在安装套装前独立升级。
linux.deb(Path.cwd(), config, 'xutils-all', '2000.1.1-1', {'LICENSE': b'fixture'},
          depends=linux.suite_dependencies(versions | old_versions))
print('旧版来源：' + ('已核验原件' if old_rows else '合成测试包'), old_versions)
PY

# 只复制系统已安装依赖状态。APT 配置、索引、锁、日志及 dpkg 根目录均在临时目录内。
root=$work/root
mkdir -p "$root/var/lib/dpkg/updates" "$root/var/lib/dpkg/info" etc/{apt.conf.d,sources.list.d,preferences.d} \
         state/lists/partial cache/archives/partial log
# 空根模拟宿主提供的四个直接依赖，保留实际版本与安装状态，避免继承其他软件的事务和维护脚本。
dpkg-query -W -f='Package: ${Package}\nStatus: ${Status}\nVersion: ${Version}\nArchitecture: ${Architecture}\nMulti-Arch: ${Multi-Arch}\nMaintainer: ${Maintainer}\nDescription: ${binary:Summary}\n\n' \
    libc6:amd64 libstdc++6:amd64 libgcc-s1:amd64 git > "$root/var/lib/dpkg/status"
[[ $(grep -c '^Status: install ok installed$' "$root/var/lib/dpkg/status") == 4 ]]
cp /var/lib/dpkg/info/{libc6:amd64,libstdc++6:amd64,libgcc-s1:amd64,git}.list "$root/var/lib/dpkg/info/"
sed -e "s|^URIs: .*|URIs: file:$repo|" -e "s|^Signed-By: .*|Signed-By: $repo/xutils.gpg|" \
    "$repo/xutils.sources" > etc/sources.list.d/xutils.sources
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
suite_version() {
    dpkg-query --admindir="$root/var/lib/dpkg" -W -f='${Version}' xutils-all
}
apt_test update
old_recentx=$(cat old-recentx)
old_waitx=$(cat old-waitx)
apt_test install "./xutils-recentx_${old_recentx}-1_amd64.deb"
[[ $("$root/usr/bin/recentx" --version) == "recentx $old_recentx" ]]
apt_test install --only-upgrade xutils-recentx
cmp "$payload/bin/recentx" "$root/usr/bin/recentx"
[[ $(find "$root/usr/bin" -type f | wc -l) == 1 ]]

# 套装升级应带动依赖的单品，由 APT 解析依赖并决定保留项。
apt_test install "./xutils-waitx_${old_waitx}-1_amd64.deb" ./xutils-all_2000.1.1-1_all.deb
apt-mark auto xutils-waitx
[[ $(suite_version) == '2000.1.1-1' && $("$root/usr/bin/waitx" --version) == "waitx $old_waitx" ]]
apt_test install --only-upgrade xutils-all
[[ $(suite_version) == "$(cat suite-version)" ]]
cmp "$payload/bin/waitx" "$root/usr/bin/waitx"
apt_test install xutils-all
python3 -I -B - "$payload" "$root" <<'PY'
import json, subprocess, sys
from pathlib import Path

payload, root = map(Path, sys.argv[1:])
for row in json.loads((payload / 'versions.json').read_bytes())['tools']:
    tool = row['tool']
    binary = root / 'usr' / row['executable']
    assert binary.read_bytes() == (payload / row['executable']).read_bytes()
    doc = root / 'usr/share/doc' / ('xutils-' + tool)
    assert (doc / 'copyright').read_bytes() == (payload / 'LICENSE').read_bytes()
    for path in (payload / 'materials' / tool).rglob('*'):
        if path.is_file():
            assert path.read_bytes() == (doc / path.relative_to(payload)).read_bytes()
    assert subprocess.check_output([binary, '--version'], timeout=10).decode().strip() == tool + ' ' + row['version']
    assert subprocess.check_output([binary, '--help'], timeout=10).strip()
PY
apt-mark manual xutils-whichx
apt_test purge --auto-remove xutils-all
[[ $(find "$root/usr/bin" -type f | wc -l) == 2 ]]
cmp "$payload/bin/recentx" "$root/usr/bin/recentx"
cmp "$payload/bin/whichx" "$root/usr/bin/whichx"
apt_test purge xutils-recentx xutils-whichx
[[ ! -d "$root/usr/bin" || -z $(ls -A "$root/usr/bin") ]]
[[ ! -d "$root/usr/share/doc" || -z $(ls -A "$root/usr/share/doc") ]]

# 同样长度的 deb 被替换、签名正文被改写时，APT 均应拒绝。
printf X | dd of="$repo/pool/main/x/xutils-recentx_$(cat recentx-version)_amd64.deb" conv=notrunc status=none
if apt_test install xutils-recentx >log/package-error 2>&1; then exit 1; fi
grep -qi 'Hash Sum mismatch' log/package-error || { cat log/package-error; exit 1; }
[[ ! -e "$root/usr/bin/recentx" ]]
sed -i 's/^Label: xutils$/Label: forged-index/' "$repo/dists/stable/InRelease"
if apt_test update >log/signature-error 2>&1; then exit 1; fi
grep -Eiq 'signature|BADSIG' log/signature-error || { cat log/signature-error; exit 1; }
echo '已通过 30 份 tar.gz、ELF 依赖、31 个 deb、两份签名、单品及套件升级、保留指定命令、卸载和篡改拒绝。'
