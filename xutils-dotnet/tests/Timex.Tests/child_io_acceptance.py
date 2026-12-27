"""Timex 原生子进程字节转发、输出隔离及自身报告断管；全部数据来自自建夹具。"""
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
    stderr_source.write_bytes(b"")
    stdin_copy, argv_copy = root / (name + '.stdin'), root / (name + '.argv.json')
    args = ['--journal', str(root / (name + '.journal')), '--raw-stdout', str(source),
            '--raw-stderr', str(stderr_source), '--stdin-copy', str(stdin_copy),
            '--argv-json', str(argv_copy), '--exit-code', '3', '', '中文😀 空格', '@literal', '--runs=literal']
    r = subprocess.run([str(exe), '--json', '--', str(child), *args], input=data,
                       capture_output=True, env=env, creationflags=flags, timeout=30)
    (root / (name + '.stdout')).write_bytes(r.stdout)
    (root / (name + '.stderr')).write_bytes(r.stderr)
    body = json.loads(r.stdout.decode('utf-8', 'strict'))
    rows.append(dict(name=name, code=r.returncode, stderr_exact=r.stderr == data,
                     stdin_exact=stdin_copy.read_bytes() == data,
                     argv_exact=json.loads(argv_copy.read_text(encoding='utf-8')) == args,
                     child_exit=body['result']['timings'][0]['exit_code'],
                     passed=r.returncode == 0 and r.stderr == data and body['result']['child_output'] == 'stderr'
                     and stdin_copy.read_bytes() == data and json.loads(argv_copy.read_text(encoding='utf-8')) == args
                     and body['result']['timings'][0]['exit_code'] == 3))
    # 文本模式继承两路输出，保证二进制前缀和 stderr 未被改写。
    stderr_source.write_bytes(data[::-1])
    r = subprocess.run([str(exe), '--', str(child), '--journal', str(root / (name + '.text.journal')),
                        '--raw-stdout', str(source), '--raw-stderr', str(stderr_source)],
                       capture_output=True, env=env, creationflags=flags, timeout=30)
    rows.append(dict(name=name + '-text', code=r.returncode,
                     passed=r.returncode == 0 and r.stdout.startswith(data)
                     and b'Command:' in r.stdout[len(data):] and r.stderr == data[::-1]))
# 两个来源使用不重叠的字节集，分别核对多轮内容，不对交错顺序作假设。
source, errors = root / 'forward.out', root / 'forward.err'
out_data, err_data = bytes(range(128)) * 8192, bytes(range(128, 256)) * 8192
source.write_bytes(out_data)
errors.write_bytes(err_data)
journal = root / 'forward.journal'
r = subprocess.run([str(exe), '--json', '--warmup', '1', '--runs', '3', '--exclude-failures', '--',
                    str(child), '--journal', str(journal), '--raw-stdout', str(source),
                    '--raw-stderr', str(errors), '--exit-code', '7'],
                   capture_output=True, env=env, creationflags=flags, timeout=30)
(root / 'forward.stdout').write_bytes(r.stdout)
(root / 'forward.stderr').write_bytes(r.stderr)
report = json.loads(r.stdout.decode('utf-8', 'strict'))['result']
stats = report['statistics']
rows.append(dict(name='forward', code=r.returncode,
                 passed=r.returncode == 0 and report['child_output'] == 'stderr'
                 and report['runs'] == 3 and report['warmup_runs'] == 1
                 and len(report['timings']) == 3 and all(t['exit_code'] == 7 for t in report['timings'])
                 and stats['count'] == 0 and stats['nonzero_runs'] == 3 and stats['avg_ms'] is None
                 and r.stderr.translate(None, bytes(range(128, 256))) == out_data * 4
                 and r.stderr.translate(None, bytes(range(128))) == err_data * 4))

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
                     and doc['result']['child_output'] == ('files' if name == 'split' else 'discard')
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
