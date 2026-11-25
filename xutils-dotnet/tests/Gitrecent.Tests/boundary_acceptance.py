"""实际AOT Git边界：合成配置/字节路径/原生替身/64MiB与30秒，无真实业务仓库。"""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import shutil
import signal
import subprocess
import sys
import time

p = argparse.ArgumentParser(description=__doc__)
p.add_argument('executable', type=Path)
p.add_argument('--helper', required=True, type=Path)
p.add_argument('--fixtures', required=True, type=Path)
p.add_argument('--report', required=True, type=Path)
p.add_argument('--diagnose', action='store_true')
p.add_argument('--include-timeout', action='store_true')
a = p.parse_args()
exe, helper, root = a.executable.resolve(), a.helper.resolve(), a.fixtures.resolve()
root.mkdir(parents=True, exist_ok=False)
empty = root / 'empty-git-config'; empty.write_text('', encoding='utf-8')
env = {key: os.environ[key] for key in ['PATH', 'SystemRoot', 'WINDIR', 'TEMP', 'TMP'] if key in os.environ}
env.update(HOME=str(root), USERPROFILE=str(root), XDG_CONFIG_HOME=str(root), NO_COLOR='1',
           GIT_CONFIG_GLOBAL=str(empty), GIT_CONFIG_SYSTEM=str(empty), GIT_CONFIG_NOSYSTEM='1', LC_ALL='C.UTF-8')
creation = subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0
rows, completed, unexpected = [], False, None

def save():
    a.report.write_text(json.dumps(dict(executable=str(exe), sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),
        helper=str(helper), helper_sha256=hashlib.sha256(helper.read_bytes()).hexdigest(),
        completed=completed, unexpected_failure=unexpected, include_timeout=a.include_timeout, diagnose=a.diagnose,
        records=rows, passed=sum(row['passed'] for row in rows), failed=sum(not row['passed'] for row in rows)),
        ensure_ascii=False, indent=2), encoding='utf-8')

def on_error(kind, error, trace):
    global unexpected
    unexpected = dict(type=kind.__name__, reason=str(error)); save()
    sys.__excepthook__(kind, error, trace)
sys.excepthook = on_error

def git(repo, *args, data=None):
    r = subprocess.run(['git', '-C', str(repo), *args], input=data, capture_output=True, env=env,
                       creationflags=creation, timeout=15)
    assert r.returncode == 0, (args, r.stdout, r.stderr)
    return r.stdout.decode('utf-8', 'strict').strip()

def init(name):
    repo = root / name; repo.mkdir()
    git(repo, 'init', '-q')
    git(repo, 'config', 'user.name', '合成作者')
    git(repo, 'config', 'user.email', 'probe@example.invalid')
    return repo

def query(name, args, expected, process_env=env, timeout=12):
    row = dict(name=name, args=args, expected=expected, passed=False); rows.append(row)
    start = time.monotonic()
    child = subprocess.Popen([str(exe), '--json', *args], stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=process_env, cwd=root, creationflags=creation)
    try:
        out, err = child.communicate(timeout=timeout)
        row['code'] = child.returncode
    except subprocess.TimeoutExpired:
        child.kill(); out, err = child.communicate(); row.update(code=child.returncode, timed_out=True)
    row.update(seconds=time.monotonic()-start, stdout_base64=base64.b64encode(out).decode(),
               stderr_base64=base64.b64encode(err).decode())
    try:
        value = json.loads(out.decode('utf-8', 'strict'))
        row['passed'] = child.returncode == expected and not err and not out.startswith(b'\xef\xbb\xbf')
        row['body'] = value
    except (ValueError, UnicodeError) as error:
        value = None; row['reason'] = str(error)
    save()
    return row, value

# 空树上的合成签名提交，只为了观察log.showSignature是否会启动配置指定的程序。
signed = init('signed-中文仓库')
tree = git(signed, 'mktree', data=b'')
now = int(time.time())
commit = (f'tree {tree}\nauthor Probe <probe@example.invalid> {now} +0000\n'
          f'committer Probe <probe@example.invalid> {now} +0000\n'
          'gpgsig -----BEGIN PGP SIGNATURE-----\n synthetic\n -----END PGP SIGNATURE-----\n\n合成签名主题\n').encode('utf-8')
