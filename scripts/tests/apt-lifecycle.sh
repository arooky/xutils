#!/usr/bin/env bash
# 仅使用临时密钥、离线源和用户命名空间。参数为已核验的 Linux 便携解压目录，可再指定同一批次已审核的本地 site。
set -euo pipefail
[[ ( $# == 1 || $# == 2 ) && -f "$1/versions.json" ]] || { echo "需要已核验的 Linux 便携解压目录" >&2; exit 2; }
[[ $(id -u) != 0 ]] || { echo "请以普通用户运行" >&2; exit 2; }
scripts=$(cd "$(dirname "$0")/.." && pwd)
payload=$(realpath "$1")
site=""
if [[ $# == 2 ]]; then site=$(realpath "$2"); fi
work=$(mktemp -d /tmp/xutils-apt.XXXXXXXX)
export GNUPGHOME="$work/gnupg"
mkdir -m 700 "$GNUPGHOME"
cleanup() {
    gpgconf --homedir "$GNUPGHOME" --kill all || :
    rm -rf -- "$work"
}
trap cleanup EXIT
export LC_ALL=C.UTF-8
cd "$work"
repo=$work/stage/site/apt
if [[ -n $site ]]; then
    # 固定独立核对过的主密钥指纹。仅篡改临时副本，不触碰真实站点。
    [[ -d "$site/apt" && ! -L "$site/apt" && -z $(find "$site/apt" -type l -print -quit) ]]
    mkdir -p "$work/stage/site"
    cp -R "$site/apt" "$repo"
    actual=$(gpg --batch --with-colons --show-keys "$repo/xutils.gpg" |
        awk -F: '/^pub:/ {primary=1} /^fpr:/ && primary {print $10; primary=0}')
    [[ $actual =~ ^[0-9A-F]{40}$ && $actual == "${XUTILS_APT_FINGERPRINT^^}" ]]
    gpgv --keyring "$repo/xutils.gpg" "$repo/dists/stable/InRelease"
    gpgv --keyring "$repo/xutils.gpg" "$repo/dists/stable/Release.gpg" "$repo/dists/stable/Release"
else
    gpg --no-options --batch --passphrase '' --quick-gen-key 'xutils 本地预演 <apt@example.invalid>' ed25519 sign 1d
    XUTILS_APT_FINGERPRINT=$(gpg --batch --with-colons --list-secret-keys | awk -F: '/^fpr:/ {print $10; exit}')
    export XUTILS_APT_FINGERPRINT
fi
echo '{"suite_version":"2026.12.13","publisher":"arooky","site_url":"https://example.invalid/xutils"}' > config.json
if [[ -z $site ]]; then
    python3 -B "$scripts/channels/linux.py" --payload "$payload" --out stage --config config.json
    site=$work/stage/site
fi
# 旧版本只作升级夹具，不伪造历史产品。当前版本来自实际签名仓库。
python3 -B - "$scripts" "$payload" "$site" <<'PY'
from pathlib import Path
import json, sys, tarfile
sys.path.insert(0, sys.argv[1])
from channels import linux

payload = Path(sys.argv[2])
config = json.loads(Path('config.json').read_bytes())
for row in linux.validate(payload, config):
    tool = row['tool']
    binary, docs = linux.files_for(payload, row)
    path = Path(sys.argv[3]) / 'downloads' / tool / row['version'] / 'linux-x64.tar.gz'
    with tarfile.open(path) as tar:
        expected = {row['executable']: binary, **docs}
        assert tar.getnames() == list(expected)
        for entry in tar:
            assert entry.isfile() and entry.mode == (0o755 if entry.name == row['executable'] else 0o644)
            assert tar.extractfile(entry).read() == expected[entry.name]
    if tool == 'dnsx':
        linux.deb(Path.cwd(), config, 'xutils-dnsx', '0.0.0-1', docs, executable=b'#!/bin/sh\necho dnsx 0.0.0\n')
PY

# 只复制系统已安装依赖状态。APT 配置、索引、锁、日志及 dpkg 根目录均在临时目录内。
root=$work/root
mkdir -p "$root/var/lib/dpkg/updates" "$root/var/lib/dpkg/info" etc/{apt.conf.d,sources.list.d,preferences.d} \
         state/lists/partial cache/archives/partial log
# 空根模拟宿主提供的四个直接依赖，保留实际版本与安装状态，避免继承其他软件的事务和维护脚本。
dpkg-query -W -f='Package: ${Package}\nStatus: ${Status}\nVersion: ${Version}\nArchitecture: ${Architecture}\nMaintainer: ${Maintainer}\nDescription: ${binary:Summary}\n\n' \
    libc6:amd64 libstdc++6:amd64 libgcc-s1:amd64 git > "$root/var/lib/dpkg/status"
[[ $(grep -c '^Status: install ok installed$' "$root/var/lib/dpkg/status") == 4 ]]
sed -e "s|^URIs: .*|URIs: file:$repo|" -e "s|^Signed-By: .*|Signed-By: $repo/xutils.gpg|" \
    "$repo/xutils.sources" > etc/sources.list.d/xutils.sources
export APT_CONFIG="$work/apt.conf"
cat > "$APT_CONFIG" <<CONF
Dir::Etc "$work/etc";
Dir::State "$work/state";
Dir::State::status "$root/var/lib/dpkg/status";
Dir::Cache "$work/cache";
Dir::Log "$work/log";
APT::Sandbox::User "root";
Acquire::Languages "none";
DPkg::Options { "--root=$root"; "--log=$work/log/dpkg.log"; };
CONF

# 不使用 sudo，断开网络。未获准创建私有命名空间时直接失败。
timeout 120 unshare -Urn bash -eu -o pipefail -s -- "$root" "$repo" "$payload" <<'NS'
root=$1 repo=$2 payload=$3
apt_test() {
    apt-get -y -q -o APT::Update::Error-Mode=any "$@"
}
apt_test update
apt_test install ./xutils-dnsx_0.0.0-1_amd64.deb
[[ $("$root/usr/bin/dnsx" --version) == 'dnsx 0.0.0' ]]
apt_test install --only-upgrade xutils-dnsx
cmp "$payload/bin/dnsx" "$root/usr/bin/dnsx"
[[ $(find "$root/usr/bin" -type f | wc -l) == 1 ]]
apt_test install xutils-all
python3 - "$payload" "$root" <<'PY'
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
apt_test purge --auto-remove xutils-all
[[ -f "$root/usr/bin/dnsx" && ! -e "$root/usr/bin/diffline" ]]
apt_test purge xutils-dnsx
[[ ! -d "$root/usr/bin" || -z $(ls -A "$root/usr/bin") ]]
[[ ! -d "$root/usr/share/doc" || -z $(ls -A "$root/usr/share/doc") ]]
# 已签名索引中的包被替换，APT 必须因摘要不符而拒绝。
printf X | dd of="$(echo "$repo"/pool/main/x/xutils-dnsx_*.deb)" conv=notrunc status=none
if apt_test install xutils-dnsx >log/package-error 2>&1; then exit 1; fi
grep -qi 'Hash Sum mismatch' log/package-error || { cat log/package-error; exit 1; }
[[ ! -e "$root/usr/bin/dnsx" ]]
sed -i 's/^Label: xutils$/Label: forged/' "$repo/dists/stable/InRelease"
if apt_test update >log/signature-error 2>&1; then exit 1; fi
grep -Eiq 'signature|BADSIG' log/signature-error || { cat log/signature-error; exit 1; }
echo '通过 30 个 tar.gz、31 个 deb、签名源、单品升级、套件安装和卸载、包及索引篡改拒绝。'
NS
