#!/usr/bin/env python3
"""encx 原子写专项门禁：所有夹具自建，旁侧保全必须断言通过。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

p = argparse.ArgumentParser(description=__doc__)
p.add_argument('--exe', type=Path, required=True)
p.add_argument('--out', type=Path, required=True)
a = p.parse_args()
exe = a.exe.resolve()
a.out.mkdir(parents=True, exist_ok=False)
records = []

def run(args, expected=0):
    result = subprocess.run([str(exe), *map(str, args)], capture_output=True, timeout=30)
    records.append(dict(args=list(map(str, args)), exit=result.returncode,
                        stdout=result.stdout.decode('utf-8'), stderr=result.stderr.decode('utf-8')))
    assert result.returncode == expected, records[-1]
    return result

try:
    version = run(['--version']).stdout.decode().strip()
    assert version == 'encx 0.14.0'
    assert b'encx' in run(['--help']).stdout
    assert version.encode() in run(['man']).stdout
    with tempfile.TemporaryDirectory(prefix='encx-f01-') as t:
        root = Path(t)
        target = root/'sample.txt'
        side = root/'sample.txt.encx.tmp'
        target.write_bytes(b'a\nb\n')
        side.write_bytes(b'UNRELATED-SIDECAR')
        response = json.loads(run(['newline', target, '--to', 'crlf', '--json']).stdout)
        assert response['version'] == '0.14.0' and response['ok']
        assert target.read_bytes() == b'a\r\nb\r\n'
        assert side.read_bytes() == b'UNRELATED-SIDECAR', 'F01 仍破坏旁侧文件'
        protected = root/'protected'
        protected.write_bytes(b'PROTECTED')
        side.unlink()
        # Windows 与 Linux 均必须真实验证符号链接，不以硬链接代替。
        side.symlink_to(protected)
        target.write_bytes(b'a\n')
        run(['newline', target, '--to', 'crlf'])
        assert side.is_symlink() and protected.read_bytes() == b'PROTECTED'
        assert target.read_bytes() == b'a\r\n'
        side.unlink()
        side.hardlink_to(protected)
        target.write_bytes(b'a\n')
        run(['newline', target, '--to', 'crlf'])
        assert side.read_bytes() == b'PROTECTED' and protected.read_bytes() == b'PROTECTED'
        # 同一源和 .bak 的并发写入，只能有一项成功发布备份，旁侧不动。
        original = b'line\n' * 150000
        target.write_bytes(original)
        backup = root/'sample.txt.bak'
        backup.write_bytes(b'OLD-BACKUP')
        # 冲突必须在全批首次写入之前失败，包括预览。保留双流和原退出码。
        for command, to in [('convert', 'utf-8-bom'), ('newline', 'crlf')]:
            for flags in ([], ['--dry-run']):
                conflict = json.loads(run([command, target, backup, '--to', to, '--backup', '--json', *flags], 3).stdout)
                assert conflict['error']['code'] == 'backup_conflict' and conflict['result'] is None
                assert not conflict['ok'] and conflict['command'] == command
                assert target.read_bytes() == original and backup.read_bytes() == b'OLD-BACKUP'
                assert not (root/'sample.txt.bak.bak').exists()
        backup.rename(root/'archive')
        jobs = [subprocess.Popen([str(exe), 'newline', str(target), '--to', 'crlf', '--backup', '--json'],
                                 stdout=subprocess.PIPE, stderr=subprocess.PIPE) for _ in range(12)]
        successes = 0
        for job in jobs:
            out, err = job.communicate(timeout=45)
            data = json.loads(out)
            if job.returncode == 0:
                # 预检后也可能读到另一进程已经转换的原件，此时允许成功且没有改动。
                successes += data['result']['files'][0]['changed']
            else:
                assert job.returncode == 3 and data['error']['code'] == 'backup_conflict', (job.returncode, out, err)
            records.append(dict(args=['并发 newline --backup'], exit=job.returncode,
                                stdout=out.decode(), stderr=err.decode()))
        assert successes == 1
        assert target.read_bytes() == original.replace(b'\n', b'\r\n')
        assert backup.read_bytes() == original and (root/'archive').read_bytes() == b'OLD-BACKUP'
        assert side.read_bytes() == b'PROTECTED' and protected.read_bytes() == b'PROTECTED'
        assert not list(root.glob('.encx.tmp.*')), '本次临时文件残留'
    status = 'passed'
except Exception as error:
    status = 'failed'
    records.append(dict(error=repr(error)))
finally:
    summary = dict(status=status, platform=sys.platform, executable=str(exe),
                   sha256=hashlib.sha256(exe.read_bytes()).hexdigest(), records=records)
    (a.out/'result.json').write_text(json.dumps(summary, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps({k: v for k, v in summary.items() if k != 'records'}, ensure_ascii=False))
sys.exit(0 if status == 'passed' else 1)
