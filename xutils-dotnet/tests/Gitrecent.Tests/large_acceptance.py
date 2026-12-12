"""同一隔离仓库比较大提交普通和两点范围查询。仅记录资源实测，不用时序阈值代替内容断言。"""
import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import subprocess
import time

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('executable', type=Path)
parser.add_argument('--baseline', type=Path)
parser.add_argument('--fixtures', type=Path, required=True)
parser.add_argument('--report', type=Path, required=True)
args = parser.parse_args()
root = args.fixtures.resolve()
root.mkdir(parents=True)
repo = root / 'repo'
repo.mkdir()
for directory in ('template', 'hooks'):
    (root / directory).mkdir()
config = root / 'config'
config.touch()
env = {k: os.environ[k] for k in ('PATH', 'SystemRoot', 'WINDIR', 'TEMP', 'TMP') if k in os.environ}
env.update(HOME=str(root), USERPROFILE=str(root), XDG_CONFIG_HOME=str(root), NO_COLOR='1',
           GIT_CONFIG_GLOBAL=str(config), GIT_CONFIG_SYSTEM=str(config), GIT_CONFIG_NOSYSTEM='1',
           GIT_TEMPLATE_DIR=str(root / 'template'))


def git(*arguments, data=b''):
    result = subprocess.run(['git', '-c', 'core.hooksPath=' + str(root / 'hooks'), '-c', 'commit.gpgsign=false',
                             '-c', 'user.name=合成作者', '-c', 'user.email=test@example.invalid', *arguments],
                            cwd=repo, env=env, input=data, capture_output=True, timeout=60, check=True)
    return result.stdout.strip()


def peak_kib(process):
    if os.name == 'nt':
        class Counters(ctypes.Structure):
            _fields_ = [('size', ctypes.c_uint32), ('faults', ctypes.c_uint32), ('peak', ctypes.c_size_t),
                        ('rest', ctypes.c_size_t * 7)]
        values = Counters()
        if not ctypes.windll.psapi.GetProcessMemoryInfo(ctypes.c_void_p(int(process._handle)),
                                                       ctypes.byref(values), ctypes.sizeof(values)):
            raise ctypes.WinError()
        return values.peak // 1024
    try:
        for line in Path(f'/proc/{process.pid}/status').read_text().splitlines():
            if line.startswith('VmHWM:'):
                return int(line.split()[1])
    except (ProcessLookupError, FileNotFoundError):
        pass
    return 0


git('init', '-q', '-b', 'master')
git('commit', '-q', '--allow-empty', '-m', '起点')
blob = git('hash-object', '-w', '--stdin', data=b'one\n')
names = [('src/' + 'x' * 150 + f'/文件-{i:06d}.txt').encode() for i in range(50000)]
git('update-index', '-z', '--index-info', data=b''.join(b'100644 ' + blob + b'\t' + n + b'\0' for n in names))
git('commit', '-q', '-m', '批量跟踪')
expected = b''.join(b'1\t' + n + b'\n' for n in names)
report = {'paths': len(names), 'output_bytes': len(expected), 'runs': []}
for label, exe in [('baseline', args.baseline), ('candidate', args.executable)]:
    if exe is None:
        continue
    exe = exe.resolve()
    for mode, options in [('ordinary', ['--limit', '1']), ('range', ['--range', 'HEAD~1..HEAD'])]:
        out, err = root / (label + mode + '.out'), root / (label + mode + '.err')
        with out.open('wb') as stdout, err.open('wb') as stderr:
            start = time.perf_counter()
            peak = 0
            with subprocess.Popen([str(exe), '-q', *options], cwd=repo, env=env, stdin=subprocess.DEVNULL,
                                  stdout=stdout, stderr=stderr) as process:
                while process.poll() is None:
                    peak = max(peak, peak_kib(process))
                    if time.perf_counter() - start > 95:
                        process.kill()
                        raise TimeoutError(mode)
                    try:
                        process.wait(timeout=0.02)
                    except subprocess.TimeoutExpired:
                        pass
                if os.name == 'nt':
                    peak = max(peak, peak_kib(process))
            elapsed = time.perf_counter() - start
        actual = out.read_bytes().replace(b'\r\n', b'\n')
        report['runs'].append(dict(label=label, mode=mode, executable=str(exe),
                                   sha256=hashlib.sha256(exe.read_bytes()).hexdigest(), seconds=elapsed,
                                   process_peak_kib=peak, exit=process.returncode,
                                   passed=not process.returncode and not err.stat().st_size and actual == expected))
        args.report.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
        print(report['runs'][-1])
if not all(row['passed'] for row in report['runs']):
    raise SystemExit(1)
