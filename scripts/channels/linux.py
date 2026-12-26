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
import stat
import subprocess
from tempfile import TemporaryDirectory
import zlib


TOOLS = runpy.run_path(str(Path(__file__).resolve().parents[1] / 'version-index.py'))['TOOLS']
BINARY = runpy.run_path(str(Path(__file__).resolve().parents[1] / 'binary-dependencies.py'))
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
    git_note = "请先安装 Git 并用 `git --version` 确认当前终端可以找到它。\n" if tool in ('gitrecent', 'gitwhy') else ""
    docs = {'LICENSE': (payload / 'LICENSE').read_bytes(),
            'versions.json': (json.dumps(manifest, ensure_ascii=False, indent=2) + '\n').encode(),
            'README.zh-CN.md': f"""# {tool} {row['version']}（Linux x64）

用 APT 安装后，在终端运行以下命令。

    {tool} --version
    {tool} --help

{git_note}系统要求、第三方来源和许可见 {base}/。项目许可见 copyright。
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
    if set(entries) != {'xutils-all', *('xutils-' + t for t in TOOLS)}:
        raise ValueError('APT 索引包名集合不符')
    # 制作新仓库时不允许漏包。复核公开站点时，pool 中可保留上一版供旧索引下载。
    if versions is None and len(list((repo / 'pool').rglob('*.deb'))) != len(entries):
        raise ValueError('APT 生成目录包含未索引的包')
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


def suite_dependencies(versions):
    return ', '.join(f'xutils-{tool} (>= {version}-1)' for tool, version in sorted(versions.items()))


def package_index(repo):
    # Perl 按字节去尾空白时会误删汉字的 0x85 等尾字节。仅本次扫描启用 UTF-8 文件和标准流。
    packages = run('dpkg-scanpackages', '--hash', 'sha256', 'pool', cwd=repo, env={'PERL_UNICODE': 'SD'})
    check_index(repo, packages)
    return packages


def apt_source(config):
    return (f'Types: deb\nURIs: {config["site_url"]}/apt\nSuites: stable\nComponents: main\n'
            f'Architectures: amd64\nSigned-By: /etc/apt/keyrings/{KEYRING}\n')


def release_bytes(date, packages, compressed):
    lines = ['Origin: xutils', 'Label: xutils', 'Suite: stable', 'Codename: stable',
             f'Date: {date}', 'Architectures: amd64', 'Components: main', 'SHA256:']
    for name, data in [('Packages', packages), ('Packages.gz', compressed)]:
        lines.append(f' {hashlib.sha256(data).hexdigest()} {len(data)} main/binary-amd64/{name}')
    return ('\n'.join(lines) + '\n').encode('ascii')


def verify_signatures(repo, fingerprint):
    if not re.fullmatch('[0-9A-F]{40}', fingerprint or ''):
        raise ValueError('需要已核准的完整 APT 主密钥指纹')
    dist = repo / 'dists/stable'
    key = (repo / KEYRING).resolve()
    release = (dist / 'Release').read_bytes()
    # gpgv 也能验证二进制签名消息，APT 要求 InRelease 明文签署、Release.gpg 为装甲分离签名。
    if (not (dist / 'InRelease').read_bytes().startswith(b'-----BEGIN PGP SIGNED MESSAGE-----\n')
            or not (dist / 'Release.gpg').read_bytes().startswith(b'-----BEGIN PGP SIGNATURE-----\n')):
        raise ValueError('APT 签名文件格式错误')
    # 临时密钥目录只接纳指定公钥，不读取用户的公钥环、私钥或配置。
    with TemporaryDirectory() as home:
        try:
            keys = run('gpg', '--no-options', '--homedir', home, '--batch', '--no-autostart',
                       '--with-colons', '--show-keys', key).decode().splitlines()
            if (sum(line.startswith('pub:') for line in keys) != 1 or any(line.startswith('sec:') for line in keys) or
                    next((line.split(':')[9] for line in keys if line.startswith('fpr:')), None) != fingerprint):
                raise ValueError('APT 公钥必须只有一个主密钥且指纹匹配')
            verify = ['gpgv', '--homedir', home, '--keyring', key]
            if run(*verify, '--output', '-', dist / 'InRelease') != release:
                raise ValueError('APT InRelease 明文与 Release 不一致')
            run(*verify, dist / 'Release.gpg', dist / 'Release')
        except subprocess.CalledProcessError as error:
            raise ValueError('APT 公钥、InRelease 或 Release.gpg 验证失败') from error
    return release


def verify_repository(repo, fingerprint, versions, suite_version):
    """按受信任的指纹与版本核对签名、两种索引、元包及 30 个单品。全程离线。"""
    if (set(versions) != TOOLS or not re.fullmatch(VERSION, suite_version)
            or any(not re.fullmatch(VERSION, v) for v in versions.values())):
        raise ValueError('APT 预期的工具集合或版本不完整')
    repo = Path(repo)
    release = verify_signatures(repo, fingerprint)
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
    check_index(repo, plain, versions, suite_version)


def sign_repository(repo, signing, config):
    gpg, fingerprint = signing
    (repo / KEYRING).write_bytes(run(*gpg, '--export-options', 'export-minimal', '--export', fingerprint))
    (repo / 'xutils.sources').write_bytes(apt_source(config).encode())
    dist = repo / 'dists/stable'
    index = dist / 'main/binary-amd64'
    index.mkdir(parents=True)
    packages = package_index(repo)
    compressed = gzip.compress(packages, mtime=0)
    (index / 'Packages').write_bytes(packages)
    (index / 'Packages.gz').write_bytes(compressed)
    release = dist / 'Release'
    release.write_bytes(release_bytes(formatdate(usegmt=True), packages, compressed))
    for target, flags in [('InRelease', ['--clearsign']), ('Release.gpg', ['--armor', '--detach-sign'])]:
        run(*gpg, '--local-user', fingerprint, '--digest-algo', 'SHA256', '--output', dist / target,
            *flags, release)
    verify_signatures(repo, fingerprint)


def generate(payload: Path, out: Path, config: dict, *, before_sign=None) -> None:
    rows = validate(payload, config)
    signing = signing_key()
    site = out / 'site'
    repo = site / 'apt'
    repo.mkdir(parents=True)
    pool = repo / 'pool/main/x'
    pool.mkdir(parents=True)
    versions = {row['tool']: row['version'] for row in rows}
    for row in rows:
        tool, version = row['tool'], row['version']
        executable, docs = files_for(payload, row)
        deb(pool, config, 'xutils-' + tool, version + '-1', docs, executable=executable)
    deb(pool, config, 'xutils-all', config['suite_version'] + '-1',
        {'LICENSE': (payload / 'LICENSE').read_bytes()}, depends=suite_dependencies(versions))
    if before_sign is not None:
        before_sign()
    sign_repository(repo, signing, config)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for argument in ('payload', 'out', 'config'):
        parser.add_argument('--' + argument, type=Path, required=True)
    args = parser.parse_args()
    generate(args.payload, args.out, json.loads(args.config.read_bytes()))
