"""用外部固定的 SHA256SUMS 摘要核验发行下载件，仅探测本机平台。"""
import argparse
import importlib.util
import io
import json
from pathlib import Path
import re
import stat
import tempfile
import zipfile

spec = importlib.util.spec_from_file_location('ci', Path(__file__).with_name('ci.py'))
ci = importlib.util.module_from_spec(spec)
spec.loader.exec_module(ci)
p = ci.p
portable = ci.module('portable-release')
checker = ci.module('check-portable')


def check_archive(archive, platform, versions, destination):
    members = {}
    for info in archive.infolist():
        name = p.safe_name(info.orig_filename)
        if (name != info.filename or name in members or info.flag_bits & 1 or info.extra or info.comment
                or info.create_system != 3 or not 0 < info.file_size <= p.LIMIT):
            raise ValueError('ZIP 成员重复、为空、过大或属性异常')
        members[name] = info
    if archive.comment or len(members) != len({s.casefold() for s in members}):
        raise ValueError('ZIP 含额外注释或名称冲突')

    def take(name, executable=False):
        mode = stat.S_IFREG | (0o755 if executable else 0o644)
        info = members.pop(name, None)
        if info is None or info.external_attr >> 16 != mode:
            raise ValueError('缺少文件或权限不符：' + name)
        return archive.read(info)

    def stage(name, data):
        if destination is not None:
            path = destination/name
            with path.open('xb') as stream:
                stream.write(data)
            if not name.endswith('.dll'):
                path.chmod(0o755)

    if take('README.zh-CN.md') != checker.readme(platform):
        raise ValueError('便携包说明不符')
    license_data = take('LICENSE')
    trusted = (ci.ROOT/'LICENSE').read_bytes()
    manifest = p.loads(take('versions.json'))
    rows = manifest['tools']
    if (set(manifest) != {'format', 'platform', 'indexSha256', 'tools'} or type(manifest['format']) is not int
            or manifest['format'] != 1 or manifest['platform'] != platform
            or not re.fullmatch('[0-9a-f]{64}', manifest['indexSha256'])
            or [row['tool'] for row in rows] != sorted(versions)):
        raise ValueError('平台、索引或完整工具列表不符')
    dlls = {}
    for row in rows:
        tool = row['tool']
        version = versions[tool]
        exe = tool + ('.exe' if platform == 'win-x64' else '')
        if (set(row) != {'tool', 'version', 'sourceCommit', 'tag', 'tagCommit', 'releaseKind',
                         'artifactSha256', 'packageSha256', 'executable'}
                or row['version'] != version or row['tag'] != tool + '-v' + version or row['executable'] != 'bin/' + exe
                or row['releaseKind'] not in (None, 'release', 'candidate')
                or row['releaseKind'] == 'release' and row['tagCommit'] != row['sourceCommit']
                or not (row['releaseKind'] == 'candidate' and row['tagCommit'] is None)
                and not re.fullmatch('[0-9a-f]{40}', row['tagCommit'] or '')
                or not re.fullmatch('[0-9a-f]{40}', row['sourceCommit'])
                or not re.fullmatch('[0-9a-f]{64}', row['packageSha256'])):
            raise ValueError('工具身份与当前源码不符：' + tool)
        data = take('bin/' + exe, executable=True)
        if p.sha(data) != row['artifactSha256']:
            raise ValueError('程序与版本清单摘要不符：' + tool)
        stage(exe, data)

        prefix = f'materials/{tool}/'
        payload = {'LICENSE': license_data, 'dependencies.json': take(prefix+'dependencies.json'),
                   'third-party.json': take(prefix+'third-party.json')}
        dependencies = p.loads(payload['dependencies.json'])
        licenses = p.loads(payload['third-party.json'])
        for record in licenses:
            name = record['file']
            if not re.fullmatch(r'licenses/[a-zA-Z0-9._-]+\.txt', name):
                raise ValueError('非法许可文件名')
            text = take(prefix+name)
            if not text.strip() or p.sha(text) != record['sha256']:
                raise ValueError('许可原文缺失或摘要不符')
        if platform == 'win-x64' and tool in p.CPP_DLL:
            imports = {item['library'].lower() for item in dependencies.get('imports', [])}
            required = imports & p.CPP_DLL[tool].keys()
            if tool == 'watchfile':
                required.add('libcrypto-3-x64.dll')
            for name in required:
                if name not in dlls:
                    dlls[name] = take('bin/' + name)
                    stage(name, dlls[name])
                payload[name] = dlls[name]
            # 早期 CI 的 Watchfile 仅记录导入，其余 DLL 均核对运行库声明。
            if tool != 'watchfile' or 'bundledRuntime' in dependencies or not row.get('releaseKind'):
                p.runtime_bindings(tool, dependencies, licenses, payload, version)
            if tool == 'encx':
                for name in p.DYNAMIC_RELINK if 'iconv-2.dll' in payload else p.RELINK:
                    take(prefix+name)
        portable.check_licenses(row, payload, trusted)
    if members:
        raise ValueError('ZIP 含额外程序、历史夹具或未声明材料')
    return manifest


def verify(portable_dir, sha256):
    directory = p.no_links(portable_dir)
    names = {platform: f'xutils-portable-{platform}.zip' for platform in sorted(p.PLATFORMS)}
    if {path.name for path in directory.iterdir()} != set(names.values()) | {'SHA256SUMS'}:
        raise ValueError('下载目录须恰好包含两份 ZIP 和 SHA256SUMS')
    with p.no_links(directory/'SHA256SUMS').open('rb') as stream:
        checksums = stream.read(1024)
    if len(checksums) >= 1024:
        raise ValueError('校验和清单过大')
    if p.sha(checksums) != sha256.lower():
        raise ValueError('SHA256SUMS 与外部固定摘要不符')
    tools = set(ci.DOTNET) | ci.CPP | ci.GO
    if len(tools) != 30:
        raise ValueError('当前源码需要完整的 30 个工具')
    versions = {tool: ci.source_version(tool) for tool in tools}
    native = p.current_platform()
    manifests = {}
    with tempfile.TemporaryDirectory() as temporary:
        root = Path(temporary).resolve()
        (root/'bin').mkdir()
        for platform, name in names.items():
            # 校验与解包使用同一字节快照，且仅写入名称由源码或可信 DLL 白名单确定的文件。
            with p.no_links(directory/name).open('rb') as stream:
                data = stream.read(4*p.LIMIT + 1)
            if len(data) > 4*p.LIMIT:
                raise ValueError('便携 ZIP 超过大小限制')
            line = (p.sha(data) + '  ' + name + '\n').encode()
            if not checksums.startswith(line):
                raise ValueError('下载 ZIP 摘要或校验和清单不符')
            checksums = checksums[len(line):]
            with zipfile.ZipFile(io.BytesIO(data)) as archive:
                manifests[platform] = check_archive(archive, platform, versions, root/'bin' if platform == native else None)
        if checksums or len({doc['indexSha256'] for doc in manifests.values()}) != 1:
            raise ValueError('校验和有多余内容或两个平台来自不同索引')
        rows = manifests[native]['tools']
        checker.probe(root, rows)
    return dict(ok=True, nativeTools=len(rows), platform=native, probes=2*len(rows))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--portable', type=Path, required=True, help='仅含两个 ZIP 和 SHA256SUMS 的目录')
    parser.add_argument('--sha256', required=True, help='由可信渠道独立提供的 SHA256SUMS 文件摘要')
    args = parser.parse_args()
    print(json.dumps(verify(args.portable, args.sha256)))
