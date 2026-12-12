"""Timex原生子进程三流继承及自身报告断管；全部数据来自自建夹具。"""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import subprocess

p = argparse.ArgumentParser(description=__doc__)
p.add_argument('executable', type=Path)
p.add_argument('--child', required=True, type=Path)
p.add_argument('--out', required=True, type=Path)
a = p.parse_args()
exe, child, root = a.executable.resolve(), a.child.resolve(), a.out.resolve()
if not exe.is_file() or not child.is_file():
    p.error('指定的产品或子进程产物不存在')
root.mkdir(parents=True, exist_ok=False)
rows = []
env = {**os.environ, 'NO_COLOR': '1'}
flags = subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0
for name, data in [('empty', b''), ('binary', b'\xef\xbb\xbf' + bytes(range(256)) * 128),
                   ('unicode', ('中文😀\x00\x1a' * 4096).encode('utf-8'))]:
    source, stderr_source = root / (name + '.out'), root / (name + '.err')
    source.write_bytes(data)
    stderr_source.write_bytes(data[::-1])
    stdin_copy, argv_copy = root / (name + '.stdin'), root / (name + '.argv.json')
    args = ['--journal', str(root / (name + '.journal')), '--raw-stdout', str(source),
            '--raw-stderr', str(stderr_source), '--stdin-copy', str(stdin_copy),
            '--argv-json', str(argv_copy), '--exit-code', '3', '', '中文😀 空格', '@literal', '--runs=literal']
    r = subprocess.run([str(exe), '--json', '--', str(child), *args], input=data,
                       capture_output=True, env=env, creationflags=flags, timeout=30)
    (root / (name + '.stdout')).write_bytes(r.stdout)
    (root / (name + '.stderr')).write_bytes(r.stderr)
    suffix = r.stdout[len(data):]
    body = json.loads(suffix.decode('utf-8', 'strict'))
    rows.append(dict(name=name, code=r.returncode, stdout_prefix_exact=r.stdout.startswith(data),
                     stderr_exact=r.stderr == data[::-1], stdin_exact=stdin_copy.read_bytes() == data,
                     argv_exact=json.loads(argv_copy.read_text(encoding='utf-8')) == args,
                     own_report_utf8_no_bom=not suffix.startswith(b'\xef\xbb\xbf'),
                     child_exit=body['result']['timings'][0]['exit_code'],
                     passed=r.returncode == 0 and r.stdout.startswith(data) and r.stderr == data[::-1]
                     and stdin_copy.read_bytes() == data and json.loads(argv_copy.read_text(encoding='utf-8')) == args
                     and not suffix.startswith(b'\xef\xbb\xbf') and body['result']['timings'][0]['exit_code'] == 3))
# 同一批二进制数据覆盖真实的双管道及 stdin 继承，严格从首字节解析唯一报告。
payload = bytes(range(256)) * 8192
source, errors = root / 'large.out', root / 'large.err'
source.write_bytes(payload)
errors.write_bytes(payload[::-1])
for name, options in [('discard', ['--discard-child-output']), ('split', ['--child-output-dir', str(root)])]:
    copy = root / (name + '.stdin')
    journal = root / (name + '.journal')
    args = [str(exe), '--json', *options, '--', str(child), '--journal', str(journal), '--raw-stdout', str(source),
            '--raw-stderr', str(errors), '--stdin-copy', str(copy), '--exit-code', '3']
    r = subprocess.run(args, input=payload, capture_output=True, env=env, creationflags=flags, timeout=30)
    (root / (name + '.stdout')).write_bytes(r.stdout)
    (root / (name + '.stderr')).write_bytes(r.stderr)
    doc = json.loads(r.stdout.decode('utf-8', 'strict'))
    files_ok = ((root/'stdout.bin').read_bytes() == payload and (root/'stderr.bin').read_bytes() == payload[::-1]
                if name == 'split' else not (root/'stdout.bin').exists() and not (root/'stderr.bin').exists())
    rows.append(dict(name=name, code=r.returncode, files_exact=files_ok, stdin_exact=copy.read_bytes() == payload,
                     passed=files_ok and copy.read_bytes() == payload and r.returncode == 0 and not r.stderr
                     and doc['ok'] and doc['result']['timings'][0]['exit_code'] == 3))
for name, args, channel in [
    ('own-stdout-broken', ['--help'], 'stdout'),
    ('own-stderr-broken', ['--min-time', '1s', '--max-runs', '0', '--', str(child)], 'stderr')]:
    r = subprocess.Popen([str(exe), *args], stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                         env=env, creationflags=flags)
    broken = getattr(r, channel)
    broken.close()
    remaining = r.stderr if channel == 'stdout' else r.stdout
    captured = remaining.read()
    remaining.close()
    code = r.wait(timeout=15)
    (root / (name + '.remaining.bin')).write_bytes(captured)
    text = captured.decode('utf-8', 'strict')
    rows.append(dict(name=name, code=code, remaining_base64=base64.b64encode(captured).decode(),
                     passed=code == 1 and 'Exception' not in text and
                     (('标准流' in text) if channel == 'stdout' else not captured)))
result = dict(executable=str(exe), sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),
              child=str(child), child_sha256=hashlib.sha256(child.read_bytes()).hexdigest(), records=rows,
              passed=sum(row['passed'] for row in rows), failed=sum(not row['passed'] for row in rows))
(root / 'summary.json').write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps(result, ensure_ascii=False, indent=2))
raise SystemExit(int(bool(result['failed'])))
