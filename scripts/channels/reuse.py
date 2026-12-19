"""复用已登记的同版单品。在私有暂存目录内核对双端原件，签名前回填。"""
from datetime import date
import io
import os
from pathlib import Path
import re
import stat
import tarfile
from tempfile import TemporaryDirectory
import zipfile

from . import linux, windows

p = windows.pkg
WIN, LINUX = 'win-x64', 'linux-x64'


def _names(tool, version):
    if not re.fullmatch('[a-z][a-z0-9]{1,30}', tool) or not re.fullmatch(p.SEMVER, version):
        raise ValueError('复用工具名或版本不合法')
    base = f'downloads/{tool}/{version}/'
    return (base + 'windows-x64.zip', base + 'linux-x64.tar.gz',
            f'apt/pool/main/x/xutils-{tool}_{version}-1_amd64.deb')


def _file(path):
    path = p.no_links(path)
    if not path.is_file() or path.stat().st_nlink != 1:
        raise ValueError('只允许复用普通独立文件')
    return path


def _archive(raw, names, *, windows_zip=False, deb=False):
    """仅按已审查的相对路径集合从内存取值，不解压外部提供的路径。"""
    pending = set(names)
    result = {}
    total = 0

    def take(name, size, mode, read):
        nonlocal total
        total += size
        expected = 0o755 if name.startswith(('bin/', 'usr/bin/')) and not name.endswith('.dll') else 0o644
        if name not in pending or not 0 < size or total > p.LIMIT or mode != expected:
            raise ValueError(f'复用包出现额外、重复、过大或权限异常的成员：{name}')
        pending.remove(name)
        result[name] = read()

    if windows_zip:
        with zipfile.ZipFile(io.BytesIO(raw)) as z:
            for entry in z.infolist():
                mode = entry.external_attr >> 16
                if (entry.orig_filename != entry.filename or entry.flag_bits & 1 or entry.extra
                        or not stat.S_ISREG(mode) or entry.create_system != 3):
                    raise ValueError('复用 ZIP 成员异常')
                take(entry.filename, entry.file_size, stat.S_IMODE(mode), lambda: z.read(entry))
    else:
        dirs = {str(parent) for name in names for parent in Path(name).parents}
        with tarfile.open(fileobj=io.BytesIO(raw), mode='r:' if deb else 'r:gz') as tar:
            for entry in tar:
                name = entry.name.removeprefix('./') if deb else entry.name
                if deb and entry.isdir() and name in dirs:
                    dirs.remove(name)
                    continue
                if not entry.isfile() or entry.issparse():
                    raise ValueError('复用 tar 成员不是普通文件')
                take(name, entry.size, entry.mode, lambda: tar.extractfile(entry).read())
    if pending:
        raise ValueError('复用包缺少单品材料')
    return result


def _check_deb(path, row, files):
    tool = row['tool']
    name = 'xutils-' + tool
    control = _archive(linux.run('dpkg-deb', '--ctrl-tarfile', path), {'control'}, deb=True)
    fields = linux.control_fields(control['control'].decode('utf-8').rstrip('\n'))
    if (fields['Package'], fields['Version'], fields['Architecture']) != (name, row['version'] + '-1', 'amd64'):
        raise ValueError('复用 deb 工具、版本或架构不符')
    expected = {}
    for key, data in files.items():
        target = 'copyright' if key == 'LICENSE' else key
        dest = 'usr/' + key if key == row['executable'] else f'usr/share/doc/{name}/{target}'
        expected[dest] = data
    if _archive(linux.run('dpkg-deb', '--fsys-tarfile', path), expected, deb=True) != expected:
        raise ValueError('复用 deb 与 Linux 单品内容不符')


def _single(payload, rid, row):
    if rid == WIN:
        return windows._files(payload, row)
    binary, docs = linux.files_for(payload, row)
    return {row['executable']: binary, **docs}


def _previous(files, rid, current):
    doc = p.loads(files['versions.json'])
    if (set(doc) != {'format', 'platform', 'tools'} or doc['format'] != 1
            or doc['platform'] != rid or len(doc['tools']) != 1):
        raise ValueError('复用单品的版本清单不合法')
    old = doc['tools'][0]
    if (old.keys() != current.keys() or any(old[k] != current[k] for k in ('tool', 'version', 'tag', 'executable'))
            or old['releaseKind'] not in (None, 'candidate', 'release')
            or not re.fullmatch('[0-9a-f]{40}', old['sourceCommit'])
            or not (old['releaseKind'] == 'candidate' and old['tagCommit'] is None)
            and not re.fullmatch('[0-9a-f]{40}', old['tagCommit'] or '')
            or old['releaseKind'] == 'release' and old['tagCommit'] != old['sourceCommit']
            or not re.fullmatch('[0-9a-f]{64}', old['packageSha256'])
            or p.sha(files[old['executable']]) != old['artifactSha256']):
        raise ValueError('同版单品的来源、身份或程序摘要不符')
    return old


