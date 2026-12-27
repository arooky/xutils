"""从已验证的 Linux 便携目录制作 Debian 包及签名 APT 仓库。"""
import argparse
from email.utils import formatdate
import gzip
import hashlib
import io
import json
import os
from pathlib import Path
import re
import runpy
import shutil
import sys
import subprocess
from tempfile import TemporaryDirectory
import zlib


sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import delivery

BINARY = runpy.run_path(str(Path(__file__).resolve().parents[1] / 'binary-dependencies.py'))
VERSION = r'[0-9]+\.[0-9]+\.[0-9]+'
GPG = ('gpg', '--no-options', '--batch')


def run(*args, cwd=None, env=None):
    return subprocess.run(args, cwd=cwd, check=True, stdout=subprocess.PIPE, timeout=60,
                          env=dict(os.environ, LC_ALL='C.UTF-8', SOURCE_DATE_EPOCH='0', **(env or {}))).stdout


def signing_key(selector):
    # 用维护者本机的 GPG 密钥签署，拒绝一个名称匹配多个密钥。
    rows = run(*GPG, '--with-colons', '--list-secret-keys', '--', selector).decode().splitlines()
    if sum(line.startswith('sec:') for line in rows) != 1:
        raise ValueError('请用 --key 指定唯一的 GPG 签名密钥')
    return next(line.split(':')[9] for line in rows if line.startswith('fpr:'))


def readme(tool, version):
    return f"""# {tool} {version}（Linux x64）

用 APT 安装后，在终端运行以下命令。

    {tool} --version
    {tool} --help

系统要求、第三方来源和许可见 materials/{tool}/。项目许可见 copyright。
versions.json 记录可执行文件的来源及哈希。
""".encode()


def files_for(payload, row):
    tool = row['tool']
    executable = (payload / row['path']).read_bytes()
    if hashlib.sha256(executable).hexdigest() != row['sha256']:
        raise ValueError(f'{tool} 程序哈希不匹配')
    base = f'materials/{tool}'
    manifest = {'platform': 'linux-x64', 'tools': [row]}
    docs = {'LICENSE': (payload / 'LICENSE').read_bytes(),
            'versions.json': (json.dumps(manifest, ensure_ascii=False, indent=2) + '\n').encode(),
            'README.zh-CN.md': readme(tool, row['version'])}
    if not docs['LICENSE'].strip():
        raise ValueError('单品许可材料缺失')
    for path, data in delivery.verify.materials(payload, row, 'linux-x64').items():
        docs[f'{base}/{path}'] = data
    return executable, docs


def check_runtime_versions(tool, depends):
    # dpkg-shlibdeps 使用制包机的符号表。即使 ELF 兼容，也不能发布要求更新系统包的 DEB。
    limits = {'libc6': '2.39', 'libstdc++6': '14.2.0', 'libgcc-s1': '14.2.0'}
    for item in depends.split(','):
        name, _, constraint = item.strip().partition(' ')
        if name not in limits or not constraint:
            continue
        match = re.fullmatch(r'\(>= ([^\s()]+)\)', constraint)
        if not match:
            raise ValueError(f'{tool} 无法核对系统包要求：{item.strip()}')
        try:
            run('dpkg', '--compare-versions', match[1], 'le', limits[name])
        except subprocess.CalledProcessError as error:
            raise ValueError(f'{tool} 的 {item.strip()} 超过 Ubuntu 24.04 基线，请在目标环境重新制包') from error


