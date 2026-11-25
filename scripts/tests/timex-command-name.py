"""用自建原生子程序核验用户 argv 首项与 timex 根名相同的边界。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('executable', type=Path)
parser.add_argument('--child', required=True, type=Path)
parser.add_argument('--out', required=True, type=Path)
args = parser.parse_args()
exe, child, root = args.executable.resolve(), args.child.resolve(), args.out.resolve()
root.mkdir(parents=True, exist_ok=False)
# Windows 原生搜索首先查看调用方程序目录；将 runner 改文件名并同目录安置子程序，避免递归执行产品。
runner = root / ('runner.exe' if os.name == 'nt' else 'runner')
shutil.copy2(exe, runner)
local_child = root / ('timex.exe' if os.name == 'nt' else 'timex')
shutil.copy2(child, local_child)
env = {**os.environ, 'NO_COLOR': '1', 'PATH': str(root) + os.pathsep + os.environ['PATH']}
rows = []
for name, prefix, spelling, suffix in [
    ('implicit-root-name', [], 'timex', []),
    ('leading-option-control', ['--no-color'], 'timex', []),
    ('explicit-boundary', ['--'], 'timex', ['', '中文😀 空格', '@字面', '--runs=literal', '--']),
    ('implicit-known-option-dual-ownership', [], 'timex', ['--runs', '2']),
    ('implicit-executable-extension', [], 'timex.exe' if os.name == 'nt' else 'timex', []),
]:
    journal, argv = root / (name + '.journal'), root / (name + '.argv.json')
    forwarded = ['--journal', str(journal), '--argv-json', str(argv), *suffix]
    # 原生 executable/argv[0] 分开传递：SCL 仍看到 timex 根名，应用目录中的 timex 则是独立夹具。
    command = ['timex', *prefix, spelling, *forwarded]
    result = subprocess.run(command, executable=str(runner), cwd=root, env=env, capture_output=True, timeout=30)
    expected_runs = 2 if name == 'implicit-known-option-dual-ownership' else 1
    actual = json.loads(argv.read_text(encoding='utf-8')) if argv.exists() else None
    runs = len(journal.read_text(encoding='utf-8').splitlines()) if journal.exists() else 0
    rows.append(dict(name=name, executable=str(runner), command=command, cwd=str(root), exit_code=result.returncode,
                     stdout=result.stdout.decode('utf-8', 'strict'), stderr=result.stderr.decode('utf-8', 'strict'),
                     expected_argv=forwarded, actual_argv=actual, actual_runs=runs,
                     passed=result.returncode == 0 and actual == forwarded and runs == expected_runs))
report = dict(executable=str(exe), sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),
              child=str(child), child_sha256=hashlib.sha256(child.read_bytes()).hexdigest(),
              records=rows, failed=sum(not row['passed'] for row in rows))
(root / 'summary.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps(report, ensure_ascii=False, indent=2))
raise SystemExit(int(bool(report['failed'])))
