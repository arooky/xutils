"""从已验证的 Linux 便携目录制作单品压缩包、Debian 包及签名 APT 仓库。"""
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
import stat
import subprocess
import tarfile
from tempfile import TemporaryDirectory


TOOLS = runpy.run_path(str(Path(__file__).resolve().parents[1] / 'version-index.py'))['TOOLS']
VERSION = r'[0-9]+\.[0-9]+\.[0-9]+'
KEYRING = 'xutils.gpg'


def run(*args, cwd=None, env=None):
    return subprocess.run(args, cwd=cwd, check=True, stdout=subprocess.PIPE, timeout=60,
                          env=dict(os.environ, LC_ALL='C.UTF-8', SOURCE_DATE_EPOCH='0', **(env or {}))).stdout


def signing_key():
    home = Path(os.environ.get('GNUPGHOME', ''))
    fingerprint = os.environ.get('XUTILS_APT_FINGERPRINT', '').upper()
    if (not home.is_absolute() or home.is_symlink() or not home.is_dir()
            or stat.S_IMODE(home.stat().st_mode) != 0o700 or home.stat().st_uid != os.geteuid()
            or not re.fullmatch('[0-9A-F]{40}', fingerprint)):
        raise ValueError('需要显式指定权限为 0700 的私有 GNUPGHOME 和 XUTILS_APT_FINGERPRINT 完整指纹')
    gpg = ['gpg', '--no-options', '--homedir', home, '--batch', '--no-tty']
    records = run(*gpg, '--with-colons', '--list-secret-keys', fingerprint).decode().splitlines()
    primary = next((row.split(':')[9] for row in records if row.startswith('fpr:')), None)
    if primary != fingerprint:
        raise ValueError('APT 主密钥指纹不符')
    return gpg, fingerprint


def validate(payload, config):
    if (not re.fullmatch(VERSION, config['suite_version'])
            or not re.fullmatch(r'https://[A-Za-z0-9.-]+(?::[0-9]+)?(?:/[\w.-]+)*', config['site_url'])
            or not re.fullmatch('[A-Za-z0-9-]+', config['publisher'])):
        raise ValueError('套件版本、站点 URL 或发布者不合法')
    manifest = json.loads((payload / 'versions.json').read_bytes())
    rows = manifest['tools']
    if (manifest.get('format') != 1 or manifest['platform'] != 'linux-x64'
            or len(rows) != len(TOOLS) or {row['tool'] for row in rows} != TOOLS):
        raise ValueError('须使用完整的 Linux x64 便携包')
    for row in rows:
        if not re.fullmatch(VERSION, row['version']) or row['executable'] != 'bin/' + row['tool']:
            raise ValueError('工具版本或程序路径错误')
    return sorted(rows, key=lambda row: row['tool'])


def files_for(payload, row):
    tool = row['tool']
    executable = (payload / row['executable']).read_bytes()
    if hashlib.sha256(executable).hexdigest() != row['artifactSha256']:
        raise ValueError(f'{tool} 程序哈希不匹配')
    base = f'materials/{tool}'
    materials = payload / base
    manifest = {'format': 1, 'platform': 'linux-x64', 'tools': [row]}
    docs = {'LICENSE': (payload / 'LICENSE').read_bytes(),
            'versions.json': (json.dumps(manifest, ensure_ascii=False, indent=2) + '\n').encode(),
            'README.zh-CN.md': f"""# {tool} {row['version']}（Linux x64）

核对下载包的 SHA256 后完整解压。在解压目录中运行以下命令。

    ./bin/{tool} --version
    ./bin/{tool} --help

系统要求、第三方来源和许可见 {base}/。项目许可见 LICENSE。
versions.json 记录可执行文件和原发布包的来源及哈希。
""".encode()}
    licenses = json.loads((materials / 'third-party.json').read_bytes())
    files = {'dependencies.json', 'third-party.json'}
    if not docs['LICENSE'].strip() or not licenses:
        raise ValueError('单品许可材料缺失')
    for item in licenses:
        if not re.fullmatch(r'licenses/[a-zA-Z0-9._-]+\.txt', item['file']):
            raise ValueError('无效许可路径')
        files.add(item['file'])
    paths = list(materials.rglob('*'))
    if (materials.is_symlink() or any(path.is_symlink() for path in paths)
            or {path.relative_to(materials).as_posix() for path in paths if path.is_file()} != files):
        raise ValueError(f'{tool} 材料不完整或存在未审核文件')
    for path in sorted(files):
        docs[f'{base}/{path}'] = (materials / path).read_bytes()
    for item in licenses:
        if hashlib.sha256(docs[base + '/' + item['file']]).hexdigest() != item['sha256']:
            raise ValueError(f'{tool} 许可原件哈希不符')
    return executable, docs


def archive(target, row, executable, docs):
    target.parent.mkdir(parents=True, exist_ok=True)
    with target.open('xb') as stream, gzip.GzipFile(filename='', mode='wb', fileobj=stream, mtime=0) as gz:
        with tarfile.open(fileobj=gz, mode='w|') as tar:
            for name, data in {row['executable']: executable, **docs}.items():
                entry = tarfile.TarInfo(name)
                entry.mode = 0o755 if name == row['executable'] else 0o644
                entry.size = len(data)
                tar.addfile(entry, io.BytesIO(data))


