"""Runx 写入安全实物验收；只用私有合成文件，保留保护字节、双流与退出码。"""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import threading
import time

p = argparse.ArgumentParser()
p.add_argument('executable', type=Path)
p.add_argument('--fixtures', type=Path, required=True)
p.add_argument('--report', type=Path, required=True)
p.add_argument('--expect-vulnerable', action='store_true')
p.add_argument('--iterations', type=int, default=80)
a = p.parse_args()
exe = a.executable.resolve()
root = a.fixtures.resolve()
root.mkdir(parents=True, exist_ok=False)
protected = b'F13-PROTECTED\x00\xff\r\n'
rows = []


def invoke(name, directory, command=None, acceptable=(0,)):
    command = command or [sys.executable, '-c', 'pass']
    argv = [str(exe), '--json', '--out', str(directory), '--', *command]
    r = subprocess.run(argv, capture_output=True, timeout=10)
    obj = json.loads(r.stdout)
    rows.append(dict(name=name, argv=argv, exit=r.returncode,
                     stdout_base64=base64.b64encode(r.stdout).decode(),
                     stderr_base64=base64.b64encode(r.stderr).decode(),
                     passed=r.returncode in acceptable and obj['ok'] == (r.returncode == 0)))
    return r


for stream in ['stdout', 'stderr', 'run.json', *([] if a.expect_vulnerable else ['.runx-incomplete'])]:
    for kind in ['symlink', 'hardlink', 'dangling']:
        d = root / (stream.replace('.', '-') + '-' + kind)
        out = d / 'out'
        out.mkdir(parents=True)
        victim = d / 'victim'
        if kind != 'dangling':
            victim.write_bytes(protected)
        item = out / stream
        if kind == 'hardlink':
            os.link(victim, item)
        else:
            item.symlink_to(victim)
            # Windows 读回的绝对链接可能带设备前缀。比较原始链接文本，断链也适用。
            original_target = os.readlink(item)
        result = invoke(kind + '-' + stream, out, acceptable=(0,) if a.expect_vulnerable else (3,))
        preserved = not victim.exists() if kind == 'dangling' else victim.read_bytes() == protected
        expected = not preserved if a.expect_vulnerable and stream != 'run.json' else preserved
        rows[-1].update(passed=rows[-1]['passed'] and expected, victim_preserved=preserved,
                        victim_sha256=hashlib.sha256(victim.read_bytes()).hexdigest() if victim.exists() else None)
        if not a.expect_vulnerable:
            rows[-1]['passed'] &= json.loads(result.stdout)['error']['code'] == 'invalid_out'
            rows[-1]['passed'] &= list(out.iterdir()) == [item]
            rows[-1]['passed'] &= item.samefile(victim) if kind == 'hardlink' else item.is_symlink() and os.readlink(item) == original_target

