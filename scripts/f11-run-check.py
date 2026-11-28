"""F11门禁执行包装：保存真实提交、平台、cwd、命令、退出码和原始双流。"""
import argparse
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import platform
import subprocess
import sys


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--output', type=Path, required=True)
    p.add_argument('--name', required=True)
    p.add_argument('command', nargs=argparse.REMAINDER)
    a = p.parse_args()
    command = a.command[1:] if a.command and a.command[0] == '--' else a.command
    root = a.output.resolve()
    root.mkdir(parents=True, exist_ok=True)
    meta = root / (a.name + '.json')
    if meta.exists():
        raise ValueError('不覆盖既有门禁记录')
    sha = subprocess.check_output(['git', 'rev-parse', 'HEAD']).decode().strip()
    start = datetime.now(timezone.utc).isoformat()
    try:
        r = subprocess.run(command, capture_output=True)
    except OSError as error:
        r = subprocess.CompletedProcess(command, 127, b'', str(error).encode('utf-8'))
    row = dict(checkerCommit=sha, startedAt=start, finishedAt=datetime.now(timezone.utc).isoformat(),
               platform=platform.platform(), cwd=str(Path.cwd()), command=command, exitCode=r.returncode)
    for stream in ('stdout', 'stderr'):
        data = getattr(r, stream)
        path = root / (a.name + '.' + stream)
        with path.open('xb') as f:
            f.write(data)
        row[stream + 'Path'] = str(path)
        row[stream + 'Sha256'] = hashlib.sha256(data).hexdigest()
    with meta.open('x', encoding='utf-8') as f:
        json.dump(row, f, ensure_ascii=False, indent=2)
    print(json.dumps(dict(name=a.name, sha=sha, exitCode=r.returncode, metadata=str(meta)), ensure_ascii=False))
    return r.returncode


if __name__ == '__main__':
    sys.exit(main())