def runtime_dependencies(root, tool, docs):
    deps = []
    path = f'debian/xutils-{tool}/usr/bin/{tool}'
    actual = BINARY['elf'](root / path)
    BINARY['check_ubuntu_2404'](tool, actual['symbolVersions'])
    if sorted(actual['needed']) != sorted(json.loads(docs[f'materials/{tool}/dependencies.json'])['needed']):
        raise ValueError(f'{tool} 的动态依赖记录与 ELF 不符')
    if actual['needed']:
        # 由 dpkg 解析真实 ELF 的符号版本，避免仅按 SONAME 猜测 ABI 下限。
        control = root / 'debian/control'
        control.write_text('Source: xutils\n\nPackage: xutils-' + tool + '\nArchitecture: amd64\n')
        output = run('dpkg-shlibdeps', '-O', path, cwd=root).decode().strip()
        if not re.fullmatch(r'shlibs:Depends=.+', output):
            raise ValueError(f'{tool} 未能解析动态依赖')
        depends = output.split('=', 1)[1]
        check_runtime_versions(tool, depends)
        deps.append(depends)
    if tool in ('gitrecent', 'gitwhy'):
        deps.append('git')
    return ', '.join(deps)


def deb(pool, site, name, version, docs, *, executable=None, depends=None):
    with TemporaryDirectory() as tmp:
        root = Path(tmp)
        data = root / 'debian' / name
        doc = data / 'usr/share/doc' / name
        for path, content in docs.items():
            dest = doc / ('copyright' if path == 'LICENSE' else path)
            dest.parent.mkdir(parents=True, exist_ok=True)
            dest.write_bytes(content)
        # dpkg-shlibdeps 按已有 DEBIAN 目录判定包根，须在扫描之前建立。
        control = data / 'DEBIAN/control'
        control.parent.mkdir(parents=True)
        if executable is not None:
            tool = name.removeprefix('xutils-')
            binary = data / 'usr/bin' / tool
            binary.parent.mkdir(parents=True)
            binary.write_bytes(executable)
            binary.chmod(0o755)
            depends = runtime_dependencies(root, tool, docs)
            arch, description = 'amd64', site['descriptions'][tool]
            if not description.strip() or not description.isprintable():
                raise ValueError('Debian 描述须为单行纯文本')
        else:
            arch, description = 'all', 'xutils 全部工具的依赖包'
        fields = [
            f'Package: {name}', f'Version: {version}', f'Architecture: {arch}', 'Section: utils',
            'Priority: optional', f'Maintainer: {site["publisher"]} <{site["publisher"]}@users.noreply.github.com>',
            f'Homepage: {site["site_url"]}', f'Description: {description}',
        ]
        if depends:
            fields.append('Depends: ' + depends)
        control.write_text('\n'.join(fields) + '\n', encoding='utf-8')
        for path in data.rglob('*'):
            path.chmod(0o755 if path.is_dir() or path.parent == data / 'usr/bin' else 0o644)
        data.chmod(0o755)
        run('dpkg-deb', '--root-owner-group', '-Zgzip', '-z6', '--build', data,
            pool / f'{name}_{version}_{arch}.deb')


def control_fields(paragraph):
    # 本流程只生成单行字段。拒绝重复字段、折行及不能完整解析的内容。
    fields = {}
    for line in paragraph.split('\n'):
        key, sep, value = line.partition(': ')
        if (not sep or not re.fullmatch('[A-Za-z][A-Za-z0-9-]*', key) or not value or not value.isprintable()
                or any(field.lower() == key.lower() for field in fields)):
            raise ValueError('APT 索引条目格式错误')
        fields[key] = value
    return fields