def _bind_dlls(dlls, files):
    for name, data in files.items():
        if name.endswith('.dll') and dlls.setdefault(name, data) != data:
            raise ValueError(f'复用单品与其他程序的共享 DLL 冲突：{name}')


def _save(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open('xb') as f:
        f.write(data)


def _manifests(payload_root, config):
    docs = {rid: p.loads(_file(payload_root / rid / 'versions.json').read_bytes()) for rid in (WIN, LINUX)}
    tools = sorted(config['descriptions'])
    for rid, doc in docs.items():
        if doc['platform'] != rid or [r['tool'] for r in doc['tools']] != tools:
            raise ValueError('双端工具集与配置不一致')
    if docs[WIN]['indexSha256'] != docs[LINUX]['indexSha256']:
        raise ValueError('初始候选索引不一致')
    for win, linux_row in zip(docs[WIN]['tools'], docs[LINUX]['tools']):
        version = win['version']
        if not isinstance(version, str) or not re.fullmatch(p.SEMVER, version) or version != linux_row['version']:
            raise ValueError('双端工具版本无效或不一致')
    return docs


def _checked(fetch, name, digest):
    data = fetch(name, digest)
    if not isinstance(data, bytes) or not 0 < len(data) <= p.LIMIT or p.sha(data) != digest:
        raise ValueError(f'复用单品摘要或大小不符：{name}')
    return data


def _suite_date(version):
    if not isinstance(version, str) or not re.fullmatch(r'[1-9][0-9]{3}\.[1-9][0-9]?\.[1-9][0-9]?', version):
        raise ValueError('套件日期必须使用不补零的年.月.日')
    try:
        return date(*map(int, version.split('.')))
    except ValueError as error:
        raise ValueError('套件日期无效') from error


def prepare(payload_root, output, config, registry, fetch):
    """先核对上一版完整清单。复用同版单品，仅暂存被替换的 deb 供旧索引下载。"""
    if (not isinstance(registry, dict) or set(registry) != {'version', 'fingerprint', 'files'}
            or not isinstance(registry['fingerprint'], str) or not re.fullmatch('[A-F0-9]{40}', registry['fingerprint'])):
        raise ValueError('上一版登记格式或签名指纹无效')
    last, files = registry['version'], registry['files']
    if _suite_date(last) >= _suite_date(config['suite_version']):
        raise ValueError('新套件日期必须晚于上一版')
    if not isinstance(files, dict) or len(files) != 3 * len(config['descriptions']) + 1:
        raise ValueError('上一版登记未精确覆盖每个单品和元包')
    versions = {}
    for name, digest in files.items():
        if not isinstance(name, str) or not isinstance(digest, str) or not re.fullmatch('[0-9a-f]{64}', digest):
            raise ValueError('上一版文件名或摘要无效')
        if name.startswith('downloads/') and name.count('/') == 3:
            _, tool, version, _ = name.split('/')
            if versions.setdefault(tool, version) != version:
                raise ValueError('上一版登记包含同一工具的多个版本')
    if versions.keys() != config['descriptions'].keys():
        raise ValueError('上一版工具集与当前配置不一致')
    meta = f'apt/pool/main/x/xutils-all_{last}-1_all.deb'
    expected, keep = {meta}, {meta}
    for row in _manifests(payload_root, config)[WIN]['tools']:
        tool, version = row['tool'], row['version']
        old = versions[tool]
        names = _names(tool, old)
        expected.update(names)
        if tuple(map(int, version.split('.'))) < tuple(map(int, old.split('.'))):
            raise ValueError(f'{tool} 版本不能从 {old} 回退到 {version}')
        if version != old:
            keep.add(names[2])
    if expected != files.keys():
        raise ValueError('上一版登记存在缺失、多余或错版文件')

    previous = dict(config, suite_version=last)

    def download(name, digest):
        if name.startswith('downloads/'):
            _, tool, version, suffix = name.split('/')
            url = windows.asset_url(previous, tool, version, suffix)
        else:
            url = config['site_url'] + '/' + name
        return fetch(url, digest)

    retained = {name: files[name] for name in sorted(keep)}
    target = p.no_links(payload_root / 'retained')
    if target.exists():
        raise ValueError('旧版 deb 保留目录必须是新目录')
    with TemporaryDirectory(dir=payload_root) as tmp:
        for name, digest in retained.items():
            _save(Path(tmp) / 'retained' / name, _checked(download, name, digest))
        restore(payload_root, output, config, files, download)
        (Path(tmp) / 'retained').rename(target)
    return retained


def restore(payload_root, output, config, registry, fetch):
    """只处理当前版本的三件完整登记。全部核验通过后再替换载荷。"""
    if not registry:
        return
    docs = _manifests(payload_root, config)
    initial = docs[WIN]['indexSha256']
    cache = payload_root / 'reused'
    cache.mkdir()
    dlls, hashes = {}, {}
    with TemporaryDirectory(dir=payload_root) as tmp:
        stage = Path(tmp)
        for i, row in enumerate(docs[WIN]['tools']):
            tool, version = row['tool'], row['version']
            names = _names(tool, version)
            if not any(n in registry for n in names):
                _bind_dlls(dlls, _single(payload_root / WIN, WIN, docs[WIN]['tools'][i]))
                continue
            if not all(n in registry for n in names):
                raise ValueError(f'{tool} 同版单品登记不完整')
            for name in names:
                digest = registry[name]
                data = _checked(fetch, name, digest)
                _save(cache / name, data)
                hashes[name] = digest
            for rid, name in zip((WIN, LINUX), names[:2]):
                current = docs[rid]['tools'][i]
                expected = _single(payload_root / rid, rid, current)
                try:
                    files = _archive((cache / name).read_bytes(), expected, windows_zip=rid == WIN)
                except ValueError as error:
                    raise ValueError(f'{tool} {version} 的 {rid} 原件与本次材料不符，'
                                     f'请核对原件或对实际变更升版。{error}') from error
                old = _previous(files, rid, current)
                if files['LICENSE'].splitlines() != expected['LICENSE'].splitlines():
                    raise ValueError('复用单品项目许可不符')
                if rid == WIN:
                    _bind_dlls(dlls, files)
                else:
                    _check_deb(cache / names[2], old, files)
                for key, data in files.items():
                    if key.startswith(('bin/', 'materials/')):
                        _file(payload_root / rid / key)
                        dest = stage / rid / key
                        if not dest.exists():
                            _save(dest, data)
                # 用发行生成器再核对旧许可、重链材料、DLL 声明及摘要。
                check = stage / rid
                if not (check / 'LICENSE').exists():
                    _save(check / 'LICENSE', expected['LICENSE'])
                if _single(check, rid, old).keys() != files.keys():
                    raise ValueError('旧单品的材料声明与归档不符')
                docs[rid]['tools'][i] = old
        if not hashes:
            return
        effective = p.sha(p.encoded({'indexSha256': initial, **{rid: doc['tools'] for rid, doc in docs.items()}}))
        for rid, doc in docs.items():
            doc['indexSha256'] = effective
            _save(stage / rid / 'versions.json', p.encoded(doc))
            for src in (stage / rid).rglob('*'):
                if src.is_file() and src.name != 'LICENSE':
                    os.replace(src, _file(payload_root / src.relative_to(stage)))
        _save(payload_root / 'reused.json', p.encoded(hashes))


def _update_windows(output, config, tool, version, before, after):
    bucket = _file(output / 'repo/bucket' / f'{tool}.json')
    manifest = p.loads(bucket.read_bytes())
    arch = manifest['architecture']['64bit']
    if manifest['version'] != version or arch['hash'] != before:
        raise ValueError('Scoop 单品与生成文件不符')
    arch['hash'] = after
    bucket.write_bytes(p.encoded(manifest) + b'\n')
    publisher = config['publisher']
    folder = output / 'winget/manifests' / publisher[0].lower() / publisher / tool / version
    winget = _file(folder / f'{publisher}.{tool}.yaml')
    data = winget.read_bytes()
    token = f'    InstallerSha256: "{before.upper()}"'.encode()
    if data.count(token) != 1:
        raise ValueError('WinGet 单品与生成文件不符')
    winget.write_bytes(data.replace(token, f'    InstallerSha256: "{after.upper()}"'.encode()))


def apply(payload_root, output, config):
    """Windows 和 Linux 生成完成后、APT 索引签名前恢复原件和清单摘要。"""
    record = payload_root / 'reused.json'
    if not record.exists():
        return
    hashes = p.loads(_file(record).read_bytes())
    doc = p.loads(_file(payload_root / WIN / 'versions.json').read_bytes())
    for row in doc['tools']:
        tool, version = row['tool'], row['version']
        names = _names(tool, version)
        if not any(n in hashes for n in names):
            continue
        for name in names:
            data = _file(payload_root / 'reused' / name).read_bytes()
            if p.sha(data) != hashes.pop(name):
                raise ValueError('暂存的复用单品摘要变化')
            target = _file(output / 'site' / name)
            if name == names[0]:
                _update_windows(output, config, tool, version, p.sha(target.read_bytes()), p.sha(data))
            target.write_bytes(data)
    if hashes:
        raise ValueError('暂存清单有未知单品')
