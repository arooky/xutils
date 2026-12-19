"""逐件比对可信分发目录和便携 ZIP。原生消费只加载本平台的包，使用汇总作业固定的两项摘要。"""
import argparse
import hashlib
import importlib.util
import json
import os
import re
from pathlib import Path
import stat
import subprocess
import tempfile
import zipfile

spec = importlib.util.spec_from_file_location('package', Path(__file__).with_name('release-package.py'))
p = importlib.util.module_from_spec(spec)
spec.loader.exec_module(p)


def readme(platform):
    windows = platform == 'win-x64'
    command = (r'& "C:\xutils\bin\whichx.exe"' if windows else '"/opt/xutils/bin/whichx"')
    hint = ('保留 bin 内的 DLL。部分程序需要 Microsoft VC x64 运行库。'
            if windows else '请用保留执行权限的解压工具。部分程序需要系统提供 glibc 等库。')
    return f"""# xutils 便携包（{platform}）

从可信来源核对外部 SHA256SUMS 后，将整个 ZIP 解压到新的目录。校验和不能证明发布者身份。
bin 内的 30 个程序可以独立运行，无需安装 Python 或修改 PATH。{hint}
以下示例请换成实际解压目录的绝对路径。

    {command} --version
    {command} --help

其他工具同样支持 --help。versions.json 列出工具、版本、构建提交、标签和原件哈希。
本套件收录独立工具。releaseKind 只描述单个工具的原包身份，candidate 表示候选构建，release 表示单品正式发布，
null 表示原包未声明发布身份。标签提交可能与构建提交不同。
适用系统与依赖见 materials/<工具名>/dependencies.json。旧系统兼容性请按实际环境验证。

项目许可见 LICENSE。各工具的第三方来源和许可见 materials/<工具名>/third-party.json 和 licenses/。
Windows 版的 materials/encx/relink/ 含重链说明、源码及对象。二进制和对象可能保留编译器诊断路径。
""".encode()


def check_zip(archive, platform, rows, bundle, index_sha, license_data, extract):
    members = {}
    for info in archive.infolist():
        name = p.safe_name(info.orig_filename)
        if (name != info.filename or name in members or info.flag_bits & 1 or
                info.extra or info.comment or info.create_system != 3):
            raise ValueError('ZIP 成员名、属性或唯一性不符')
        members[name] = info

    def compare(name, data, executable=False):
        info = members.pop(name, None)
        mode = stat.S_IFREG | (0o755 if executable else 0o644)
        if info is None or info.external_attr >> 16 != mode or info.file_size != len(data):
            raise ValueError('便携包缺件、权限或大小不符：' + name)
        actual = archive.read(info)
        if actual != data:
            raise ValueError('便携包与原件不符：' + name)
        # 仅落盘已逐字节验证的本机程序和运行库，不从 ZIP 路径直接解压。
        if extract is not None and name.startswith('bin/'):
            path = extract / Path(name).name
            with path.open('xb') as stream:
                stream.write(actual)
            path.chmod(mode & 0o777)

    compare('README.zh-CN.md', readme(platform))
    compare('LICENSE', license_data)
    tools = []
    dlls = {}
    for row in rows:
        tool = row['tool']
        meta, payload, digest = p.read_package(bundle/row['package'], expected_tool=tool,
            expected_version=row['version'], expected_platform=platform, expected_hash=row['sha256'])
        exe = 'bin/' + meta['executable']
        compare(exe, payload[meta['executable']], executable=True)
        if payload['LICENSE'].splitlines() != license_data.splitlines() or not p.loads(payload['third-party.json']):
            raise ValueError('原包许可缺失或不符')
        for name, data in payload.items():
            if name.endswith('.dll'):
                if name not in dlls:
                    compare('bin/' + name, data)
                    dlls[name] = p.sha(data)
                elif p.sha(data) != dlls[name]:
                    raise ValueError('同名运行库不一致')
            elif name.startswith(('licenses/', 'relink/')) or name in ('dependencies.json', 'third-party.json'):
                compare(f'materials/{tool}/{name}', data)
        tools.append(dict(tool=tool, version=row['version'], sourceCommit=row['sourceCommit'],
                          tag=row['tag'], tagCommit=row['tagCommit'], releaseKind=meta.get('releaseKind'),
                          artifactSha256=row['artifactSha256'], packageSha256=digest, executable=exe))
    compare('versions.json', p.encoded(dict(format=1, platform=platform, indexSha256=index_sha, tools=tools)))
    if members or archive.comment:
        raise ValueError('便携包存在额外成员或注释')
    return tools


def probe(root, tools):
    cwd = root/'empty'
    cwd.mkdir()
    # 不向程序转交宿主的凭据、语言运行时或动态加载配置。
    env = {key: os.environ[key] for key in ('SystemRoot', 'WINDIR', 'LANG', 'LC_ALL') if key in os.environ}
    env.update(PATH=str(cwd), HOME=str(root), USERPROFILE=str(root), TMP=str(root), TEMP=str(root), TMPDIR=str(root))
    for row in tools:
        exe = root/row['executable']
        for flag in ('--version', '--help'):
            result = subprocess.run([str(exe), flag], input=b'', capture_output=True, cwd=cwd, env=env, timeout=20)
            text = result.stdout.decode('utf-8-sig').strip()
            if result.returncode or not text or (flag == '--version' and text != row['tool'] + ' ' + row['version']):
                # 只附带动态链接器的版本标识，不把路径、终端转义或整个环境写入日志。
                err = (result.stderr or b'').decode('utf-8', errors='replace')
                missing = sorted(set(re.findall(r'\b(?:GLIBCXX|GLIBC|CXXABI)_[0-9]+(?:\.[0-9]+)+\b', err)))
                detail = '，动态链接器报告 ' + ', '.join(missing[:12]) if missing else ''
                raise ValueError(f"{row['tool']} {flag} 验收失败，退出码 {result.returncode}{detail}")


