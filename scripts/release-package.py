"""xutils 离线 ZIP 校验与显式私有目录事务安装；不执行载荷、不修改 PATH。"""
import argparse
from contextlib import contextmanager
import hashlib
import io
import json
import os
from pathlib import Path
import platform
import re
import shutil
import stat
import sys
import tempfile
import zipfile

LIMIT = 128 * 1024 * 1024
PLATFORMS = {'win-x64', 'linux-x64'}
FIXED = {'LICENSE', 'README.zh-CN.md', 'provenance.json', 'dependencies.json', 'third-party.json'}
RELINK = {'relink/'+n for n in ('main.obj','run.obj','utf8.obj','execute.obj','encx_core.lib',
         'encx_output.lib','CLI11.lib','iconv.lib','charset-debug.lib','relink.py',
         'libiconv-source.tar.gz','project-source.tar.gz','port-recipe.zip','README.zh-CN.md')}
# Windows 随包库只允许已验证的普通 Release 依赖。历史静态包仍使用其原有布局。
CPP_DLL = {
    'watchfile': {'libcrypto-3-x64.dll': 'openssl'},
    'hashx': {'libcrypto-3-x64.dll': 'openssl', 'blake3.dll': 'blake3', 'sqlite3.dll': 'sqlite3'},
    'encx': {'iconv-2.dll': 'libiconv'},
}
DYNAMIC_RELINK = (RELINK - {'relink/charset-debug.lib'}) | {'relink/charset.lib'}
SYSTEM = 'win-x64' if os.name == 'nt' else 'linux-x64'
SEMVER = r'(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)'


def sha(data):
    return hashlib.sha256(data).hexdigest()


