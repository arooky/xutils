"""在临时目录用两版可信 Logx 实物验证离线安装、升级、兼容与卸载。"""
import argparse
import importlib.util
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

sys.dont_write_bytecode = True
SCRIPTS = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('package_index', SCRIPTS/'package-index.py')
index = importlib.util.module_from_spec(spec)
spec.loader.exec_module(index)
p = index.package
WIN = os.name == 'nt'
EXE = 'logx.exe' if WIN else 'logx'
SCRIPT = 'install.ps1' if WIN else 'install.sh'


def check(condition, message):
    if not condition:
        raise AssertionError(message)


def fixture(directory, version, raw):
    # 仅测试安装器。实物摘要来自输入，候选包的来源和许可占位不作发布凭据。
    proof = dict(tool='logx', version=version, platform=p.SYSTEM, tag='logx-v'+version,
                 sourceCommit='0'*40, tagCommit=None, artifactSha256=p.sha(raw), testFixture=True)
    meta = dict(proof, format=2, executable=EXE, releaseKind='candidate')
    notice = '仅供本地安装兼容验收'.encode()
    license_name = 'licenses/fixture.txt'
    payload = {EXE: raw, 'LICENSE': (SCRIPTS.parent/'LICENSE').read_bytes(), 'README.zh-CN.md': notice,
               'provenance.json': p.encoded(proof), license_name: notice,
               'third-party.json': p.encoded([dict(file=license_name, sha256=p.sha(notice))]),
               'dependencies.json': p.encoded(dict(imports=[]))}
    archive = directory/f'logx-{version}-{p.SYSTEM}.zip'
    digest = p.build(meta, payload, archive)
    index.check_row(p.SYSTEM, 'logx', version, digest, proof['tag'])
    (directory/(p.SYSTEM+'.tsv')).write_bytes(f"logx\t{version}\t{digest}\t{proof['tag']}\n".encode())
    shutil.copyfile(SCRIPTS/SCRIPT, directory/SCRIPT)
    return archive


def tree(directory):
    return {path.relative_to(directory): (path.stat().st_mode, p.sha(path.read_bytes()) if path.is_file() else None)
            for path in directory.rglob('*')}


