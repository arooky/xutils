"""Kvx最终AOT的资源、原始stdin及真实Unix终端验收；只创建任务夹具。"""
import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import subprocess
import threading
import time

p = argparse.ArgumentParser()
p.add_argument('exe')
p.add_argument('root')
p.add_argument('report')
a = p.parse_args()
exe = str(Path(a.exe).resolve())
root = Path(a.root).resolve()
root.mkdir(parents=True, exist_ok=False)
rows = []


def record(name, c, code, check=lambda v: True, diagnostic=False):
    out, err = c.stdout.decode('utf8'), c.stderr.decode('utf8')
    try:
        value = json.loads(out) if out else {}
        passed = c.returncode == code and check(value)
        passed = passed and (out == '' and err == 'kvx: 标准流读写失败。\n' if diagnostic else err == '')
        rows.append(dict(name=name, exit=c.returncode, stdout=out, stderr=err, passed=passed))
    except Exception as error:
        rows.append(dict(name=name, exit=c.returncode, stdout=out, stderr=err, passed=False, error=repr(error)))


def run(name, args, code=0, check=lambda v: True, data=b'', stdin=None, diagnostic=False):
    try:
        c = subprocess.run([exe, '--json', *args], cwd=root, input=None if stdin else data,
                           stdin=stdin, capture_output=True, timeout=12)
        record(name, c, code, check, diagnostic)
    except Exception as error:
        rows.append(dict(name=name, passed=False, error=repr(error)))


def failure(code):
    return lambda v: v['result'] is None and v['error']['code'] == code