def check(bundle, portable, smoke=False, *, native_only=False, index_sha256=None, sums_sha256=None):
    native = p.current_platform() if smoke else None
    pins = (index_sha256, sums_sha256)
    if native_only:
        if not smoke or not all(re.fullmatch('[0-9a-f]{64}', value or '') for value in pins):
            raise ValueError('本机验收必须实跑，并固定汇总索引和 SHA256SUMS 的 SHA-256')
    elif any(value is not None for value in pins):
        raise ValueError('仅本机验收接受外部汇总摘要')

    bundle, portable = p.no_links(bundle), p.no_links(portable)
    names = {rid: f'xutils-portable-{rid}.zip' for rid in sorted(p.PLATFORMS)}
    selected = [native] if native_only else list(names)
    if {path.name for path in portable.iterdir()} != {names[rid] for rid in selected} | {'SHA256SUMS'}:
        raise ValueError('便携目录与待验平台不符')
    checksums = p.no_links(portable/'SHA256SUMS').read_bytes()
    if native_only and p.sha(checksums) != sums_sha256:
        raise ValueError('SHA256SUMS 与汇总作业的摘要不符')
    # 本机只下载一份 ZIP，校验表仍须原样包含两个固定名称、顺序和完整 LF 行。
    lines = checksums.splitlines(keepends=True)
    if len(lines) != len(names):
        raise ValueError('SHA256SUMS 必须包含两份便携 ZIP')
    expected = {}
    for name, line in zip(names.values(), lines):
        if not re.fullmatch(rb'[0-9a-f]{64}  ' + re.escape(name.encode()) + rb'\n', line):
            raise ValueError('SHA256SUMS 内容或格式不符')
        expected[name] = line[:64].decode()

    raw = p.no_links(bundle/'index.json').read_bytes()
    p.no_links(bundle/'SHA256SUMS')
    for name in p.loads(raw)['companions']:
        p.no_links(bundle/p.safe_name(name))
    index = p.verify_bundle(bundle, current=30, historical=3) if native_only else p.verify_bundle(bundle)
    license_data = (bundle/'LICENSE').read_bytes()
    if (type(index['format']) is not int or index['format'] != 1 or raw != (bundle/'index.json').read_bytes()
            or not license_data.strip() or p.sha(license_data) != index['companions']['LICENSE']):
        raise ValueError('分发索引或许可不符')
    current = [row for row in index['artifacts'] if not row['historical']]
    history = [row for row in index['artifacts'] if row['historical']]
    for row in index['artifacts']:
        folder = 'historical-upgrade-fixtures' if row['historical'] else 'packages'
        if row['platform'] not in selected or row['package'] != f"{folder}/{row['tool']}-{row['version']}-{row['platform']}.zip":
            raise ValueError('分发包平台或路径不符')
    if len({(r['tool'], r['version']) for r in current}) != 30:
        raise ValueError('当前工具或版本不完整')
    if native_only and {r['tool'] for r in history} != {'whichx', 'retryx', 'proctree'}:
        raise ValueError('本机三栈历史夹具不完整')

    # 原生工件的索引只有 33 项。ZIP 中记录的是原始 66 项汇总索引的摘要。
    aggregate_sha = index_sha256 if native_only else p.sha(raw)
    tools = []
    with tempfile.TemporaryDirectory() as temporary:
        root = Path(temporary).resolve()
        for platform in selected:
            name = names[platform]
            rows = sorted((r for r in current if r['platform'] == platform), key=lambda r: r['tool'])
            destination = root/'bin' if platform == native else None
            if destination:
                destination.mkdir()
            with p.no_links(portable/name).open('rb') as stream:
                if hashlib.file_digest(stream, 'sha256').hexdigest() != expected[name]:
                    raise ValueError('SHA256SUMS 与便携 ZIP 不符：' + name)
                stream.seek(0)
                if stream.read(4) != b'PK\x03\x04' or stream.seek(-22, 2) < 0 or stream.read(4) != b'PK\x05\x06':
                    raise ValueError('ZIP 前后存在额外内容或结构无效')
                with zipfile.ZipFile(stream) as archive:
                    checked = check_zip(archive, platform, rows, bundle, aggregate_sha, license_data, destination)
                    if destination:
                        tools = checked
        if smoke:
            probe(root, tools)
    return dict(ok=True, checkedPlatforms=selected, currentPackages=len(current), historicalPackages=len(history),
                nativePlatform=native, nativeTools=len(tools), probes=2*len(tools), aggregateIndexSha256=aggregate_sha)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bundle', type=Path, required=True, help='可信分发目录')
    parser.add_argument('--portable', type=Path, required=True, help='便携 ZIP 和完整 SHA256SUMS 所在目录')
    parser.add_argument('--smoke', action='store_true', help='另在临时目录运行本机平台全部程序的版本和帮助')
    parser.add_argument('--native-only', action='store_true', help='只核验本机 30 个当前包、3 个历史包与一份便携 ZIP，必须实跑')
    parser.add_argument('--index-sha256', help='汇总作业的双平台 index.json 摘要')
    parser.add_argument('--sums-sha256', help='汇总作业的双平台便携 SHA256SUMS 摘要')
    args = parser.parse_args()
    print(json.dumps(check(**vars(args))))


if __name__ == '__main__':
    main()