def check_index(repo, packages, versions=None, suite_version=None):
    entries = {}
    for part in packages.decode('utf-8').rstrip('\n').split('\n\n'):
        row = control_fields(part)
        name = row.get('Package')
        if name in entries:
            raise ValueError('APT 索引包名重复')
        entries[name] = row
    if 'xutils-all' not in entries or any(not re.fullmatch(r'xutils-[a-z][a-z0-9-]*', key or '') for key in entries):
        raise ValueError('APT 索引包名集合不符')
    if versions is not None and set(entries) != {'xutils-all', *('xutils-' + t for t in versions)}:
        raise ValueError('APT 索引与套件不符')
    for name, row in entries.items():
        suite = name == 'xutils-all'
        arch = 'all' if suite else 'amd64'
        version = row.get('Version', '')
        if not re.fullmatch(VERSION + '-1', version) or row.get('Architecture') != arch:
            raise ValueError(f'APT 版本或架构错误：{name}')
        if versions is not None:
            requested = suite_version if suite else versions[name.removeprefix('xutils-')]
            if version != requested + '-1':
                raise ValueError(f'APT 版本与候选不符：{name}')
            if suite and row.get('Depends') != suite_dependencies(versions):
                raise ValueError('APT 套件必须依赖全部工具的当前版本或更高版本')
        relative = f'pool/main/x/{name}_{version}_{arch}.deb'
        path = repo / relative
        if row.get('Filename') != relative or not path.is_file() or path.resolve() != path.absolute():
            raise ValueError(f'APT 缺包或包路径错误：{name}')
        # 先验证签名索引中的文件摘要，再由 dpkg 对照完整控制字段，包括中文描述。
        with path.open('rb') as stream:
            digest = hashlib.file_digest(stream, 'sha256').hexdigest()
        if row.get('SHA256') != digest or row.get('Size') != str(path.stat().st_size):
            raise ValueError(f'APT 文件大小或摘要错误：{name}')
        original = run('dpkg-deb', '--field', path).decode('utf-8').rstrip('\n')
        if control_fields(original) != {k: v for k, v in row.items() if k not in ('Filename', 'Size', 'SHA256')}:
            raise ValueError(f'APT 索引与软件包不符：{path.name}')
        if versions is not None and not suite:
            check_runtime_versions(name.removeprefix('xutils-'), row.get('Depends', ''))
    return entries


def suite_dependencies(versions):
    return ', '.join(f'xutils-{tool} (>= {version}-1)' for tool, version in sorted(versions.items()))


def package_index(repo):
    # Perl 按字节去尾空白时会误删汉字的 0x85 等尾字节。仅本次扫描启用 UTF-8 文件和标准流。
    return run('dpkg-scanpackages', '--hash', 'sha256', 'pool', cwd=repo, env={'PERL_UNICODE': 'SD'})


def apt_source(config, key):
    public = run(*GPG, '--armor', '--export-options', 'export-minimal', '--export', key).decode()
    # Deb822 的多行值缩进一格，公钥中的空行写成点。
    embedded = ''.join(' ' + (line or '.') + '\n' for line in public.splitlines())
    return (f'Types: deb\nURIs: {config["site_url"]}/apt\nSuites: stable\nComponents: main\n'
            f'Architectures: amd64\nSigned-By:\n{embedded}')


def release_bytes(date, packages, compressed):
    lines = ['Origin: xutils', 'Label: xutils', 'Suite: stable', 'Codename: stable',
             f'Date: {date}', 'Architectures: amd64', 'Components: main', 'SHA256:']
    for name, data in [('Packages', packages), ('Packages.gz', compressed)]:
        lines.append(f' {hashlib.sha256(data).hexdigest()} {len(data)} main/binary-amd64/{name}')
    return ('\n'.join(lines) + '\n').encode('ascii')


def verify_signatures(repo, key):
    dist = repo / 'dists/stable'
    release = (dist / 'Release').read_bytes()
    if (not (dist / 'InRelease').read_bytes().startswith(b'-----BEGIN PGP SIGNED MESSAGE-----\n')
            or not (dist / 'Release.gpg').read_bytes().startswith(b'-----BEGIN PGP SIGNATURE-----\n')):
        raise ValueError('APT 签名文件格式错误')
    # 以本机指定的密钥为准，避免信任待复用目录自带的公钥。
    with TemporaryDirectory() as home:
        ring = Path(home) / 'public.gpg'
        ring.write_bytes(run(*GPG, '--export-options', 'export-minimal', '--export', key))
        verify = ['gpgv', '--homedir', home, '--keyring', ring]
        try:
            if run(*verify, '--output', '-', dist / 'InRelease') != release:
                raise ValueError('APT InRelease 明文与 Release 不一致')
            run(*verify, dist / 'Release.gpg', dist / 'Release')
        except subprocess.CalledProcessError as error:
            raise ValueError('APT InRelease 或 Release.gpg 验证失败') from error
    return release


