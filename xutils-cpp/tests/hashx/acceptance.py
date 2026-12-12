#!/usr/bin/env python3
"""hashx 用户任务、全部帮助例与有界工作区验收；仅使用自建夹具。"""
import argparse
import base64
import ctypes
import hashlib
import json
import os
from pathlib import Path
import shlex
import subprocess
import sys
import tempfile
import time

p = argparse.ArgumentParser(description=__doc__)
p.add_argument('--executable', type=Path, required=True)
p.add_argument('--repo', type=Path, required=True)
p.add_argument('--out', type=Path, required=True)
p.add_argument('--resource', action='store_true')
a = p.parse_args()
exe, repo = a.executable.resolve(), a.repo.resolve()
a.out.mkdir(parents=True, exist_ok=False)
records, groups = [], []
sha = subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=repo, text=True).strip()
version = '0.13.2'

def run(args, expected=0, body=b'', cwd=repo):
    result = subprocess.run([str(exe), *map(str, args)], input=body, cwd=cwd,
                            capture_output=True, timeout=45)
    records.append(dict(args=list(map(str, args)), cwd=str(cwd), exit=result.returncode,
                        stdin_bytes=len(body), stdout=base64.b64encode(result.stdout).decode(),
                        stderr=base64.b64encode(result.stderr).decode()))
    assert result.returncode == expected, (args, result.returncode, result.stderr[:500], result.stdout[:500])
    return result

def jr(args, expected=0, body=b'', cwd=repo):
    result = run([*args, '--json'], expected, body, cwd)
    assert not result.stderr
    data = json.loads(result.stdout)
    assert data['version'] == version and data['tool'] == 'hashx'
    assert data['ok'] == (expected == 0)
    return data

def examples():
    assert run(['--version']).stdout.decode().strip() == 'hashx ' + version
    with tempfile.TemporaryDirectory(prefix='hashx-examples-') as tmp:
        root = Path(tmp)
        for name in ('before.txt', 'copy.txt', 'changed.txt'):
            (root / name).write_bytes(b'changed' if name == 'changed.txt' else b'abc')
        for folder in ('demo', 'backup'):
            (root / folder).mkdir()
            for name in ('one', 'two'):
                (root / folder / name).write_bytes(b'abc')
        run_examples(root)

def run_examples(root):
    for command in ('', 'hash', 'compare', 'manifest', 'verify', 'duplicates', 'diff', 'completion', 'man'):
        help_text = run(([command] if command else []) + ['--help']).stdout.decode()
        assert all(word not in help_text for word in ('envelope', '机器轨', '补丁历史', '124 超时'))
        lines = [line.strip()[6:] for line in help_text.split('示例：', 1)[1].splitlines()
                 if line.strip().startswith('hashx ') and '<' not in line and '[' not in line]
        assert len(lines) >= 2, (command, lines)
        for line in lines:
            body = b'abc'
            for part in line.split(' | '):
                args = shlex.split(part)
                if args[0] == 'hashx': args = args[1:]
                expected = 1 if args[0] == 'compare' and args[-1] == 'changed.txt' else 0
                body = run(args, expected, body, cwd=root).stdout

def common_tasks():
    with tempfile.TemporaryDirectory(prefix='hashx-tasks-') as temp:
        root = Path(temp)
        payload = b'abc'
        digest = hashlib.sha256(payload).hexdigest()
        for name in ('a.txt', '中文 空格.txt', 'hash', 'compare', "sql');DROP TABLE rows;--.txt"):
            (root/name).write_bytes(payload)
        before = {p.name: (p.read_bytes(), p.stat().st_mtime_ns) for p in root.iterdir()}
        direct = jr(['a.txt'], cwd=root)
        explicit = jr(['hash', 'a.txt'], cwd=root)
        assert direct == explicit and direct['command'] == 'hash'
        assert direct['result']['files'][0]['hash'] == digest
        assert run(['-q', '-'], body=payload).stdout.decode().strip() == digest
        for args in (['--', 'hash'], ['./hash'], ['hash', 'hash']):
            assert run(['-q', *args], cwd=root).stdout.decode().strip() == digest
        multiple = jr(['a.txt', 'compare', '中文 空格.txt'], cwd=root)
        assert [p['path'] for p in multiple['result']['files']] == ['a.txt', 'compare', '中文 空格.txt']
        mixed = jr(['missing', 'a.txt'], 4, cwd=root)
        assert mixed['result']['files'][1]['ok'] and mixed['error']['code'] == 'partial_failure'
        listed = jr(['--files-from', '-'], body='a.txt\n中文 空格.txt\n'.encode(), cwd=root)
        assert len(listed['result']['files']) == 2
        nul = jr(['--files0-from', '-'], body='a.txt\0中文 空格.txt\0'.encode(), cwd=root)
        assert nul['result']['files'] == listed['result']['files']
        bad = jr(['--files-from', '-'], 3, b'a.txt\n\n', cwd=root)
        assert bad['result'] is None
        (root/'skip.bin').write_bytes(b'other')
        manifest = run(['manifest', '.', '--exclude', '*.bin', '--json'], cwd=root).stdout
        original = json.loads(manifest)
        assert 'skip.bin' not in [f['path'] for f in original['result']['files']]
        verified = jr(['verify', '--strict', '--exclude', '*.bin', '-'], body=manifest, cwd=root)
        assert verified['result']['checked'] == len(before) and verified['result']['extra'] == 0
        (root/'a.txt').write_bytes(b'changed')
        changed = jr(['verify', '-'], 1, manifest, root)
        assert changed['result']['mismatched'] == 1
        (root/'a.txt').write_bytes(payload)
        for name, (body, _) in before.items(): assert (root/name).read_bytes() == body
        assert not list(root.glob('hashx-work-*'))