if not a.expect_vulnerable:
    for nested in [False, True]:
        d = root / ('directory-parent' if nested else 'directory-leaf')
        d.mkdir()
        victim = d / 'victim'
        victim.mkdir()
        (victim / 'protected').write_bytes(protected)
        link = d / 'link'
        link.symlink_to(victim, target_is_directory=True)
        invoke('拒绝目录链接-' + str(nested), link / 'new' if nested else link, acceptable=(3,))
        rows[-1]['passed'] &= list(victim.iterdir()) == [victim / 'protected'] and (victim / 'protected').read_bytes() == protected

    if os.name == 'nt':
        d = root / 'directory-junction'
        victim = d / 'victim'
        victim.mkdir(parents=True)
        (victim / 'protected').write_bytes(protected)
        link = d / 'junction'
        subprocess.run('cmd.exe /d /v:off /c mklink /J "%RUNX_JUNCTION_LINK%" "%RUNX_JUNCTION_TARGET%"',
                       env={**os.environ, 'RUNX_JUNCTION_LINK': str(link), 'RUNX_JUNCTION_TARGET': str(victim)},
                       capture_output=True, check=True)
        result = invoke('拒绝目录junction', link / 'new', acceptable=(3,))
        rows[-1]['passed'] &= json.loads(result.stdout)['error']['code'] == 'invalid_out'
        rows[-1]['passed'] &= list(victim.iterdir()) == [victim / 'protected'] and (victim / 'protected').read_bytes() == protected

    d = root / 'parent-step'
    (d / 'real/sub').mkdir(parents=True)
    (d / 'jump').symlink_to('real/sub', target_is_directory=True)
    (d / 'file').write_bytes(protected)
    for target in [d / 'out', d / 'real/out']:
        target.mkdir()
        (target / 'stdout').write_bytes(protected)
    for part in ['jump', 'file', 'missing']:
        marker = d / 'started'
        command = [sys.executable, '-I', '-c', 'import pathlib,sys; pathlib.Path(sys.argv[1]).touch()', str(marker)]
        result = invoke('上级段之前检查-' + part, d / part / '..' / 'out', command, acceptable=(3,))
        rows[-1]['passed'] &= json.loads(result.stdout)['error']['code'] == 'invalid_out' and not marker.exists()
        rows[-1]['passed'] &= not (d / 'missing').exists() and (d / 'jump').is_symlink()
        for target in [d / 'out', d / 'real/out']:
            rows[-1]['passed'] &= list(target.iterdir()) == [target / 'stdout'] and (target / 'stdout').read_bytes() == protected

    for stream in ['stdout', 'stderr', 'run.json']:
        out = root / ('directory-item-' + stream.replace('.', '-'))
        (out / stream).mkdir(parents=True)
        victim = out / stream / 'protected'
        victim.write_bytes(protected)
        marker = out / 'spawned'
        result = invoke('保留同名目录-' + stream, out,
               [sys.executable, '-c', 'import pathlib,sys;pathlib.Path(sys.argv[1]).touch()', str(marker)],
               acceptable=(3,))
        obj = json.loads(result.stdout)
        rows[-1]['passed'] &= obj['error']['code'] == 'invalid_out' and obj['result'] is None
        rows[-1]['passed'] &= victim.read_bytes() == protected and list(out.iterdir()) == [out / stream]
        rows[-1]['passed'] &= not marker.exists()

    # 已固定目录在执行期间被替换；Unix仍向旧句柄写，Windows须阻止目录重命名。
    d = root / 'directory-race'
    out = d / 'out'
    moved = d / 'moved'
    victim = d / 'victim'
    victim.mkdir(parents=True)
    (victim / 'protected').write_bytes(protected)
    ready = d / 'ready'
    command = [sys.executable, '-c', 'import pathlib,sys,time;pathlib.Path(sys.argv[1]).touch();time.sleep(.8);print("capture")', str(ready)]
    q = subprocess.Popen([str(exe), '--json', '--out', str(out), '--', *command], stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    deadline = time.monotonic() + 5
    while not ready.exists() and time.monotonic() < deadline:
        time.sleep(.01)
    assert ready.exists(), '子进程未到达目录竞争同步点'
    renamed = False
    try:
        out.rename(moved)
        renamed = True
        out.symlink_to(victim, target_is_directory=True)
    except PermissionError:
        pass
    stdout, stderr = q.communicate(timeout=8)
    actual = moved if renamed else out
    rows.append(dict(name='执行期间目录切换', exit=q.returncode, directory_renamed=renamed,
                     stdout_base64=base64.b64encode(stdout).decode(), stderr_base64=base64.b64encode(stderr).decode(),
                     passed=q.returncode == 0 and (actual / 'stdout').read_bytes().strip() == b'capture'
                     and (actual / 'run.json').is_file() and list(victim.iterdir()) == [victim / 'protected']
                     and (victim / 'protected').read_bytes() == protected and renamed == (os.name != 'nt')))

    # 竞争只交换最终目录项；任何时刻都不得向旁侧链接目标写入。
    out = root / 'final-item-race'
    out.mkdir()
    victim = root / 'race-victim'
    victim.write_bytes(protected)
    stop = threading.Event()
    errors = []

    def swap():
        while not stop.is_set():
            for name in ['stdout', 'stderr', 'run.json']:
                slot = out / (name + '.swap')
                try:
                    if os.path.lexists(slot):
                        slot.unlink()
                    slot.symlink_to(victim)
                    os.replace(slot, out / name)
                except (PermissionError, FileNotFoundError):
                    pass
                except OSError as error:
                    errors.append(str(error))
                    stop.set()

    worker = threading.Thread(target=swap)
    worker.start()
    try:
        for i in range(a.iterations):
            invoke('最终项竞争-' + str(i), out, acceptable=(0, 1, 3, 5))
            rows[-1]['passed'] &= victim.read_bytes() == protected
    finally:
        stop.set()
        worker.join()
    rows.append(dict(name='竞争保护与线程收尾', passed=not errors and victim.read_bytes() == protected, errors=errors))

    if os.name != 'nt':
        import resource
        import signal
        # RLIMIT_FSIZE仅施加于本次子进程，真实触发捕获写失败，不修改系统限额。
        for name, cap, size, tee in [('write-fault', 4096, 100000, False),
                                     ('flush-fault', 1024, 2048, False),
                                     ('tee-write-fault', 4096, 100000, True)]:
            out = root / name
            def limit_file():
                resource.setrlimit(resource.RLIMIT_FSIZE, (cap, cap))
                signal.signal(signal.SIGXFSZ, signal.SIG_IGN)
            r = subprocess.run([str(exe), '--json', '--out', str(out), *(['--tee'] if tee else []),
                                '--', sys.executable, '-c', f'import os;os.write(1,b"X"*{size})'],
                               capture_output=True, timeout=10, preexec_fn=limit_file)
            try:
                obj = json.loads(r.stdout)
            except ValueError:
                obj = None
            rows.append(dict(name='真实文件大小限额故障-' + name, exit=r.returncode,
                             stdout_base64=base64.b64encode(r.stdout).decode(), stderr_base64=base64.b64encode(r.stderr).decode(),
                             passed=r.returncode == 1 and isinstance(obj, dict)
                             and obj.get('error', {}).get('code') == 'output_io'
                             and '捕获' in obj['error']['message'] and '命令已启动' in obj['error']['message']
                             and 'result' in obj and obj['result'] is None
                             and (out / '.runx-incomplete').is_file() and not (out / 'run.json').exists() and not list(out.glob('.runx-*.tmp'))))
        out = root / 'record-publish-fault'
        out.mkdir()
        def limit_record():
            resource.setrlimit(resource.RLIMIT_FSIZE, (128, 128))
            signal.signal(signal.SIGXFSZ, signal.SIG_IGN)
        r = subprocess.run([str(exe), '--json', '--out', str(out), '--', sys.executable, '-c', 'pass'],
                           capture_output=True, timeout=10, preexec_fn=limit_record)
        try:
            obj = json.loads(r.stdout)
        except ValueError:
            obj = None
        rows.append(dict(name='真实记录发布限额故障保留未完成标记', exit=r.returncode,
                         stdout_base64=base64.b64encode(r.stdout).decode(), stderr_base64=base64.b64encode(r.stderr).decode(),
                         passed=r.returncode == 3 and isinstance(obj, dict)
                         and obj.get('error', {}).get('code') == 'invalid_out'
                         and '发布' in obj['error']['message'] and '命令已启动' in obj['error']['message']
                         and 'result' in obj and obj['result'] is None
                         and (out / '.runx-incomplete').is_file() and not (out / 'run.json').exists()
                         and not list(out.glob('.runx-*.tmp'))))

report = dict(executable=str(exe), sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),
              expected_vulnerable=a.expect_vulnerable, records=rows,
              passed=sum(bool(row['passed']) for row in rows), failed=sum(not row['passed'] for row in rows))
a.report.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps(dict(passed=report['passed'], failed=report['failed'])))
sys.exit(int(bool(report['failed'])))
