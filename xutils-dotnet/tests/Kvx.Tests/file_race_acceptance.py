"""Linux合成普通env/FIFO链接原子切换，分别验证三个数据命令同句柄读取。"""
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
p.add_argument('executable', type=Path)
p.add_argument('--report', required=True, type=Path)
p.add_argument('--attempts', default=120, type=int)
p.add_argument('--diagnose', action='store_true')
a = p.parse_args()
assert os.name == 'posix'
exe, rows = a.executable.resolve(), []
for mode in ['get', 'inspect', 'diff']:
    with tempfile.TemporaryDirectory(prefix='kvx-file-race-') as temporary:
        root = Path(temporary)
        body = b'NAME=synthetic-regular\n'
        (root / 'regular').write_bytes(body)
        os.mkfifo(root / 'fifo')
        (root / 'link').symlink_to('regular')
        stop = threading.Event()
        def flip():
            try:
                while not stop.is_set():
                    for target in ['regular', 'fifo']:
                        (root / 'candidate').symlink_to(target)
                        os.replace(root / 'candidate', root / 'link')
            finally:
                (root / 'candidate').unlink(missing_ok=True)
        worker = threading.Thread(target=flip)
        worker.start()
        try:
            for index in range(a.attempts):
                command = [str(exe), '--json', mode, 'link'] + (['NAME'] if mode == 'get' else ['regular'] if mode == 'diff' else [])
                child = subprocess.Popen(command, cwd=root, env={'PATH': '/synthetic'},
                                         stdout=subprocess.PIPE, stderr=subprocess.PIPE)
                row = dict(mode=mode, attempt=index, passed=False)
                try:
                    out, err = child.communicate(timeout=.8)
                    value = json.loads(out)
                    assert not err and child.returncode in [0, 3], (child.returncode, value)
                    if child.returncode == 0:
                        assert value['ok'] and (mode != 'get' or value['result']['value'] == 'synthetic-regular')
                    else:
                        assert not value['ok'] and value['result'] is None and value['error']['code'] == 'not_a_file'
                    row['passed'] = True
                except subprocess.TimeoutExpired:
                    child.kill()
                    out, err = child.communicate()
                    row['failure'] = 'blocked-on-open'
                except Exception as error:
                    row['failure'] = repr(error)
                    if child.poll() is None:
                        child.kill()
                        out, err = child.communicate()
                row.update(exit=child.returncode, stdout_base64=base64.b64encode(out).decode(),
                           stderr_base64=base64.b64encode(err).decode())
                rows.append(row)
                if not row['passed']:
                    break
        finally:
            stop.set()
            worker.join()
        assert (root / 'regular').read_bytes() == body
result = dict(executable=str(exe), sha256=hashlib.sha256(exe.read_bytes()).hexdigest(), records=rows,
              passed=sum(r['passed'] for r in rows), failed=sum(not r['passed'] for r in rows), diagnose=a.diagnose)
a.report.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps({k: v for k, v in result.items() if k != 'records'}, ensure_ascii=False))
raise SystemExit(0 if a.diagnose and result['failed'] else 1 if a.diagnose or result['failed'] else 0)