def security():
    with tempfile.TemporaryDirectory(prefix='hashx-security-') as temp:
        root = Path(temp)
        (root/'data').write_bytes(b'abc')
        invalid_paths = ['../escape', '/absolute', 'a/../escape']
        if os.name == 'nt': invalid_paths += ['C:/absolute', 'C:relative', '\\absolute']
        for path in invalid_paths:
            body = json.dumps(dict(tool='hashx', command='manifest', result=dict(schema='hashx/manifest/v1',
                root=str(root), files=[dict(path=path, hash='x')]))).encode()
            data = jr(['verify', '-'], 3, body)
            assert data['result'] is None and data['error']['code'] == 'invalid_manifest'
        if os.name != 'nt':
            # 冒号在POSIX文件名中合法，不能为跨平台统一而删掉既有合法输入。
            (root/'C:').mkdir()
            (root/'C:'/ 'absolute').write_bytes(b'abc')
            body = json.dumps(dict(tool='hashx', command='manifest', result=dict(schema='hashx/manifest/v1',
                root=str(root), files=[dict(path='C:/absolute', hash=hashlib.sha256(b'abc').hexdigest())]))).encode()
            assert jr(['verify', '-'], body=body)['result']['matched'] == 1
        (root/'link').symlink_to(root/'data')
        link = jr([root/'link'])
        assert link['result']['files'][0]['hash'] == hashlib.sha256(b'abc').hexdigest()
        if os.name == 'posix':
            os.mkfifo(root/'fifo')
            data = jr([root/'fifo'], 3)
            assert data['error']['code'] == 'invalid_input'
        missing_tmp = root/'absent'
        env = os.environ.copy()
        for key in ('TMP', 'TEMP', 'TMPDIR'): env[key] = str(missing_tmp)
        # 小型直接摘要与帮助不应因不需要的临时工作区而失败。
        for args in (['--help'], ['-q', str(root/'data')]):
            result = subprocess.run([str(exe), *args], capture_output=True, env=env, timeout=15)
            assert result.returncode == 0, result.stderr

def peak_memory(process):
    if os.name == 'nt':
        class Memory(ctypes.Structure):
            _fields_ = [('cb', ctypes.c_ulong), ('faults', ctypes.c_ulong),
                        *[(name, ctypes.c_size_t) for name in ('peak', 'working', 'pp', 'p', 'np', 'n', 'page', 'peakpage')]]
        api = ctypes.WinDLL('psapi')
        api.GetProcessMemoryInfo.argtypes = [ctypes.c_void_p, ctypes.POINTER(Memory), ctypes.c_ulong]
        value = Memory(); value.cb = ctypes.sizeof(value)
        return value.peak if api.GetProcessMemoryInfo(int(process._handle), ctypes.byref(value), value.cb) else 0
    try:
        text = Path(f'/proc/{process.pid}/status').read_text()
        return max(int(line.split()[1])*1024 for line in text.splitlines() if line.startswith(('VmRSS:', 'VmHWM:')))
    except (FileNotFoundError, ValueError): return 0

