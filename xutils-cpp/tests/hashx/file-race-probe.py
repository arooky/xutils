#!/usr/bin/env python3
"""仅Linux：自建链接在普通文件/FIFO间切换，验证打开后的类型检查不会阻塞。"""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import threading

p = argparse.ArgumentParser(description=__doc__)
p.add_argument('--executable', type=Path, required=True)
p.add_argument('--out', type=Path, required=True)
p.add_argument('--require-safe', action='store_true')
p.add_argument('--attempts', type=int, default=80)
a = p.parse_args()
assert os.name == 'posix'
exe = a.executable.resolve()
a.out.mkdir(parents=True, exist_ok=False)
results = []
for name in ('hash', 'files-from', 'verify'):
    with tempfile.TemporaryDirectory(prefix='hashx-file-race-') as temp:
        root = Path(temp)
        (root/'payload').write_bytes(b'abc')
        if name == 'hash': body = b'abc'
        elif name == 'files-from': body = b'payload\n'
        else:
            body = json.dumps(dict(tool='hashx', command='manifest', result=dict(schema='hashx/manifest/v1',
                root=str(root), files=[dict(path='payload', hash=hashlib.sha256(b'abc').hexdigest())]))).encode()
        (root/'regular').write_bytes(body)
        os.mkfifo(root/'fifo')
        (root/'link').symlink_to('regular')
        stop = threading.Event()
        def flip():
            try:
                while not stop.is_set():
                    for target in ('regular', 'fifo'):
                        (root/'candidate').symlink_to(target)
                        os.replace(root/'candidate', root/'link')
            finally:
                (root/'candidate').unlink(missing_ok=True)
        worker = threading.Thread(target=flip)
        worker.start()
        hung = False
        try:
            for attempt in range(a.attempts):
                command = {'hash': ['hash', 'link'], 'files-from': ['--files-from', 'link'], 'verify': ['verify', 'link']}[name]
                process = subprocess.Popen([str(exe), *command, '--json'], cwd=root,
                                           stdout=subprocess.PIPE, stderr=subprocess.PIPE)
                try:
                    out, err = process.communicate(timeout=.5)
                    assert process.returncode in (0, 1, 3, 4)
                    data = json.loads(out)
                    assert data['ok'] == (process.returncode == 0)
                    results.append(dict(task=name, attempt=attempt, exit=process.returncode,
                                        stdout=base64.b64encode(out).decode(), stderr=base64.b64encode(err).decode()))
                except subprocess.TimeoutExpired:
                    process.kill(); process.communicate()
                    results.append(dict(task=name, attempt=attempt, status='blocked-on-open'))
                    hung = True
                    break
        finally:
            stop.set(); worker.join()
        assert (root/'regular').read_bytes() == body and (root/'payload').read_bytes() == b'abc'
        if a.require_safe: assert not hung, name + ' 在路径切换后阻塞'
summary = dict(executable=str(exe), artifact_sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),
               hangs=sum(r.get('status') == 'blocked-on-open' for r in results), attempts=len(results), records=results)
(a.out/'result.json').write_text(json.dumps(summary, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps({k: v for k, v in summary.items() if k != 'records'}, ensure_ascii=False))
if not a.require_safe: assert summary['hangs'] > 0, '没有复现阻塞，不能记为红证据'