def runtime_dependencies(root, tool, docs):
    deps = []
    if json.loads(docs[f'materials/{tool}/dependencies.json'])['needed']:
        # 由 dpkg 解析真实 ELF 的符号版本，避免仅按 SONAME 猜测 ABI 下限。
        control = root / 'debian/control'
        control.write_text('Source: xutils\n\nPackage: xutils-' + tool + '\nArchitecture: amd64\n')
        output = run('dpkg-shlibdeps', '-O', f'debian/xutils-{tool}/usr/bin/{tool}', cwd=root).decode().strip()
        if not re.fullmatch(r'shlibs:Depends=.+', output):
            raise ValueError(f'{tool} 未能解析动态依赖')
        deps.append(output.split('=', 1)[1])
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
        if executable is not None:
            tool = name.removeprefix('xutils-')
            binary = data / 'usr/bin' / tool
            binary.parent.mkdir(parents=True)
            binary.write_bytes(executable)
            depends = runtime_dependencies(root, tool, docs)
            arch, description = 'amd64', site['descriptions'][tool]
            if not description.strip() or not description.isprintable():
                raise ValueError('Debian 描述须为单行纯文本')
        else:
            arch, description = 'all', 'xutils 全部工具的依赖包'
        control = data / 'DEBIAN/control'
        control.parent.mkdir()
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
        if not sep or not key or key in fields or not value:
            raise ValueError('APT 索引条目格式错误')
        fields[key] = value
    return fields


def check_index(repo, packages):
    entries = {}
    for part in packages.decode('utf-8').rstrip('\n').split('\n\n'):
        row = control_fields(part)
        name = row.get('Package')
        if name in entries:
            raise ValueError('APT 索引包名重复')
        entries[name] = row
    if set(entries) != {'xutils-all', *('xutils-' + t for t in TOOLS)}:
        raise ValueError('APT 索引包名集合不符')
    # 对照实际 deb 的完整控制字段和文件摘要，防止 UTF-8 仍合法但文字被截断。
    for path in (repo / 'pool').rglob('*.deb'):
        original = run('dpkg-deb', '--field', path).decode('utf-8').rstrip('\n')
        expected = control_fields(original)
        expected.update(Filename=path.relative_to(repo).as_posix(), Size=str(path.stat().st_size),
                        SHA256=hashlib.sha256(path.read_bytes()).hexdigest())
        if entries.pop(expected['Package'], None) != expected:
            raise ValueError(f'APT 索引与软件包不符：{path.name}')
    if entries:
        raise ValueError('APT 索引引用的软件包不存在')


def package_index(repo):
    # Perl 按字节去尾空白时会误删汉字的 0x85 等尾字节。仅本次扫描启用 UTF-8 文件和标准流。
    packages = run('dpkg-scanpackages', '--hash', 'sha256', 'pool', cwd=repo, env={'PERL_UNICODE': 'SD'})
    check_index(repo, packages)
    return packages


def apt_source(config):
    return (f'Types: deb\nURIs: {config["site_url"]}/apt\nSuites: stable\nComponents: main\n'
            f'Architectures: amd64\nSigned-By: /etc/apt/keyrings/{KEYRING}\n')


def sign_repository(repo, signing, config):
    gpg, fingerprint = signing
    (repo / KEYRING).write_bytes(run(*gpg, '--export-options', 'export-minimal', '--export', fingerprint))
    (repo / 'xutils.sources').write_bytes(apt_source(config).encode())
    dist = repo / 'dists/stable'
    index = dist / 'main/binary-amd64'
    index.mkdir(parents=True)
    packages = package_index(repo)
    lines = ['Origin: xutils', 'Label: xutils', 'Suite: stable', 'Codename: stable',
             f'Date: {formatdate(usegmt=True)}', 'Architectures: amd64', 'Components: main', 'SHA256:']
    for path, data in [(index / 'Packages', packages), (index / 'Packages.gz', gzip.compress(packages, mtime=0))]:
        path.write_bytes(data)
        lines.append(f' {hashlib.sha256(data).hexdigest()} {len(data)} {path.relative_to(dist)}')
    release = dist / 'Release'
    release.write_text('\n'.join(lines) + '\n', encoding='ascii')
    for target, flags in [('InRelease', ['--clearsign']), ('Release.gpg', ['--armor', '--detach-sign'])]:
        run(*gpg, '--local-user', fingerprint, '--digest-algo', 'SHA256', '--output', dist / target,
            *flags, release)
    run('gpgv', '--keyring', (repo / KEYRING).resolve(), dist / 'InRelease')
    run('gpgv', '--keyring', (repo / KEYRING).resolve(), dist / 'Release.gpg', release)


def generate(payload: Path, out: Path, config: dict, *, before_sign=None) -> None:
    rows = validate(payload, config)
    signing = signing_key()
    site = out / 'site'
    repo = site / 'apt'
    repo.mkdir(parents=True)
    pool = repo / 'pool/main/x'
    pool.mkdir(parents=True)
    depends = []
    for row in rows:
        tool, version = row['tool'], row['version']
        executable, docs = files_for(payload, row)
        archive(site / 'downloads' / tool / version / 'linux-x64.tar.gz', row, executable, docs)
        deb(pool, config, 'xutils-' + tool, version + '-1', docs, executable=executable)
        depends.append(f'xutils-{tool} (>= {version}-1)')
    deb(pool, config, 'xutils-all', config['suite_version'] + '-1',
        {'LICENSE': (payload / 'LICENSE').read_bytes()}, depends=', '.join(depends))
    if before_sign is not None:
        before_sign()
    sign_repository(repo, signing, config)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for argument in ('payload', 'out', 'config'):
        parser.add_argument('--' + argument, type=Path, required=True)
    args = parser.parse_args()
    generate(args.payload, args.out, json.loads(args.config.read_bytes()))
