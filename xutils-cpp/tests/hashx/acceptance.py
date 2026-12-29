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
version = '0.14.4'

def run(args, expected=0, body=b'', cwd=repo):
    result = subprocess.run([str(exe), *args], input=body, cwd=cwd,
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
        value = hashlib.sha256(b'abc').hexdigest()
        (root / 'SHA256SUMS').write_bytes(f'{value}  before.txt\n{value}  copy.txt\n'.encode())
        for folder in ('demo', 'backup'):
            (root / folder).mkdir()
            for name in ('one', 'two'):
                (root / folder / name).write_bytes(b'abc')
            snapshot = 'before.json' if folder == 'demo' else 'after.json'
            (root / snapshot).write_bytes(run(['manifest', folder, '--json'], cwd=root).stdout)
        run_examples(root)
        args = ['verify', '--root', '.', 'SHA256SUMS']
        for content, status, reason in [(b'abc', 'match', ''), (b'abd', 'mismatch', '摘要不符'),
                                         (None, 'missing', '清单中的项目缺失')]:
            second = root / 'copy.txt'
            if content is None:
                second.unlink()
            else:
                second.write_bytes(content)
            code = int(bool(reason))
            label = 'FAILED' if code else 'OK'
            human = run(args, code, cwd=root)
            assert human.stdout.decode().splitlines() == ['before.txt: OK', 'copy.txt: ' + label]
            verbose = run([*args, '-v'], code, cwd=root)
            assert verbose.stdout == human.stdout
            if reason:
                assert '"copy.txt"：' + reason in verbose.stderr.decode()
            else:
                assert not verbose.stderr
            report = jr(args, code, cwd=root)['result']
            assert [(f['path'], f['status']) for f in report['files']] == [('before.txt', 'match'), ('copy.txt', status)]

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

def offline_tasks():
    with tempfile.TemporaryDirectory(prefix='hashx-offline-') as temp:
        root = Path(temp)
        tree = root/'资料 A'
        (tree/'nested'/'empty').mkdir(parents=True)
        for name in ('a', 'b', 'unchanged', 'change'):
            (tree/name).write_bytes(b'old')
        def snapshot(*flags):
            return jr(['manifest', *flags, tree], cwd=root)
        def save(name, value):
            (root/name).write_text(json.dumps(value, ensure_ascii=False), encoding='utf-8')
        def compare(left, right, expected=0, *flags):
            return jr(['diff', '--manifests', *flags, left, right], expected, cwd=root)
        v1 = snapshot()
        assert 'directories' not in v1['result']
        save('legacy.json', v1)
        first = snapshot('--directories')
        assert first['result']['directories'] == ['nested', 'nested/empty']
        assert first['result']['directory_count'] == 2
        assert snapshot('--directories', '--exclude', 'nested')['result']['directories'] == []
        assert b'dir  nested/empty/' in run(['manifest', '--directories', tree], cwd=root).stdout
        save('first.json', first)
        ok = jr(['verify', 'first.json', '--strict'], cwd=root)['result']
        assert ok['matched'] == ok['checked'] == 6 and len(ok['directories']) == 2
        (tree/'nested'/'empty').rmdir()
        (tree/'other').mkdir()
        dirs = jr(['verify', 'first.json', '--strict'], 1, cwd=root)['result']
        assert dirs['missing'] == dirs['extra'] == 1
        assert [(d['path'], d['status']) for d in dirs['directories']] == [
            ('nested','match'), ('nested/empty','missing'), ('other','extra')]
        assert run(['verify', '-q', 'first.json'], 1, cwd=root).stdout.strip() == b'nested/empty/'
        filtered = jr(['verify', 'first.json', '--strict', '--exclude', 'other'], 1, cwd=root)['result']
        assert filtered['extra'] == 0 and filtered['missing'] == 1
        (tree/'nested'/'empty').write_bytes(b'now a file')
        assert jr(['verify', 'first.json'], 1, cwd=root)['result']['directories'][1]['error']['code'] == 'not_directory'
        (tree/'a').rename(tree/'y')
        (tree/'b').rename(tree/'z')
        (tree/'change').write_bytes(b'new')
        second = snapshot('--directories')
        save('second.json', second)
        assert jr(['manifest', '--directories', tree/'change'], 3, cwd=root)['result'] is None
        tree.rename(root/'已移走')
        assert compare('legacy.json', 'legacy.json')['result']['unchanged_count'] == 4
        assert compare('first.json', 'first.json')['result']['unchanged_directory_count'] == 2
        assert run(['diff', '--manifests', '-q', 'first.json', 'first.json'], cwd=root).stdout == b''
        diff = compare('first.json', 'second.json', 1, '--renames', '-q')
        assert diff['error']['code'] == 'not_equal'
        d = diff['result']
        assert [d[k+'_count'] for k in ('added','removed','changed','unchanged')] == [3,2,1,1]
        assert d['added_directories'] == ['other'] and d['removed_directories'] == ['nested/empty']
        assert d['added'] == ['nested/empty','y','z'] and d['changed'][0]['path'] == 'change'
        assert d['rename_candidates'] == [dict(hash=hashlib.sha256(b'old').hexdigest(), size=3,
                                               removed=['a','b'], added=['y','z'])]
        assert 'rename_candidates' not in compare('first.json', 'second.json', 1)['result']
        human = run(['diff', '--manifests', '--renames', 'first.json', 'second.json'], 1, cwd=root)
        assert '改名候选' in human.stdout.decode() and '未变 1' in human.stdout.decode() and not human.stderr
        assert compare('legacy.json', 'first.json', 3)['error']['code'] == 'invalid_manifest'
        assert compare('absent', 'first.json', 4)['result'] is None
        assert compare('-', 'first.json', 2)['result'] is None
        for flags in (['--exclude','*'], ['--progress'], ['-a','md5']):
            assert compare('first.json', 'second.json', 2, *flags)['result'] is None
        assert jr(['diff', '--renames', 'a', 'b'], 2, cwd=root)['result'] is None
        for changes in [dict(algorithm='blake3'), dict(algorithm='bad'), dict(errors=[{}]),
                        dict(directory_count=99), dict(directories=['nested','nested']),
                        dict(directories=['a','nested']), dict(directories=['lost/dir','nested']),
                        dict(directories=['../x','nested']), dict(file_count=1),
                        dict(files=first['result']['files']*2, file_count=8),
                        dict(files=[dict(path='a', size=1, hash='invalid')], file_count=1)]:
            save('bad.json', dict(first, result=dict(first['result'], **changes)))
            assert compare('first.json', 'bad.json', 3)['error']['code'] == 'invalid_manifest'
        # 超过分页阈值，逆序输入、大小写不同的摘要、旧根不存在，多对多只产生一个候选组。
        for prefix in ('L','R'):
            rows = [dict(path=prefix+str(i), size=0, hash=('A' if prefix=='L' else 'a')*64) for i in range(1100,0,-1)]
            save(prefix, dict(v1, result=dict(v1['result'], file_count=len(rows), files=rows)))
        group = compare('L','R',1,'--renames')['result']['rename_candidates']
        assert len(group) == 1 and len(group[0]['added']) == len(group[0]['removed']) == 1100
        assert group[0]['removed'] == sorted(group[0]['removed'])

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

def gnu_paths():
    with tempfile.TemporaryDirectory(prefix='hashx-gnu-') as temp:
        root = Path(temp)
        (root/'abc').write_bytes(b'abc')
        (root/'abc.bak').write_bytes(b'other')
        digest = hashlib.sha256(b'abc').hexdigest().encode()
        for source in ('sums', '-'):
            args = ['verify', '--root', '.', source]
            def check(payload, code):
                if source != '-':
                    (root/source).write_bytes(payload)
                    payload = b''
                data = jr(args, code, payload, root)
                if code == 3:
                    assert data['result'] is None and data['error']['code'] == 'invalid_manifest'
                    text = run(args, 3, payload, root)
                    assert not text.stdout and b'NUL' in text.stderr
                else:
                    assert [f['status'] for f in data['result']['files']] == ['mismatch' if code else 'match']
            for eol in (b'\n', b'\r\n'):
                ok = digest + b'  abc' + eol
                bad = digest + b'  abc\0.bak' + eol
                check(ok, 0)
                check(digest + b' *abc.bak' + eol, 1)
                check(bad, 3)
                check(ok + bad + ok, 3)
        rows = jr(['hash', '--files0-from', '-'], body=b'abc\0abc.bak\0', cwd=root)['result']['files']
        assert [row['path'] for row in rows] == ['abc', 'abc.bak']

def manifest_names():
    with tempfile.TemporaryDirectory(prefix='hashx-names-') as temp:
        root = Path(temp)
        tree = root/'tree'
        tree.mkdir()
        valid_name = 'x\ufffd.txt'
        valid = {valid_name: b'a\n', '中文.txt': b'normal\n'}
        def round_trip(flags, files, directories=()):
            raw = run(['manifest', 'tree', *flags, '--json'], cwd=root).stdout
            data = json.loads(raw)['result']
            assert data.get('directories', []) == list(directories)
            assert data['file_count'] == len(files)
            assert {f['path']: (f['size'], f['hash']) for f in data['files']} == {
                path: (len(content), hashlib.sha256(content).hexdigest()) for path, content in files.items()}
            report = jr(['verify', '-'], body=raw, cwd=root)['result']
            assert report['checked'] == report['matched'] == len(files) + len(directories)
        def reject(*args):
            error = jr(['manifest', *args], 3, cwd=root)
            assert error['result'] is None and error['error']['code'] == 'invalid_input'
            assert 'UTF-8' in error['error']['message']
        for name, content in valid.items():
            (tree/name).write_bytes(content)
        (tree/'空\ufffd').mkdir()
        round_trip([], valid)
        round_trip(['--directories'], valid, ['空\ufffd'])
        invalid = b'x\xff.txt'
        if os.name == 'nt':
            row = hashlib.sha256(valid[valid_name]).hexdigest().encode() + b'  ' + invalid + b'\n'
            data = jr(['verify', '--root', 'tree', '-'], 3, row, root)
            assert data['result'] is None and data['error']['code'] == 'invalid_manifest'
            return
        raw_path = tree/os.fsdecode(invalid)
        raw_payload = b'raw\nbytes\n'
        raw_path.write_bytes(raw_payload)
        reject('tree')
        reject('--directories', 'tree')
        reject(b'tree/' + invalid)
        round_trip(['--exclude', 'x*'], {'中文.txt': valid['中文.txt']})
        for name in valid:
            (tree/name).unlink()
        (tree/'空\ufffd').rmdir()
        reject('tree')
        # Linux GNU 行直接按字节打开文件，无需替换或转码。
        gnu = run(['manifest', 'tree'], cwd=root).stdout
        assert gnu == hashlib.sha256(raw_payload).hexdigest().encode() + b'  ' + invalid + b'\n'
        assert run(['verify', '--root', 'tree', '-'], body=gnu, cwd=root).stdout == invalid + b': OK\n'
        raw_path.unlink()
        raw_path.mkdir()
        reject('--directories', 'tree')
        reject(b'tree/' + invalid)
        # v1 不收录空目录，v2 排除后也不应阻止清单生成。
        (tree/'中文.txt').write_bytes(valid['中文.txt'])
        round_trip([], {'中文.txt': valid['中文.txt']})
        round_trip(['--directories', '--exclude', 'x*'], {'中文.txt': valid['中文.txt']})
        raw_path.rmdir()
        raw_path.symlink_to(tree, target_is_directory=True)
        reject('tree')

def security():
    with tempfile.TemporaryDirectory(prefix='hashx-security-') as temp:
        root = Path(temp)
        (root/'data').write_bytes(b'abc')
        invalid_paths = ['../escape', '/absolute', 'a/../escape', 'data\0.bak']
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

for name, action in [('全部根子帮助例', examples), ('两项用户任务', common_tasks), ('离线清单与目录结构', offline_tasks),
                     ('GNU 清单路径', gnu_paths), ('JSON 清单路径原地复核', manifest_names), ('安全负例', security),
                     *(([('资源与输入范围', resources)]) if a.resource else [])]:
    try: action(); groups.append(dict(name=name, status='passed'))
    except Exception as error: groups.append(dict(name=name, status='failed', error=repr(error)))
    print(json.dumps(groups[-1], ensure_ascii=False), flush=True)
    (a.out/'result.json').write_text(json.dumps(dict(sha=sha, platform=sys.platform, executable=str(exe),
        artifact_sha256=hashlib.sha256(exe.read_bytes()).hexdigest(), groups=groups, records=records),
        ensure_ascii=False, indent=2), encoding='utf-8')
sys.exit(1 if any(g['status'] != 'passed' for g in groups) else 0)