try:
    for n in (64, 65):
        body = ''.join('  ' * i + 'level:\n' for i in range(n - 1)) + '  ' * (n - 1) + 'leaf: value\n'
        (root / f'depth{n}.yaml').write_text(body, encoding='utf8')
        run('YAML深度' + str(n), ['inspect', '--format', 'yaml', f'depth{n}.yaml'],
            0 if n == 64 else 3, (lambda v: v['result']['count'] == 1) if n == 64 else failure('invalid_line'))
    for n in (100000, 100001):
        (root / 'leaves.yaml').write_text(''.join(f'k{i}: 合成秘密\n' for i in range(n)), encoding='utf8')
        run('YAML叶预算' + str(n), ['get', '--format', 'yaml', 'leaves.yaml', 'k0'],
            0 if n == 100000 else 3,
            (lambda v: v['result']['value'] == '合成秘密') if n == 100000
            else lambda v: failure('invalid_line')(v) and '合成秘密' not in json.dumps(v, ensure_ascii=False))
    (root / 'regular.env').write_text('NAME=regular\n', encoding='utf8')
    if os.name == 'nt':
        k = ctypes.WinDLL('kernel32', use_last_error=True)
        k.CreateFileW.argtypes = [ctypes.c_wchar_p, ctypes.c_ulong, ctypes.c_ulong, ctypes.c_void_p,
                                 ctypes.c_ulong, ctypes.c_ulong, ctypes.c_void_p]
        k.CreateFileW.restype = ctypes.c_void_p
        k.CloseHandle.argtypes = [ctypes.c_void_p]
        h = k.CreateFileW(str(root / 'regular.env'), 0x80000000, 0, None, 3, 0, None)
        assert h not in (None, ctypes.c_void_p(-1).value)
        try:
            # 既有文件读取IOException统一映射permission_denied/5；不是语法错误。
            run('排他共享锁', ['inspect', 'regular.env'], 5, failure('permission_denied'))
        finally:
            k.CloseHandle(h)
        run('解除共享锁可读', ['get', 'regular.env', 'NAME'], 0, lambda v: v['result']['value'] == 'regular')
        slot = root / 'slot.env'
        slot.write_text('NAME=regular\n')
        stop = threading.Event()

        def flip():
            while not stop.is_set():
                try:
                    if slot.is_dir():
                        slot.rmdir()
                    else:
                        slot.unlink(missing_ok=True)
                    slot.mkdir()
                    slot.rmdir()
                    slot.write_text('NAME=regular\n')
                except OSError:
                    pass

        t = threading.Thread(target=flip)
        t.start()
        try:
            # Windows跨文件/目录类型无原子交换API；明确记录rename缺口，不冒充Linux原子链接门禁。
            for i in range(120):
                c = subprocess.run([exe, '--json', 'inspect', str(slot)], capture_output=True, timeout=2)
                record('Windows文件目录切换' + str(i), c, c.returncode,
                       lambda v: c.returncode in (0, 3, 4, 5) and (c.returncode == 0 or v['result'] is None))
        finally:
            stop.set()
            t.join()
    else:
        import fcntl
        import pty
        import termios
        with (root / 'regular.env').open('rb') as f:
            fcntl.flock(f, fcntl.LOCK_EX | fcntl.LOCK_NB)
            run('排他flock', ['inspect', 'regular.env'], 5, failure('permission_denied'))
        run('解除flock可读', ['get', 'regular.env', 'NAME'], 0, lambda v: v['result']['value'] == 'regular')
        for name, payload, code, check in (
            ('UnixTTY严格字节', b'NAME=\xff\n', 3, failure('invalid_encoding')),
            ('UnixTTY中文有效输入', 'NAME=中文😀\n'.encode(), 0, lambda v: v['result']['entries'][0]['value'] == '中文😀'),
        ):
            master, slave = pty.openpty()
            attrs = termios.tcgetattr(slave)
            attrs[3] &= ~termios.ECHO
            termios.tcsetattr(slave, termios.TCSANOW, attrs)
            c = subprocess.Popen([exe, '--json', '--reveal', 'inspect', '-'], cwd=root, stdin=slave,
                                 stdout=subprocess.PIPE, stderr=subprocess.PIPE)
            try:
                # 等待进程初始化再交付数据和EOF，禁止依赖启动前输入竞态。
                time.sleep(0.1)
                initialized = termios.tcgetattr(slave)
                os.write(master, payload)
                time.sleep(0.1)
                reading = termios.tcgetattr(slave)
                os.write(master, b'\x04')
                out, err = c.communicate(timeout=5)
                result = subprocess.CompletedProcess(c.args, c.returncode, out, err)
                record(name, result, code, check)
                rows.append(dict(name=name + '保持宿主模式', passed=attrs == initialized == reading == termios.tcgetattr(slave),
                                 initial=attrs, initialized=initialized, reading=reading))
            except Exception as error:
                rows.append(dict(name=name, passed=False, error=repr(error)))
            finally:
                if c.poll() is None:
                    c.kill()
                    c.communicate()
                os.close(master)
                os.close(slave)
        # 装配后真实TTY读取失败须为命令级io_error，区别于下面的装配失败。
        master, slave = pty.openpty()
        c = subprocess.Popen([exe, '--json', '--reveal', 'inspect', '-'], cwd=root, stdin=slave,
                             stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        try:
            time.sleep(0.2)
            os.close(master)
            out, err = c.communicate(timeout=5)
            record('UnixTTY断开读取', subprocess.CompletedProcess(c.args, c.returncode, out, err),
                   1, failure('io_error'))
        except Exception as error:
            rows.append(dict(name='UnixTTY断开读取', passed=False, error=repr(error)))
        finally:
            if c.poll() is None:
                c.kill()
                c.communicate()
            os.close(slave)
    fd = os.open(root / 'unreadable', os.O_WRONLY | os.O_CREAT, 0o600)
    with os.fdopen(fd, 'wb') as f:
        # Console.In初始化可在标准流装配阶段拒绝不可读句柄；须固定诊断，无栈/秘密泄漏。
        run('不可读stdin句柄', ['inspect', '-'], 1, lambda v: True, stdin=f, diagnostic=True)
finally:
    r = dict(executable=exe, sha256=hashlib.sha256(Path(exe).read_bytes()).hexdigest(),
             cwd=str(root), records=rows, passed=sum(x['passed'] for x in rows),
             failed=sum(not x['passed'] for x in rows))
    Path(a.report).write_text(json.dumps(r, ensure_ascii=False, indent=2, default=lambda v: v.hex() if isinstance(v, bytes) else str(v)), encoding='utf8')
print(r['passed'], r['failed'])
raise SystemExit(bool(r['failed']))