def lifecycle(tmp, previous, current):
    home = tmp/'私有 用户'
    root = home/'安装 目录'
    target = root/'logx'
    bin_dir = home/'bin'
    exe = target/EXE
    link = exe if WIN else bin_dir/EXE
    cwd = tmp/'离仓 调用'
    for directory in (root, bin_dir, cwd):
        directory.mkdir(parents=True)
    check(not any((d/'.git').exists() for d in [cwd, *cwd.parents]), '临时目录位于 Git 工作树中')
    sibling = root/'相邻文件.txt'
    sibling.write_bytes(b'keep')
    sample = cwd/'测试.log'
    sample.write_bytes(b'2026-07-27T17:30:15.291+08:00 [ERROR] connection refused\r\n'
                       b'2026-07-27T17:30:16.291+08:00 [INFO] ready\n')
    env = dict(HOME=str(home), TMPDIR=str(tmp), TEMP=str(tmp), TMP=str(tmp))
    if WIN:
        shell = shutil.which('pwsh')
        check(shell, '需要 PowerShell 7')
        system = os.environ['SYSTEMROOT']
        env.update(SystemRoot=system, WINDIR=system, PATH=str(Path(system)/'System32'), USERPROFILE=str(home),
                   LOCALAPPDATA=str(home/'Local'), APPDATA=str(home/'Roaming'), POWERSHELL_TELEMETRY_OPTOUT='1')
        prefix = [shell, '-NoProfile', '-NonInteractive', '-File']
    else:
        env.update(PATH=f'{bin_dir}:/usr/bin:/bin', LC_ALL='C')
        prefix = ['/bin/bash']
        gh = bin_dir/'gh'
        gh.write_bytes(b'#!/bin/sh\ntouch "$HOME/gh-called"\nexit 55\n')
        gh.chmod(0o700)

    def run(command, code=0, reason=''):
        result = subprocess.run(command, cwd=cwd, env=env, input=b'', capture_output=True, timeout=25)
        error = result.stderr.decode('utf-8', errors='replace')
        check(result.returncode == code and reason in error, f'{command} 返回 {result.returncode}，{error}')
        return result.stdout

    def installer(directory, action, reason='', local=None):
        params = (['-Action', action, '-Root', root, '-PackageDir', local or directory] if WIN else
                  ['--action', action, '--root', root, '--bin-dir', bin_dir, '--package-dir', local or directory])
        code = (3 if reason == 'SHA256' and not WIN else 1) if reason else 0
        run([*prefix, directory/SCRIPT, 'logx', *params], code, reason)

    def verify(version, digest):
        if WIN:
            marker = p.loads((target/'.xutils-install.json').read_bytes())
            check(marker['pathAdded'] is False and marker['target'] == str(target), '安装位置或 PATH 归属不符')
        else:
            check(link.is_symlink() and link.readlink() == exe, '命令链接目标不符')
        check(p.sha(exe.read_bytes()) == digest, '实物摘要不符')
        check(run([link, '--version']).decode().strip() == 'logx '+version, '安装版本不符')
        doc = p.loads(run([link, '--level', 'error', '--json', sample.name]))
        data = doc['result']
        event = data['events'][0]
        check(doc['ok'] is True and doc['tool'] == 'logx' and doc['version'] == version and
              data['scanned'] == 2 and data['matched'] == len(data['events']) == 1 and
              event['level'] == 'error' and event['line'] == 1 and event['message'] == 'connection refused',
              '原有筛选结果不符')
        failure = p.loads(run([link, '--level', 'invalid', '--json', sample.name], 3))
        check(failure['ok'] is False and failure['error']['code'] == 'invalid_input', '原有错误契约不符')

    def prepare(name, source):
        directory = tmp/name
        directory.mkdir()
        raw = p.no_links(source).read_bytes()
        probe = directory/EXE
        probe.write_bytes(raw)
        probe.chmod(0o700)
        response = run([probe, '--version']).decode().strip()
        check(re.fullmatch('logx '+p.SEMVER, response), '请提供本平台可信的 Logx 实物')
        version = response.split()[1]
        probe.unlink()
        return directory, version, p.sha(raw), fixture(directory, version, raw)

    old, before, old_hash, _ = prepare('旧版', previous)
    new, after, new_hash, archive = prepare('新版', current)
    check(tuple(map(int, before.split('.'))) < tuple(map(int, after.split('.'))), '需要从旧到新两个不同版本')
    installer(old, 'install')
    verify(before, old_hash)
    baseline = tree(target)
    damaged = tmp/'损坏'
    damaged.mkdir()
    (damaged/archive.name).write_bytes(b'broken zip')
    installer(new, 'update', 'SHA256', damaged)
    check(tree(target) == baseline, '升级失败后未完整保留旧版')
    verify(before, old_hash)
    installer(new, 'update')
    verify(after, new_hash)
    expected = tree(target)

    personal = target/'用户文件.txt'
    personal.write_bytes(b'private')
    installer(new, 'uninstall', '安装内容已改变' if WIN else '安装文件已变化')
    check(personal.read_bytes() == b'private', '拒绝卸载后用户文件变更')
    personal.unlink()
    check(tree(target) == expected, '拒绝卸载后安装发生变化')
    if WIN:
        stamp = target/'.xutils-install.json'
        original = stamp.read_bytes()
        stamp.unlink()
        installer(new, 'uninstall', '拒绝接管已有目录')
        check(not stamp.exists(), '不应接管无标记目录')
        stamp.write_bytes(original)
    else:
        link.unlink()
        link.symlink_to(sibling)
        installer(new, 'uninstall', '命令链接不匹配')
        check(link.readlink() == sibling, '错误接管其他命令链接')
        link.unlink()
        link.symlink_to(exe)
    check(tree(target) == expected, '错误接管其他安装')
    installer(new, 'uninstall')
    check(not link.is_symlink() and not link.exists() and list(root.iterdir()) == [sibling]
          and sibling.read_bytes() == b'keep' and not (home/'gh-called').exists(), '卸载残留、误删或调用下载')
    return dict(platform=p.SYSTEM, previous=before, current=after, previousSha256=old_hash,
                currentSha256=new_hash, ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('previous', type=Path, help='将执行的旧版 Logx 本机程序')
    parser.add_argument('current', type=Path, help='将执行的新版 Logx 本机程序')
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix='xutils-offline-') as tmp:
        report = lifecycle(Path(tmp).resolve(), args.previous, args.current)
    print(json.dumps(report))


if __name__ == '__main__':
    main()