oid = git(signed, 'hash-object', '-t', 'commit', '-w', '--stdin', data=commit)
git(signed, 'update-ref', 'refs/heads/master', oid)
git(signed, 'symbolic-ref', 'HEAD', 'refs/heads/master')
git(signed, 'config', 'log.showSignature', 'true')
git(signed, 'config', 'gpg.program', str(helper))
journal = root / 'gpg-events.jsonl'
row, value = query('固定摘要不启动配置签名程序', [str(signed)], 0,
                   {**env, 'GITRECENT_PROBE_MODE': 'gpg', 'GITRECENT_PROBE_JOURNAL': str(journal)})
row.update(external_program_invoked=journal.exists(), events=journal.read_text(encoding='utf-8') if journal.exists() else '')
row['passed'] = row['passed'] and not journal.exists() and value['result']['commit_count'] == 1
save()

if os.name == 'posix':
    invalid = init('invalid-bytes-repo')
    name = os.fsencode(invalid) + b'/\xff.txt'
    fd = os.open(name, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
    os.write(fd, b'synthetic\n'); os.close(fd)
    r = subprocess.run([b'git', b'-C', os.fsencode(invalid), b'add', b'--', b'\xff.txt'], env=env,
                       capture_output=True, timeout=15)
    assert r.returncode == 0, r.stderr
    git(invalid, '-c', 'commit.gpgsign=false', 'commit', '-q', '-m', 'raw-byte-path')
    row, value = query('非法UTF8文件名不替换后成功', [str(invalid)], 1)
    row['passed'] = row['passed'] and value['error']['code'] == 'git_failed'; save()
else:
    for name in ['bad|repo', 'NUL']:
        row, value = query('非法仓库路径-' + name, [name], 3)
        row['passed'] = row['passed'] and value['error']['code'] == 'invalid_path'; save()

valid = init('valid-replacement-character')
(valid / '中文\ufffd.txt').write_text('synthetic', encoding='utf-8')
git(valid, 'add', '--', '中文\ufffd.txt')
git(valid, '-c', 'commit.gpgsign=false', 'commit', '-q', '-m', '合法U+FFFD')
row, value = query('合法替代字符本身仍可查询', [str(valid)], 0)
row['passed'] = row['passed'] and value['result']['commits'][0]['files'] == ['中文\ufffd.txt']; save()

bin_dir = root / 'native-bin'; bin_dir.mkdir()
stub = bin_dir / ('git.exe' if os.name == 'nt' else 'git')
shutil.copy2(helper, stub)
if os.name == 'posix': stub.chmod(0o755)
stub_repo = root / 'stub-repo'; stub_repo.mkdir()
for label, args in [('普通输出', []), ('范围输出', ['--range', 'left..right'])]:
    events = root / (label + '.events.jsonl')
    child_env = {**env, 'PATH': str(bin_dir) + os.pathsep + env['PATH'],
                 'GITRECENT_PROBE_MODE': 'invalid-output', 'GITRECENT_PROBE_JOURNAL': str(events)}
    row, value = query(label + '严格UTF8', [*args, str(stub_repo), '--', '--literal path'], 1, child_env)
    trace = [json.loads(line) for line in events.read_text(encoding='utf-8').splitlines()]
    row['events'] = trace
    row['noninteractive'] = all(event['Prompt'] == '0' and event['OptionalLocks'] == '0' and event['GcmInteractive'] == 'Never' for event in trace)
    row['pathspec_exact'] = any(event['Args'][-2:] == ['--', '--literal path'] for event in trace if 'log' in event['Args'])
    row['passed'] = row['passed'] and value['error']['code'] == 'git_failed' and row['noninteractive'] and row['pathspec_exact']; save()
events = root / 'range-at-cap.events.jsonl'
row, value = query('原64MiB恰好上限仍成功', ['--range', 'left..right', str(stub_repo)], 0,
    {**env, 'PATH': str(bin_dir) + os.pathsep + env['PATH'], 'GITRECENT_PROBE_MODE': 'range-at-cap',
     'GITRECENT_PROBE_JOURNAL': str(events)}, timeout=20)
row['passed'] = row['passed'] and value['result']['commit_count'] == 1; save()
events = root / 'range-overflow.events.jsonl'
row, value = query('原64MiB合计上限不降低', ['--range', 'left..right', str(stub_repo)], 3,
    {**env, 'PATH': str(bin_dir) + os.pathsep + env['PATH'], 'GITRECENT_PROBE_MODE': 'range-overflow',
     'GITRECENT_PROBE_JOURNAL': str(events)}, timeout=20)
row['passed'] = row['passed'] and value['error']['code'] == 'range_too_large'; save()

if a.include_timeout:
    for mode in ['hang', 'pipe-hold']:
        events = root / (mode + '.events.jsonl')
        row, value = query('原30秒覆盖退出与双管道-' + mode, [str(stub_repo)], 124,
            {**env, 'PATH': str(bin_dir) + os.pathsep + env['PATH'], 'GITRECENT_PROBE_MODE': mode,
             'GITRECENT_PROBE_JOURNAL': str(events)}, timeout=36)
        records = [json.loads(line) for line in events.read_text(encoding='utf-8').splitlines()]
        row['events'] = records
        row['passed'] = row['passed'] and 28 <= row['seconds'] <= 35 and value['error']['code'] == 'timeout'
        if mode == 'hang': row['passed'] = row['passed'] and any(event['StdinFirstByte'] == -1 for event in records)
        owned = {event['Pid'] for event in records}
        def alive_owned(pid):
            if os.name == 'posix':
                try:
                    return os.readlink(f'/proc/{pid}/exe') == str(stub) and Path(f'/proc/{pid}/stat').read_text().rsplit(')', 1)[1].split()[0] != 'Z'
                except OSError: return False
            import ctypes
            from ctypes import wintypes
            k = ctypes.WinDLL('kernel32', use_last_error=True)
            k.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]; k.OpenProcess.restype = wintypes.HANDLE
            k.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
            k.QueryFullProcessImageNameW.argtypes = [wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR, ctypes.POINTER(wintypes.DWORD)]
            k.CloseHandle.argtypes = [wintypes.HANDLE]
            handle = k.OpenProcess(0x100000 | 0x1000, False, pid)
            if not handle: return False
            try:
                if k.WaitForSingleObject(handle, 0) != 258: return False
                size = wintypes.DWORD(32768); name = ctypes.create_unicode_buffer(size.value)
                if not k.QueryFullProcessImageNameW(handle, 0, name, ctypes.byref(size)): raise ctypes.WinError(ctypes.get_last_error())
                return os.path.normcase(name.value) == os.path.normcase(str(stub))
            finally: k.CloseHandle(handle)
        deadline = time.monotonic() + 3
        while time.monotonic() < deadline and any(alive_owned(pid) for pid in owned): time.sleep(.05)
        row['active_owned_before_cleanup'] = [pid for pid in owned if alive_owned(pid)]
        row['passed'] = row['passed'] and not row['active_owned_before_cleanup']
        # 失败也保留泄漏证据，之后只清理journal PID且实际镜像仍属于此夹具的进程。
        for pid in owned:
            if not alive_owned(pid): continue
            if os.name == 'nt': subprocess.run(['taskkill', '/PID', str(pid), '/T', '/F'], capture_output=True)
            else:
                try: os.kill(pid, signal.SIGKILL)
                except ProcessLookupError: pass
        save()
completed = True; save()
print(f'{sum(row["passed"] for row in rows)}通过，{sum(not row["passed"] for row in rows)}失败')
raise SystemExit(0 if a.diagnose or all(row['passed'] for row in rows) else 1)