def unique_pairs(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError('JSON 重复键：'+key)
        result[key] = value
    return result


def loads(data):
    return json.loads(data, object_pairs_hook=unique_pairs)


def encoded(value):
    return json.dumps(value, ensure_ascii=False, indent=2).encode('utf-8')


def safe_name(name):
    if (not isinstance(name, str) or not name or len(name) > 200 or
            any(c in name for c in '\\:<>"|?*') or
            any(ord(c) < 32 for c in name) or
            any(p in ('', '.', '..') or p.endswith((' ', '.')) or
                p.split('.')[0].upper() in {'CON', 'PRN', 'AUX', 'NUL',
                *(f'COM{i}' for i in range(10)), *(f'LPT{i}' for i in range(10))}
                for p in name.split('/'))):
        raise ValueError('非法相对路径：'+repr(name))
    return name


def metadata(meta):
    if not isinstance(meta, dict) or meta.get('format') != 2:
        raise ValueError('不支持的包格式')
    if not re.fullmatch('[a-z][a-z0-9]{1,30}', str(meta.get('tool', ''))):
        raise ValueError('无效工具名')
    if not re.fullmatch(SEMVER, str(meta.get('version', ''))):
        raise ValueError('版本须为三段式 SemVer')
    if 'releaseKind' in meta and meta['releaseKind'] not in ('candidate', 'release'):
        raise ValueError('未知发布身份')
    if meta.get('platform') not in PLATFORMS:
        raise ValueError('不支持的平台')
    for key in ('sourceCommit', 'tagCommit'):
        # CI 候选没有已发布标签；空值明确表达未解析，禁止把buildSHA伪称标签SHA。
        if key == 'tagCommit' and meta.get('releaseKind') == 'candidate' and meta.get(key) is None:
            continue
        if not re.fullmatch('[0-9a-f]{40}', str(meta.get(key, ''))):
            raise ValueError('无效提交：'+key)
    if meta.get('tag') != meta['tool']+'-v'+meta['version']:
        raise ValueError('标签与版本不符')
    if meta.get('releaseKind') == 'release' and meta['tagCommit'] != meta['sourceCommit']:
        raise ValueError('正式发布标签目标与buildSHA不符')
    executable = meta['tool']+('.exe' if meta['platform'] == 'win-x64' else '')
    if meta.get('executable') != executable:
        raise ValueError('主程序与平台不符')
    files = meta.get('files')
    if not isinstance(files, dict) or not FIXED | {executable} <= files.keys():
        raise ValueError('包缺少必要文件')
    if meta['tool']=='watchfile' and meta['platform']=='win-x64' and 'libcrypto-3-x64.dll' not in files:
        raise ValueError('Watchfile包缺少必要OpenSSL DLL')
    allowed_dll = CPP_DLL.get(meta['tool'], {}) if meta['platform'] == 'win-x64' else {}
    relink = DYNAMIC_RELINK if 'iconv-2.dll' in files else RELINK
    if meta['tool']=='encx' and meta['platform']=='win-x64' and not relink <= files.keys():
        raise ValueError('Encx包缺少完整重链材料')
    for name, item in files.items():
        safe_name(name)
        allowed = name in FIXED | {executable} or bool(re.fullmatch(r'licenses/[a-zA-Z0-9._-]+\.txt', name))
        allowed |= name in allowed_dll
        allowed |= meta['tool'] == 'encx' and meta['platform'] == 'win-x64' and name in relink
        if not allowed:
            raise ValueError('不在显式有效载荷允许列表：'+name)
        if (not isinstance(item, dict) or type(item.get('bytes')) is not int or
                item['bytes'] < 0 or not re.fullmatch('[0-9a-f]{64}', str(item.get('sha256', '')))):
            raise ValueError('无效文件记录')
    if meta.get('artifactSha256') != files[executable]['sha256']:
        raise ValueError('实物 hash 与文件清单不符')
    return meta


def runtime_bindings(tool, dependencies, third_party, payload):
    """校验普通差量包的第三方 DLL 与导入、许可版本、实物及校验和一一对应。"""
    allowed = CPP_DLL.get(tool, {})
    supplied = {name for name in payload if name.endswith('.dll')}
    rows = dependencies.get('bundledRuntime', [])
    if not isinstance(rows, list) or any(not isinstance(row, dict) for row in rows):
        raise ValueError('DLL 依赖记录格式无效')
    imports = dependencies.get('imports', [])
    if not isinstance(imports, list) or any(not isinstance(record, dict) or
            not isinstance(record.get('library'), str) for record in imports):
        raise ValueError('DLL 导入记录格式无效')
    expected = {record['library'].lower() for record in imports} & set(allowed)
    if (supplied != expected or len(rows) != len(expected) or
            {row.get('file') for row in rows} != expected):
        raise ValueError('DLL 载荷与实际导入或依赖声明不匹配')
    for row in rows:
        name = row['file']
        data = payload[name]
        if sha(data) != row.get('sha256'):
            raise ValueError('DLL 原件 hash 变化')
        offset = int.from_bytes(data[60:64], 'little')
        if (data[:2] != b'MZ' or offset < 64 or data[offset:offset+6] != b'PE\0\0\x64\x86'
                or not int.from_bytes(data[offset+22:offset+24], 'little') & 0x2000):
            raise ValueError('不是 x64 PE DLL')
        versions = [x.get('version') for x in third_party if x.get('component') == allowed[name]]
        if len(versions) != 1 or not versions[0]:
            raise ValueError('DLL 缺少唯一许可版本')
        if row.get('version') != versions[0]:
            raise ValueError('DLL 版本与许可不匹配')


def verify_bytes(raw, *, expected_tool=None, expected_version=None, expected_platform=None, expected_hash=None):
    if len(raw) > LIMIT or expected_hash is not None and sha(raw) != expected_hash:
        raise ValueError('包大小或可信包 hash 不符')
    with zipfile.ZipFile(io.BytesIO(raw)) as archive:
        infos = archive.infolist()
        names = [safe_name(i.filename) for i in infos]
        if len(names) > 80 or len(names) != len(set(n.casefold() for n in names)):
            raise ValueError('文件过多、重复或大小写冲突')
        if sum(i.file_size for i in infos) > LIMIT:
            raise ValueError('解压大小超限')
        for i in infos:
            if (i.is_dir() or i.flag_bits & 1 or
                    stat.S_IFMT(i.external_attr >> 16) not in (0, stat.S_IFREG)):
                raise ValueError('拒绝目录、链接、特殊文件或加密成员')
        if names.count('manifest.json') != 1 or archive.getinfo('manifest.json').file_size > 1024*1024:
            raise ValueError('缺少或过大的清单')
        meta = metadata(loads(archive.read('manifest.json')))
        for key, expected in [('tool', expected_tool), ('version', expected_version), ('platform', expected_platform)]:
            if expected is not None and meta[key] != expected:
                raise ValueError('请求身份与包不符：'+key)
        if set(names) != set(meta['files']) | {'manifest.json'}:
            raise ValueError('实际文件与清单不符')
        payload = {}
        for name, record in meta['files'].items():
            info = archive.getinfo(name)
            if info.file_size != record['bytes']:
                raise ValueError('文件大小不符：'+name)
            data = archive.read(name)
            if sha(data) != record['sha256']:
                raise ValueError('文件 hash 不符：'+name)
            if bool((info.external_attr >> 16) & 0o111) != (name == meta['executable']):
                raise ValueError('可执行权限不符：'+name)
            payload[name] = data
        # 直接检查实物魔数/机器类型，拒绝把 ELF 标签改成 Windows 等身份欺骗。
        binary = payload[meta['executable']]
        import struct
        if meta['platform'] == 'win-x64':
            if binary[:2] != b'MZ' or len(binary) < 64:
                raise ValueError('不是 PE 实物')
            pe_at = struct.unpack_from('<I', binary, 60)[0]
            if binary[pe_at:pe_at+6] != b'PE\0\0\x64\x86':
                raise ValueError('不是 x64 PE')
        elif binary[:6] != b'\x7fELF\x02\x01' or binary[18:20] != b'\x3e\0':
            raise ValueError('不是 x64 ELF')
        provenance = loads(payload['provenance.json'])
        if not isinstance(provenance, dict) or any(provenance.get(k) != meta[k] for k in ('tool','version','platform','sourceCommit','tag','tagCommit','artifactSha256')):
            raise ValueError('公开来源与包身份不符')
        dependencies = loads(payload['dependencies.json'])
        if not isinstance(dependencies, dict):
            raise ValueError('依赖材料格式无效')
        third_party = loads(payload['third-party.json'])
        if not isinstance(third_party, list) or any(not isinstance(x, dict) for x in third_party):
            raise ValueError('第三方材料格式无效')
        declared = {x['file'] for x in third_party}
        if declared != {n for n in payload if n.startswith('licenses/')}:
            raise ValueError('第三方许可文件与索引不符')
        if any(item.get('sha256') != sha(payload[item['file']]) for item in third_party):
            raise ValueError('第三方许可原文hash不符')
        if meta['platform'] == 'win-x64' and meta['tool'] in CPP_DLL:
            # 旧离线候选的 DLL 摘要在文件表，版本在组件表。仅按已核对的归档读取，仍逐项核验。
            if (expected_hash and meta.get('releaseKind') == 'candidate'
                    and 'bundledRuntime' not in dependencies):
                components = dependencies.get('components', [])
                dependencies['bundledRuntime'] = [
                    dict(file=name, sha256=meta['files'][name]['sha256'], version=item['version'])
                    for name, component in CPP_DLL[meta['tool']].items() if name in payload
                    for item in components if item['component'] == component
                ]
            runtime_bindings(meta['tool'], dependencies, third_party, payload)
        payload['manifest.json'] = archive.read('manifest.json')
        return meta, payload


def read_package(path, **expected):
    path = Path(path)
    no_links(path)
    with path.open('rb') as stream:
        raw = stream.read(LIMIT+1)
    meta, payload = verify_bytes(raw, **expected)
    # 同一校验快照保存在发布目录中，使后续状态检查不信任可被编辑的解包清单。
    payload['.package.zip'] = raw
    return meta, payload, sha(raw)


def previous_packages(bundle, index):
    """差量前版与继承前版都必须有完整身份，且恰好覆盖伴随 ZIP。"""
    companions = index['companions']
    if 'delta-upgrades.json' not in companions:
        if any(name.endswith('.zip') for name in companions):
            raise ValueError('伴随ZIP缺少前版身份清单')
        return []
    delta = loads((Path(bundle)/'delta-upgrades.json').read_bytes())
    if delta.get('format') != 1 or not isinstance(delta.get('upgrades'), list):
        raise ValueError('差量索引无效')
    rows = []
    pairs = set()
    for pair in delta['upgrades']:
        key = (pair['tool'], pair['platform'])
        if key in pairs:
            raise ValueError('差量升级身份重复')
        pairs.add(key)
        old = pair['previous']
        new = next((x for x in index['artifacts'] if not x['historical'] and x['package'] == pair['current']), None)
        if new is None or any(x['tool'] != pair['tool'] or x['platform'] != pair['platform'] for x in (old, new)):
            raise ValueError('差量升级身份不符')
        if tuple(map(int, old['version'].split('.'))) >= tuple(map(int, new['version'].split('.'))):
            raise ValueError('差量必须严格升级版本')
        rows.append(old)
    retained = delta.get('retainedPrevious', [])
    if not isinstance(retained, list):
        raise ValueError('继承前版清单无效')
    rows.extend(retained)
    names = set()
    identities = set()
    for row in rows:
        name = safe_name(row['package'])
        key = (row['tool'], row['platform'], row['version'])
        current = next((x for x in index['artifacts'] if not x['historical'] and
                        x['tool'] == row['tool'] and x['platform'] == row['platform']), None)
        if current is None or not re.fullmatch(SEMVER, str(row['version'])) or \
                tuple(map(int, row['version'].split('.'))) >= tuple(map(int, current['version'].split('.'))):
            raise ValueError('前版必须属于current工具平台且版本更早')
        if name != f"previous-packages/{row['tool']}-{row['version']}-{row['platform']}.zip":
            raise ValueError('前版包路径必须位于精确previous-packages身份位置')
        if name in names or key in identities or companions.get(name) != row['sha256']:
            raise ValueError('前版身份重复或未被可信索引覆盖')
        names.add(name)
        identities.add(key)
        meta, _, _ = read_package(Path(bundle)/name, expected_tool=row['tool'], expected_version=row['version'],
                                  expected_platform=row['platform'], expected_hash=row['sha256'])
        if any(row.get(k) != meta.get(k) for k in ('sourceCommit', 'tag', 'tagCommit', 'artifactSha256')):
            raise ValueError('前版来源与包内来源不符')
    if names != {name for name in companions if name.endswith('.zip')}:
        raise ValueError('前版清单未恰好覆盖伴随ZIP')
    return rows


def verify_bundle(bundle, *, current=None, historical=None):
    """离线安装目录必须带有经过校验的安装器。"""
    index = verify_packages(bundle, current=current, historical=historical)
    if 'release-package.py' not in index['companions']:
        raise ValueError('离线包缺少随包校验器')
    return index


def verify_packages(bundle, *, current=None, historical=None):
    """核对索引、伴随文件、包与来源的一致性。"""
    bundle = Path(bundle)
    index = loads((bundle/'index.json').read_bytes())
    if current is None:
        current = index['currentPackages']
    if historical is None:
        historical = index['historicalFixtures']
    if type(current) is not int or current <= 0 or type(historical) is not int or historical < 0:
        raise ValueError('无效包数')
    if index.get('currentPackages') != current or index.get('historicalFixtures') != historical:
        raise ValueError('索引包数声明不符')
    sums = {}
    for line in (bundle/'SHA256SUMS').read_text(encoding='utf-8').splitlines():
        digest, name = line.split('  ', 1)
        safe_name(name)
        if name in sums or not re.fullmatch('[0-9a-f]{64}', digest):
            raise ValueError('校验和列表重复或格式不符')
        sums[name] = digest
    if sums.get('index.json') != sha((bundle/'index.json').read_bytes()):
        raise ValueError('索引hash不符')
    for name, digest in index['companions'].items():
        safe_name(name)
        if sums.get(name) != digest or sha((bundle/name).read_bytes()) != digest:
            raise ValueError('伴随文件hash不符')
    if index.get('verifierSha256') != index['companions'].get('release-package.py'):
        raise ValueError('校验器身份不符')
    rows = index['artifacts']
    if any(type(x.get('historical')) is not bool for x in rows):
        raise ValueError('历史身份须为布尔值')
    if len(rows) != current+historical or sum(not x['historical'] for x in rows) != current:
        raise ValueError('实际包数不符')
    if len({(x['tool'], x['platform'], x['historical']) for x in rows}) != len(rows):
        raise ValueError('重复工具身份')
    paths = set()
    for row in rows:
        name = safe_name(row['package'])
        if name in paths or sums.get(name) != row['sha256']:
            raise ValueError('包路径重复或校验和不符')
        paths.add(name)
        meta, _, _ = read_package(bundle/name, expected_tool=row['tool'], expected_version=row['version'],
                                  expected_platform=row['platform'], expected_hash=row['sha256'])
        if any(row.get(k) != meta.get(k) for k in ('sourceCommit', 'tag', 'tagCommit', 'artifactSha256')):
            raise ValueError('索引来源与包内来源不符')
    if set(sums) != paths | set(index['companions']) | {'index.json'}:
        raise ValueError('校验和集合不符')
    previous_packages(bundle, index)
    return index


def build(meta, payload, output):
    meta = dict(meta)
    meta['files'] = {n:dict(bytes=len(v), sha256=sha(v)) for n,v in payload.items()}
    meta['artifactSha256'] = meta['files'][meta['executable']]['sha256']
    stream = io.BytesIO()
    with zipfile.ZipFile(stream, 'w') as archive:
        for name, data in sorted({**payload, 'manifest.json':encoded(meta)}.items()):
            info = zipfile.ZipInfo(name, (2026,1,1,0,0,0))
            info.create_system = 3
            info.external_attr = (stat.S_IFREG | (0o755 if name == meta['executable'] else 0o644)) << 16
            info.compress_type = zipfile.ZIP_DEFLATED
            archive.writestr(info, data)
    raw = stream.getvalue()
    verify_bytes(raw)
    with Path(output).open('xb') as f:
        f.write(raw)
    return sha(raw)


def no_links(path):
    """拒绝现有整条父路径中的符号链接及 Windows junction/reparse。"""
    path = Path(os.path.abspath(path))
    for node in [*reversed(path.parents), path]:
        try:
            s = node.lstat()
        except FileNotFoundError:
            continue
        if stat.S_ISLNK(s.st_mode) or getattr(s, 'st_file_attributes', 0) & 0x400:
            raise ValueError('路径链含链接或重解析点：'+str(node))
    return path


def root_check(root):
    if not Path(root).is_absolute():
        raise ValueError('安装根须显式绝对路径')
    root = no_links(root)
    marker = root / '.xutils-private-root.json'
    no_links(marker)
    if loads(marker.read_bytes()) != {'format':1,'purpose':'xutils-explicit-private-install'}:
        raise ValueError('未初始化的私有安装根')
    for name in ('releases', 'state'):
        no_links(root / name)
        if not (root / name).is_dir():
            raise ValueError('私有根结构无效')
    return root


def initialize(root):
    if not Path(root).is_absolute():
        raise ValueError('私有根须绝对路径')
    root = no_links(root)
    # 只接受新建的空目录；防止误认领任意现有安装。
    root.mkdir(parents=False, exist_ok=False)
    (root/'releases').mkdir()
    (root/'state').mkdir()
    (root/'.xutils-private-root.json').write_bytes(encoded({'format':1,'purpose':'xutils-explicit-private-install'}))


@contextmanager
def lock(root):
    target = root/'.install.lock'
    no_links(target)
    fd = os.open(target, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
    try:
        os.write(fd, str(os.getpid()).encode())
        os.close(fd)
        yield
    finally:
        target.unlink()


def state_read(root, tool):
    if not re.fullmatch('[a-z][a-z0-9]{1,30}', tool):
        raise ValueError('无效工具名')
    no_links(root/'state'/f'{tool}.json')
    path = root/'state'/f'{tool}.json'
    if not path.exists():
        return None
    value = loads(path.read_bytes())
    if set(value) != {'format','tool','current','previous'} or value['format'] != 1 or value['tool'] != tool:
        raise ValueError('安装状态格式损坏')
    for key in ('current','previous'):
        if value[key] is not None and not re.fullmatch('[0-9a-f]{64}', str(value[key])):
            raise ValueError('非法发布目录标识')
    if value['current'] is None:
        raise ValueError('缺少当前发布目录')
    return value


def installed_release(root, release, tool):
    path = root/'releases'/release
    no_links(path)
    if not path.is_dir():
        raise ValueError('缺少已安装发布目录')
    no_links(path/'manifest.json')
    meta = metadata(loads((path/'manifest.json').read_bytes()))
    no_links(path/'.package.zip')
    original_meta, _ = verify_bytes((path/'.package.zip').read_bytes(), expected_tool=tool,
                                    expected_platform=SYSTEM, expected_hash=release)
    if original_meta != meta:
        raise ValueError('已安装清单与原包快照不符')
    if meta['tool'] != tool or meta['platform'] != SYSTEM:
        raise ValueError('已安装身份不符')
    actual = set()
    for directory, dirs, files in os.walk(path, followlinks=False):
        for name in [*dirs, *files]:
            no_links(Path(directory)/name)
        for name in files:
            actual.add((Path(directory)/name).relative_to(path).as_posix())
    if actual != set(meta['files']) | {'manifest.json', '.package-sha256', '.package.zip'}:
        raise ValueError('已安装文件列表被改动')
    if (path/'.package-sha256').read_text() != release:
        raise ValueError('发布目录 receipt 不符')
    for name, record in meta['files'].items():
        data = (path/name).read_bytes()
        if len(data) != record['bytes'] or sha(data) != record['sha256']:
            raise ValueError('已安装载荷被改动：'+name)
    return meta, path


def atomic_state(root, tool, value):
    no_links(root/'state'/f'{tool}.json')
    fd, name = tempfile.mkstemp(prefix='.state-', dir=root/'state')
    try:
        with os.fdopen(fd, 'wb') as stream:
            stream.write(encoded(value))
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(name, root/'state'/f'{tool}.json')
    finally:
        Path(name).unlink(missing_ok=True)


def preflight(meta, payload):
    """只读系统库存在性/ELF ABI检查，不执行或加载包中代码；不是完整OS兼容认证。"""
    dependencies=loads(payload['dependencies.json'])
    if SYSTEM=='win-x64':
        import ctypes
        buffer=ctypes.create_unicode_buffer(32768)
        if not ctypes.windll.kernel32.GetSystemDirectoryW(buffer,len(buffer)):
            raise ValueError('无法核对Windows系统库目录')
        system=Path(buffer.value)
        imports = list(dependencies.get('imports', []))
        for runtime in dependencies.get('bundledRuntime', []):
            imports.extend(runtime.get('imports', []))
        for item in imports:
            name=item['library']
            if name.lower().startswith(('msvcp140','vcruntime140')) and not (system/name).is_file():
                raise ValueError('缺少Microsoft VC++ x64运行库：'+name)
            if name.lower() in CPP_DLL.get(meta['tool'], {}) and name.lower() not in payload:
                raise ValueError('缺少包内 DLL：'+name)
    else:
        roots=[Path('/lib/x86_64-linux-gnu'),Path('/usr/lib/x86_64-linux-gnu'),Path('/lib64'),Path('/usr/lib64'),Path('/lib'),Path('/usr/lib')]
        found={}
        for name in dependencies.get('needed',[]):
            if '/' in name:raise ValueError('非法系统动态库名称')
            path=next((r/name for r in roots if (r/name).is_file()),None)
            if path is None:raise ValueError('缺少必要系统动态库：'+name)
            found[name]=path
        versions=dependencies.get('symbolRequirements',{})
        required=dependencies.get('symbolVersions',[])
        if versions:required += [n+'_'+v for n,v in versions.items() if v]
        for abi in required:
            if abi.startswith(('GLIBCXX_','CXXABI_')):
                lib=found.get('libstdc++.so.6')
                if not lib or abi.encode()+b'\0' not in lib.read_bytes():raise ValueError('系统libstdc++缺少版本符号：'+abi)
            elif abi.startswith('GLIBC_'):
                actual=os.confstr('CS_GNU_LIBC_VERSION').split()[-1]
                if tuple(map(int,actual.split('.'))) < tuple(map(int,abi[6:].split('.'))):
                    raise ValueError('系统glibc低于ABI要求：'+abi)


def install(package, root, *, tool, version, package_hash, fault=None):
    # 验证读取后保留同一不可变 bytes 快照；不重新打开原 ZIP 提取。
    meta, payload, release = read_package(package, expected_tool=tool, expected_version=version,
                                         expected_platform=SYSTEM, expected_hash=package_hash)
    preflight(meta,payload)
    root = root_check(root)
    with lock(root):
        old = state_read(root, tool)
        if old:
            prior, _ = installed_release(root, old['current'], tool)
            if old['current'] == release:
                return old
            if tuple(map(int, meta['version'].split('.'))) <= tuple(map(int, prior['version'].split('.'))):
                raise ValueError('升级须严格增加版本；降版请用 rollback')
        destination = root/'releases'/release
        no_links(destination)
        if destination.exists():
            installed_release(root, release, tool)
        else:
            stage = Path(tempfile.mkdtemp(prefix='.stage-', dir=root/'releases'))
            try:
                for name, data in payload.items():
                    target = stage/name
                    target.parent.mkdir(parents=True, exist_ok=True)
                    target.write_bytes(data)
                    target.chmod(0o755 if name == meta['executable'] else 0o644)
                (stage/'.package-sha256').write_text(release)
                if fault:
                    fault('extracted')
                os.rename(stage, destination)
            finally:
                if stage.exists():
                    shutil.rmtree(stage)
        installed_release(root, release, tool)
        if fault:
            fault('before-switch')
        value = {'format':1,'tool':tool,'current':release,'previous':old['current'] if old else None}
        atomic_state(root, tool, value)
        return value


def rollback(root, tool):
    root = root_check(root)
    with lock(root):
        old = state_read(root, tool)
        if not old or not old['previous']:
            raise ValueError('没有可回退版本')
        installed_release(root, old['previous'], tool)
        value = dict(old, current=old['previous'], previous=old['current'])
        atomic_state(root, tool, value)
        return value


def current(root, tool):
    root = root_check(root)
    value = state_read(root, tool)
    if not value:
        raise ValueError('工具未安装')
    meta, path = installed_release(root, value['current'], tool)
    return dict(value, version=meta['version'], executable=str(path/meta['executable']))


def current_platform():
    """只为简化入口识别已交付的本机平台；不把其他系统/架构猜成 Linux x64。"""
    system, machine = platform.system(), platform.machine().lower()
    if system not in ('Windows', 'Linux') or machine not in ('amd64', 'x86_64'):
        raise ValueError(f'不支持的本机平台：{system}/{machine}；仅提供 Windows/Linux x64')
    return 'win-x64' if system == 'Windows' else 'linux-x64'


def bundle_current(bundle, tool, target):
    """只选可信索引 artifacts 的唯一 current；前版伴随包和历史夹具永不候选。"""
    if not re.fullmatch('[a-z][a-z0-9]{1,30}', tool):
        raise ValueError('无效工具名')
    bundle = no_links(bundle)
    for name in ('index.json', 'SHA256SUMS'):
        no_links(bundle/name)
    index = loads((bundle/'index.json').read_bytes())
    if (not isinstance(index, dict) or type(index.get('format')) is not int or index['format'] != 1 or
            type(index.get('currentPackages')) is not int or index['currentPackages'] < 1 or
            type(index.get('historicalFixtures')) is not int or index['historicalFixtures'] < 0 or
            not isinstance(index.get('artifacts'), list) or
            not isinstance(index.get('companions'), dict)):
        raise ValueError('不支持或损坏的分发索引')
    for row in index['artifacts']:
        if not isinstance(row, dict) or type(row.get('historical')) is not bool:
            raise ValueError('索引条目须有显式布尔历史身份')
        if not row['historical']:
            if (not re.fullmatch('[a-z][a-z0-9]{1,30}', str(row.get('tool', ''))) or
                    not re.fullmatch(SEMVER, str(row.get('version', ''))) or
                    row.get('platform') not in PLATFORMS or
                    row.get('package') != f"packages/{row['tool']}-{row['version']}-{row['platform']}.zip"):
                raise ValueError('current 必须位于与工具、版本和平台精确匹配的 packages 路径')
    for name in index['companions']:
        no_links(bundle/safe_name(name))
    # 沿现有校验器验证整个索引、伴随材料和全部包，不用目录扫描或版本排序猜 current。
    try:
        index = verify_bundle(bundle, current=index['currentPackages'], historical=index['historicalFixtures'])
    except (AttributeError, IndexError) as error:
        raise ValueError('分发索引或包内材料结构无效') from error
    matches = [row for row in index['artifacts'] if row['historical'] is False and
               row['tool'] == tool and row['platform'] == target]
    if len(matches) != 1:
        raise ValueError(f'可信索引须恰好有一个 {tool}/{target} current，实际为 {len(matches)}')
    return bundle, matches[0]


def setup(bundle, root, tool):
    target = current_platform()
    if not Path(root).is_absolute():
        raise ValueError('私有根须绝对路径')
    root = no_links(root)
    if root.exists():
        root_check(root)
    bundle, row = bundle_current(bundle, tool, target)
    # 新根也在包和必要系统依赖通过后才创建；正式安装仍复用原完整事务和可信 hash。
    meta, payload, _ = read_package(bundle/row['package'], expected_tool=tool,
                                  expected_version=row['version'], expected_platform=target,
                                  expected_hash=row['sha256'])
    if loads(payload['provenance.json']).get('historicalUpgradeFixture') is True:
        raise ValueError('历史升级夹具不能作为 current 安装')
    preflight(meta, payload)
    if not root.exists():
        initialize(root)
    install(bundle/row['package'], root, tool=tool, version=row['version'], package_hash=row['sha256'])
    return dict(current(root, tool), platform=target)


def main():
    examples = ('示例（可信 bundle 内运行，私有根可换为自己的绝对路径）：\n'
                f'  python release-package.py setup --bundle . --tool whichx --root "{Path.home()/"xutils-private"}"\n'
                f'  python release-package.py status --root "{Path.home()/"xutils-private"}" --tool whichx\n'
                '升级：对原私有根再次 setup；回退：rollback --root <私有根> --tool <工具>。')
    p = argparse.ArgumentParser(description=__doc__, epilog=examples,
                                formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = p.add_subparsers(dest='command', required=True)
    setup_p = sub.add_parser('setup', help='从可信 bundle 选择本机唯一 current，初始化私有根并安装/更新',
                             description='校验完整 bundle 后复用安全安装事务；不执行程序、不改 PATH。')
    setup_p.add_argument('--bundle', type=Path, required=True, help='完整可信分发目录（含 index.json/SHA256SUMS）')
    setup_p.add_argument('--tool', required=True, help='工具名，如 whichx')
    setup_p.add_argument('--root', type=Path, required=True, help='绝对私有根；新建或此前已初始化，父目录须存在')
    init = sub.add_parser('init', help='创建显式的全新私有根；父目录必须已存在')
    init.add_argument('--root', type=Path, required=True)
    verify = sub.add_parser('verify', help='只校验，不执行')
    verify.add_argument('package', type=Path)
    install_p = sub.add_parser('install', help='校验后事务安装/升级，不运行载荷')
    install_p.add_argument('package', type=Path)
    for parser in (verify, install_p):
        parser.add_argument('--tool', required=True)
        parser.add_argument('--version', required=True)
        parser.add_argument('--sha256', required=True)
    install_p.add_argument('--root', type=Path, required=True)
    for name in ('rollback','status'):
        q = sub.add_parser(name)
        q.add_argument('--root', type=Path, required=True)
        q.add_argument('--tool', required=True)
    a = p.parse_args()
    try:
        if a.command == 'setup':
            result = setup(a.bundle, a.root, a.tool)
        elif a.command == 'init':
            initialize(a.root)
            result = {'initialized':True}
        elif a.command == 'verify':
            m, _, _ = read_package(a.package, expected_tool=a.tool, expected_version=a.version, expected_hash=a.sha256)
            result = {k:m[k] for k in ('tool','version','platform','artifactSha256')}
        elif a.command == 'install':
            result = install(a.package, a.root, tool=a.tool, version=a.version, package_hash=a.sha256)
        elif a.command == 'rollback':
            result = rollback(a.root, a.tool)
        else:
            result = current(a.root, a.tool)
    except (OSError, ValueError, KeyError, TypeError, zipfile.BadZipFile) as error:
        p.exit(1, '分发包操作失败：'+str(error)+'\n')
    print(json.dumps(result, ensure_ascii=False))


if __name__ == '__main__':
    main()