def measured(label, args, cwd, expected, output_directory=None):
    tmp = cwd/'runtime-tmp'; tmp.mkdir(exist_ok=True)
    env = os.environ.copy()
    for key in ('TMP', 'TEMP', 'TMPDIR'): env[key] = str(tmp)
    output_directory = output_directory or cwd
    stdout, stderr = output_directory/(label+'.stdout'), output_directory/(label+'.stderr')
    started = time.monotonic()
    with stdout.open('wb') as out, stderr.open('wb') as err:
        process = subprocess.Popen([str(exe), *args], cwd=cwd, stdout=out, stderr=err, env=env)
        peak = 0
        while process.poll() is None:
            peak = max(peak, peak_memory(process))
            if time.monotonic()-started > 240: process.kill(); process.wait(); raise AssertionError(label+' 超时')
            time.sleep(.02)
        peak = max(peak, peak_memory(process))
    record = dict(label=label, args=args, exit=process.returncode, elapsed=time.monotonic()-started,
                  peak_working_set=peak, stdout_bytes=stdout.stat().st_size, stderr_bytes=stderr.stat().st_size)
    records.append(record)
    assert process.returncode == expected, record
    assert 0 < peak < 96*1024*1024, record
    assert not list(tmp.iterdir()), '进程结束留下了私有工作区'
    return stdout, stderr

def resources():
    with tempfile.TemporaryDirectory(prefix='hashx-resource-') as temp:
        root = Path(temp); (root/'a.txt').write_bytes(b'abc')
        checksum = hashlib.sha256(b'abc').hexdigest()
        header = json.dumps(dict(tool='hashx', command='manifest', result=dict(schema='hashx/manifest/v1',
            root=str(root), files=[dict(path='a.txt', size=3, hash=checksum)]))).encode()
        manifest = root/'large.json'
        with manifest.open('wb') as f:
            f.write(b'{"ignored":[')
            chunk = b'0,'*32768
            for _ in range(1152): f.write(chunk)
            f.write(b'0],'+header[1:])
        assert manifest.stat().st_size > 64*1024*1024
        stdout, _ = measured('large-json', ['verify', str(manifest), '--json'], root, 0)
        data = json.loads(stdout.read_bytes())
        assert data['result']['checked'] == data['result']['matched'] == 1
        paths = root/'large-paths'
        record = b'missing-'+b'p'*2816+b'\n'
        count = (68*1024*1024)//len(record)+1
        with paths.open('wb') as f:
            for _ in range(count): f.write(record)
            f.write(b'a.txt\n')
        assert paths.stat().st_size > 64*1024*1024
        stdout, stderr = measured('large-paths', ['--files-from', str(paths), '-q'], root, 4)
        assert stdout.read_text().strip() == checksum
        with stderr.open('rb') as f: assert sum(1 for _ in f) == count
        tree = root/'tree'; tree.mkdir()
        for i in range(2500):
            directory = tree/('dir-%04d' % i); directory.mkdir()
            (directory/'data').write_bytes(b'abc')
        # 临时目录位于待扫描树内时，不得把本进程工作区录入清单或重复组。
        stdout, _ = measured('tree-manifest', ['manifest', str(tree), '--json'], tree, 0, root)
        files = json.loads(stdout.read_bytes())['result']['files']
        assert len(files) == 2500 and [f['path'] for f in files] == sorted(f['path'] for f in files)
        stdout, _ = measured('tree-duplicates', ['duplicates', str(tree), '--exclude', '*.stdout',
            '--exclude', '*.stderr', '--json'], tree, 0, root)
        groups = json.loads(stdout.read_bytes())['result']['groups']
        assert len(groups) == 1 and len(groups[0]['paths']) == 2500
        assert groups[0]['paths'] == sorted(groups[0]['paths'])
        stdout, _ = measured('tree-diff', ['diff', str(tree), str(tree), '--exclude', '*.stdout',
            '--exclude', '*.stderr', '--json'], tree, 0, root)
        diff = json.loads(stdout.read_bytes())['result']
        assert all(diff[key] == [] for key in ('added', 'removed', 'changed', 'errors'))

for name, action in [('全部根子帮助例', examples), ('两项用户任务', common_tasks), ('安全负例', security),
                     *(([('资源与输入范围', resources)]) if a.resource else [])]:
    try: action(); groups.append(dict(name=name, status='passed'))
    except Exception as error: groups.append(dict(name=name, status='failed', error=repr(error)))
    print(json.dumps(groups[-1], ensure_ascii=False), flush=True)
    (a.out/'result.json').write_text(json.dumps(dict(sha=sha, platform=sys.platform, executable=str(exe),
        artifact_sha256=hashlib.sha256(exe.read_bytes()).hexdigest(), groups=groups, records=records),
        ensure_ascii=False, indent=2), encoding='utf-8')
sys.exit(1 if any(g['status'] != 'passed' for g in groups) else 0)