def verify_repository(repo, key, versions=None, suite_version=None):
    release = verify_signatures(repo, key)
    index = repo / 'dists/stable/main/binary-amd64'
    plain, compressed = (index / 'Packages').read_bytes(), (index / 'Packages.gz').read_bytes()
    issued = re.search(rb'(?m)^Date: ([^\r\n]+)$', release)
    if not issued or release != release_bytes(issued[1].decode('ascii'), plain, compressed):
        raise ValueError('APT Release 的仓库信息、索引摘要或大小不符')
    try:
        with gzip.open(io.BytesIO(compressed)) as stream:
            if stream.read(len(plain) + 1) != plain:
                raise ValueError('APT 两种索引内容不一致')
    except (OSError, EOFError, zlib.error) as error:
        raise ValueError('APT 压缩索引损坏') from error
    return check_index(repo, plain, versions, suite_version)


def sign_repository(repo, key, config, versions):
    (repo / 'xutils.sources').write_text(apt_source(config, key), encoding='utf-8')
    dist = repo / 'dists/stable'
    index = dist / 'main/binary-amd64'
    index.mkdir(parents=True)
    packages = package_index(repo)
    check_index(repo, packages, versions, config['suite_version'])
    compressed = gzip.compress(packages, mtime=0)
    (index / 'Packages').write_bytes(packages)
    (index / 'Packages.gz').write_bytes(compressed)
    release = dist / 'Release'
    release.write_bytes(release_bytes(formatdate(usegmt=True), packages, compressed))
    for target, flags in [('InRelease', ['--clearsign']), ('Release.gpg', ['--armor', '--detach-sign'])]:
        run(*GPG, '--local-user', key, '--digest-algo', 'SHA256', '--output', dist / target, *flags, release)
    verify_signatures(repo, key)


def generate(payload, out, config, key, previous=None):
    rows = delivery.verify.read_manifest(payload, 'linux-x64')['tools']
    versions = {row['tool']: row['version'] for row in rows}
    if set(versions) != set(config['descriptions']):
        raise ValueError('请在对应发行提交中运行，工具清单与套件不符')
    key = signing_key(key)
    old = verify_repository(previous, key) if previous else {}
    out.mkdir(parents=True)
    pool = out / 'pool/main/x'
    pool.mkdir(parents=True)

    def reuse(name, version):
        if name not in old:
            if previous and (previous / 'pool/main/x' / f'{name}_{version}_amd64.deb').exists():
                raise ValueError(f'{name} 同版本包已撤下，重新发布请递增版本')
            return False
        entry = old[name]
        if entry['Version'] != version:
            if subprocess.run(['dpkg', '--compare-versions', entry['Version'], 'lt', version]).returncode:
                raise ValueError(f'{name} 不允许降级')
            return False
        shutil.copyfile(previous / entry['Filename'], out / entry['Filename'])
        return True

    for row in rows:
        name = 'xutils-' + row['tool']
        version = row['version'] + '-1'
        if not reuse(name, version):
            executable, docs = files_for(payload, row)
            deb(pool, config, name, version, docs, executable=executable)
    suite = config['suite_version'] + '-1'
    if not reuse('xutils-all', suite):
        deb(pool, config, 'xutils-all', suite, {'LICENSE': (payload / 'LICENSE').read_bytes()},
            depends=suite_dependencies(versions))
    sign_repository(out, key, config, versions)
    # 仍使用上一次索引的客户端也能下载原件，旧包不进入本次索引。
    for entry in old.values():
        path = entry['Filename']
        if not (out / path).exists():
            shutil.copyfile(previous / path, out / path)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--payload', type=Path, required=True, help='已核验的 Linux 便携包解压目录')
    parser.add_argument('--out', type=Path, required=True, help='新建的 APT 软件源目录')
    parser.add_argument('--date', required=True, help='正式发行的套件日期')
    parser.add_argument('--key', required=True, help='维护者本机的 GPG 签名密钥')
    parser.add_argument('--previous', type=Path, help='上次已发布的完整 APT 软件源目录，首发时省略')
    args = parser.parse_args()
    generate(args.payload, args.out, delivery.configuration(args.date), args.key, args.previous)
