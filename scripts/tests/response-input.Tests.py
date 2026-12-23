"""对指定Native AOT候选做响应文件边界与旧/新差分；只写全新私有验收目录。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import queue
import re
import subprocess
import sys
import threading

TOOLS = ('gitrecent', 'gitwhy', 'jsoncheck', 'kvx', 'newerx', 'runx')


def verify_expansion(args, fixtures, run, passed, suffix):
    """七款工具的实物边界。保留旧的打开器探针与逐字节差分模式。"""
    tools = ('diffline', *TOOLS)
    hashes = []

    def write(name, content):
        (fixtures / name).write_bytes(content)

    write('version.rsp', b'--version\n')
    write('中文 空格.rsp', '# 注释\r\n--version\r\n'.encode('utf-16'))
    write('nested.rsp', '\ufeff@"中文 空格.rsp"\n'.encode())
    write('cycle.rsp', b'@./cycle.rsp\n')
    write('bad.rsp', b'--unknown-option\n')
    write('args.rsp', b'# empty\n')
    write('empty.rsp', b'')
    write('regular', b'unrelated')
    write('exact.rsp', b'@empty.rsp\n' * 4095 + b'--version\n')
    write('over.rsp', b'@empty.rsp\n' * 4096)
    write('tokens.rsp', b'x ' * 65537)
    write('comment.rsp', b'#' + b' ' * (4 * 1024 * 1024 - 1))
    write('large.rsp', b'#' + b' ' * (8 * 1024 * 1024))
    write('repeat.rsp', b'@comment.rsp\n@comment.rsp\n')
    write('double.rsp', b'@empty.rsp\n' * 1023)
    write('again.rsp', b'@double.rsp\n' * 4)
    if os.name != 'nt':
        (fixtures / 'real/sub').mkdir(parents=True)
        os.symlink('real/sub', fixtures / 'jump')
        os.symlink('version.rsp', fixtures / 'alias.rsp')
        write('real/args.rsp', b'--version\n')
        write('parent.rsp', b'@args.rsp\n@jump/../args.rsp\n')
        os.mkfifo(fixtures / 'fifo.rsp')
        os.symlink('fifo.rsp', fixtures / 'fifo-link.rsp')

    for tool in tools:
        old, new = (folder.resolve() / (tool + suffix) for folder in (args.baseline, args.candidate))
        hashes.append(dict(tool=tool, baseline=hashlib.sha256(old.read_bytes()).hexdigest(),
                           candidate=hashlib.sha256(new.read_bytes()).hexdigest()))
        versions = []
        for binary in (old, new):
            code, stdout, stderr = run([binary, '--version'])
            assert code == 0 and not stderr and stdout.startswith(tool.encode() + b' '), (binary, code, stdout, stderr)
            version = stdout.split()[1]
            assert re.fullmatch(rb'\d+\.\d+\.\d+', version)
            versions.append(version)
        previous, current = versions

        def expect_version(token):
            code, stdout, stderr = run([new, token])
            assert code == 0 and stdout.strip() == tool.encode() + b' ' + current and not stderr, (tool, token, code)
            passed(f'{tool}/{token} 展开后显示本程序版本')

        def expect_usage(label, argv, reason):
            code, stdout, stderr = run([new, '--json', *argv])
            assert code == 2, (tool, label, code)
            if tool in ('runx', 'gitwhy'):
                assert not stdout and reason.encode() in stderr, (tool, label, stdout, stderr)
            else:
                obj = json.loads(stdout)
                assert not stderr and obj['tool'] == tool and obj['version'].encode() == current, (tool, label, obj)
                assert obj['ok'] is False and obj['result'] is None and obj['error']['code'] == 'usage', obj
                assert reason in obj['error']['message'], (tool, label, obj)
            passed(f'{tool}/{label} 退出 2 并保留本工具错误轨道')

        for token in ('@version.rsp', '@nested.rsp', '@exact.rsp'):
            expect_version(token)
        for token in ('@cycle.rsp', '@missing.rsp', '@bad.rsp', '@.', '@nested.rsp'):
            left, right = (run([binary, '--json', token]) for binary in (old, new))
            # 仅允许显式版本字段和短版本行变化，不替换诊断或一般文本中的数字。
            normalized = left[1].replace(b'"version":"' + previous + b'"', b'"version":"' + current + b'"')
            if normalized.strip() == tool.encode() + b' ' + previous:
                normalized = normalized.replace(previous, current)
            assert (left[0], normalized, left[2]) == right, (tool, token, left, right)
            assert right[0] == (0 if token == '@nested.rsp' else 2)
            passed(f'{tool}/{token} 仅允许版本变化')
        expect_usage('累计引用', ['@over.rsp'], '4096')
        expect_usage('多层无环引用', ['@again.rsp'], '4096')
        expect_usage('累计分词', ['@tokens.rsp'], '65536')
        expect_usage('单文件字节', ['@large.rsp'], '8 MiB')
        expect_usage('嵌套缓存字节', ['@repeat.rsp'], '8 MiB')
        expect_usage('顶层缓存字节', ['@comment.rsp'] * 3, '8 MiB')
        if os.name != 'nt':
            for token in ('@jump/../args.rsp', '@parent.rsp', '@alias.rsp'):
                expect_version(token)
            for token in ('@regular/../version.rsp', '@version.rsp/.'):
                expect_usage(token, [token], '无法读取')
            for token in ('@fifo.rsp', '@fifo-link.rsp'):
                code, stdout, stderr = run([new, token])
                assert code == 2 and not stdout and stderr, (tool, token, code)
                passed(f'{tool}/{token} 无写端有界拒绝')
    code, stdout, stderr = run([args.candidate.resolve() / ('runx' + suffix), '--dry-run', '--json',
                                '--', 'unstarted', '@missing.rsp'])
    assert code == 0 and not stderr and json.loads(stdout)['result']['argv'] == ['unstarted', '@missing.rsp']
    passed('Runx 子命令的字面 @ 保持原样')
    code, stdout, stderr = run([args.candidate.resolve() / ('runx' + suffix), '--out', 'record',
                                '@again.rsp', '--', sys.executable, '-B', '-c',
                                "from pathlib import Path; Path('started').touch()"])
    assert code == 2 and not stdout and b'4096' in stderr
    assert not (fixtures / 'record').exists() and not (fixtures / 'started').exists()
    passed('Runx 展开失败不建记录目录也不启动程序')
    return hashes


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--probe', type=Path)
    p.add_argument('--expansion', action='store_true', help='七工具响应文件展开和预算，独立于打开器探针')
    p.add_argument('--baseline', type=Path, required=True)
    p.add_argument('--candidate', type=Path, required=True)
    p.add_argument('--run', type=Path, required=True)
    p.add_argument('--sha', required=True)
    a = p.parse_args()
    if a.expansion == bool(a.probe):
        p.error('请指定 --probe 或 --expansion 其中一项。')
    root = a.run.resolve()
    root.mkdir(parents=True, exist_ok=False)
    fixtures = root / 'fixtures'
    fixtures.mkdir()
    logs = root / 'commands'
    logs.mkdir()
    records, checks = [], []
    env = dict(os.environ, NO_COLOR='1')
    env.pop('DOTNET_SYSTEM_IO_DISABLEFILELOCKING', None)
    suffix = '.exe' if os.name == 'nt' else ''

    def save():
        (root / 'report.json').write_text(json.dumps(dict(sha=a.sha, platform=os.name, passed=len(checks), checks=checks,
            commands=records, complete=False), ensure_ascii=False, indent=2), encoding='utf-8')

    def record(cmd, rc, out, err, extra=None):
        number = len(records)
        prefix = logs / str(number)
        prefix.with_suffix('.stdout').write_bytes(out)
        prefix.with_suffix('.stderr').write_bytes(err)
        records.append(dict(command=cmd, cwd=str(fixtures), exitCode=rc,
            stdout=f'commands/{number}.stdout', stderr=f'commands/{number}.stderr', **(extra or {})))
        save()

    def run(cmd, extra=None):
        child_env = dict(env)
        child_env.update(extra or {})
        try:
            result = subprocess.run(list(map(str, cmd)), cwd=fixtures, env=child_env, capture_output=True, timeout=15)
        except subprocess.TimeoutExpired as exc:
            record(list(map(str, cmd)), 124, exc.stdout or b'', exc.stderr or b'')
            raise AssertionError(f'子进程超时，不算通过：{cmd}') from exc
        record(list(map(str, cmd)), result.returncode, result.stdout, result.stderr, {'environmentOverrides': extra or {}})
        return result.returncode, result.stdout, result.stderr

    def passed(name):
        checks.append(name)
        save()

    if a.expansion:
        hashes = verify_expansion(a, fixtures, run, passed, suffix)
        report = json.loads((root / 'report.json').read_text(encoding='utf-8'))
        report.update(complete=True, artifacts=hashes)
        (root / 'report.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
        print(json.dumps(dict(passed=len(checks), commands=len(records), complete=True), ensure_ascii=False))
        return

    probe = str(a.probe.resolve())

    def ready(mode, path):
        cmd = [probe, mode, str(path)]
        child = subprocess.Popen(cmd, cwd=fixtures, env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        q = queue.Queue()
        threading.Thread(target=lambda: q.put(child.stdout.readline()), daemon=True).start()
        try:
            line = q.get(timeout=15)
            assert line.strip() == b'READY', (cmd, line)
        except BaseException:
            child.kill()
            out, err = child.communicate()
            record(cmd, child.returncode, out, err)
            raise
        return child, cmd, line

    def finish(held):
        child, cmd, line = held
        try:
            out, err = child.communicate(b'\n', timeout=15)
        except subprocess.TimeoutExpired:
            child.kill()
            out, err = child.communicate()
            record(cmd, 124, line + out, err)
            raise AssertionError('持有句柄子进程未退出')
        record(cmd, child.returncode, line + out, err)
        assert child.returncode == 0 and not err, (cmd, child.returncode, err)
        return out.strip()

    ordinary = fixtures / '中文 空格.rsp'
    content = b'\xef\xbb\xbf--version\r\n'
    ordinary.write_bytes(content)
    assert run([probe, 'read', ordinary]) == (0, content.hex().upper().encode() + os.linesep.encode(), b'')
    passed('普通文件、Unicode路径、BOM原始字节')
    empty = fixtures / 'empty.rsp'
    empty.write_bytes(b'')
    assert run([probe, 'read', empty])[0] == 0
    passed('空文件')
    assert run([probe, 'read', fixtures / 'missing'])[0] == 3
    passed('缺失文件保持IO失败')
    assert run([probe, 'read', fixtures])[0] == (5 if os.name == 'nt' else 2)
    passed('目录拒绝与平台原异常保持')
    device = 'NUL' if os.name == 'nt' else '/dev/null'
    assert run([probe, 'read', device])[0] == 2
    passed('设备拒绝且保留工厂异常')
    leaked = run([probe, 'leaks', device])
    assert leaked[0] == 0
    before, after = map(int, leaked[1].strip().split(b':'))
    assert after <= before + 2
    passed('2048次工厂抛错不泄漏句柄')
    link = fixtures / 'linked.rsp'
    os.symlink(ordinary, link)
    assert run([probe, 'read', link])[1] == content.hex().upper().encode() + os.linesep.encode()
    passed('合法符号链接仍可读取')
    held = ready('exclusive', ordinary)
    try:
        assert run([probe, 'read', ordinary])[0] == 3
        passed('独占冲突拒绝')
        if os.name != 'nt':
            for switch in ('1', 'true', 'TrUe'):
                assert run([probe, 'read', ordinary], {'DOTNET_SYSTEM_IO_DISABLEFILELOCKING': switch})[0] == 0
            for switch in ('0', 'false', 'yes'):
                assert run([probe, 'read', ordinary], {'DOTNET_SYSTEM_IO_DISABLEFILELOCKING': switch})[0] == 3
            passed('禁锁开关的原值域')
    finally:
        finish(held)
    assert run([probe, 'read', ordinary])[0] == 0
    passed('持有者退出后恢复读取')
    held = ready('hold', ordinary)
    try:
        assert run([probe, 'read', ordinary])[0] == 0
        replacement = fixtures / 'replacement'
        replacement.write_bytes(b'new')
        if os.name == 'nt':
            try:
                os.replace(replacement, ordinary)
            except PermissionError:
                pass
            else:
                raise AssertionError('Windows共享读句柄应阻止替换')
        else:
            os.replace(replacement, ordinary)
    finally:
        original_read = finish(held)
    assert original_read == content.hex().upper().encode()
    ordinary.write_bytes(content)
    passed('同句柄身份与共享读兼容')

    fifo = None
    if os.name != 'nt':
        fifo = fixtures / 'fifo.rsp'
        os.mkfifo(fifo)
        assert run([probe, 'read', fifo])[0] == 2
        fifo_link = fixtures / 'fifo-link.rsp'
        os.symlink(fifo, fifo_link)
        assert run([probe, 'read', fifo_link])[0] == 2
        passed('无写端FIFO及其链接非阻塞拒绝')
        denied = fixtures / 'denied.rsp'
        denied.write_bytes(content)
        denied.chmod(0)
        try:
            assert run([probe, 'read', denied])[0] == 3
        finally:
            denied.chmod(0o600)
        passed('无权限路径保持IO失败')
        # 子进程内同时反复打开；路径在普通文件和FIFO之间原子替换。
        race = fixtures / 'race.rsp'
        os.symlink(ordinary, race)
        stop = threading.Event()
        errors = []
        def swap():
            try:
                while not stop.is_set():
                    for target in (ordinary, fifo):
                        tmp = fixtures / 'race-next'
                        os.symlink(target, tmp)
                        os.replace(tmp, race)
            except BaseException as exc:
                errors.append(repr(exc))
        worker = threading.Thread(target=swap)
        worker.start()
        observed = set()
        try:
            for _ in range(64):
                result = run([probe, 'read', race])
                assert result[0] in (0, 2), result
                if result[0] == 0:
                    assert result[1].strip() == content.hex().upper().encode()
                observed.add(result[0])
        finally:
            stop.set()
            worker.join(timeout=5)
        assert not worker.is_alive() and not errors and observed == {0, 2}, (errors, observed)
        passed('普通文件/FIFO链接竞态实测双分支且有界')

    (fixtures / 'version.rsp').write_text('--version\n', encoding='utf-8')
    (fixtures / 'utf16.rsp').write_text('--version\n', encoding='utf-16')
    (fixtures / 'help.rsp').write_text('# 注释\n--help\n', encoding='utf-8-sig')
    (fixtures / 'outer.rsp').write_text('@"help.rsp"\n', encoding='utf-8')
    (fixtures / 'self.rsp').write_text('@self.rsp\n', encoding='utf-8')
    (fixtures / 'bad.rsp').write_text('--不存在的选项\n', encoding='utf-8')
    (fixtures / 'separator.rsp').write_text('--\n@missing.rsp\n', encoding='utf-8')
    cases = [('version', ['@version.rsp'], 0), ('utf16', ['@utf16.rsp'], 0),
             ('help', ['@help.rsp'], 0), ('nested', ['@outer.rsp'], 0),
             ('missing', ['--json', '@missing.rsp'], 2), ('directory', ['--json', '@' + str(fixtures)], 2),
             ('cycle', ['--json', '@self.rsp'], 2), ('bad', ['--json', '@bad.rsp'], 2),
             ('device', ['--json', '@' + device], 2), ('separator', ['@separator.rsp'], None),
             ('link', ['@linked.rsp'], 0), ('raw', ['@bad.rsp'], 2)]
    if fifo:
        cases.append(('fifo', ['--json', '@fifo.rsp'], 2))
    hashes = []
    for tool in TOOLS:
        old, new = a.baseline.resolve() / (tool + suffix), a.candidate.resolve() / (tool + suffix)
        hashes.append(dict(tool=tool, baseline=hashlib.sha256(old.read_bytes()).hexdigest(), candidate=hashlib.sha256(new.read_bytes()).hexdigest()))
        for name, args, expected in cases:
            left, right = run([old, *args]), run([new, *args])
            assert left == right, (tool, name, left, right)
            if expected is not None:
                assert right[0] == expected, (tool, name, right)
            passed(f'{tool}/{name}:退出码与双流逐字节相同')
    report = json.loads((root / 'report.json').read_text(encoding='utf-8'))
    report.update(complete=True, artifacts=hashes, probeSha256=hashlib.sha256(a.probe.read_bytes()).hexdigest())
    (root / 'report.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps(dict(passed=len(checks), commands=len(records), complete=True), ensure_ascii=False))


if __name__ == '__main__':
    main()
