"""原生产物的首参数、响应文件与工件隔离回归；保留每例原始字节。"""
import argparse, base64, hashlib, json, os, subprocess
from pathlib import Path

p = argparse.ArgumentParser(description=__doc__)
p.add_argument('executable', type=Path)
p.add_argument('--fixtures', type=Path, required=True)
p.add_argument('--report', type=Path, required=True)
a = p.parse_args()
exe, root = a.executable.resolve(), a.fixtures.resolve()
root.mkdir(parents=True, exist_ok=False)
for name, value in [('jsoncheck', '{"name":"文件中文😀"}'), ('jsoncheck.exe', '{}'), ('other.json', '[]'), ('@literal', '{}'), ('--json', '{}')]:
    (root / name).write_text(value, encoding='utf-8')
(root / 'args.rsp').write_text('jsoncheck\n--json\n', encoding='utf-8')
(root / 'cycle.rsp').write_text('@cycle.rsp\n', encoding='utf-8')
(root / 'a.rsp').write_text('@b.rsp\n', encoding='utf-8')
(root / 'b.rsp').write_text('@a.rsp\n', encoding='utf-8')
(root / 'quoted.rsp').write_text('# 注释\n"jsoncheck"\n--json\n', encoding='utf-16')
(root / 'repeat.rsp').write_text('@args.rsp\nother.json\n', encoding='utf-8')
cases = [
    ('同名首路径', ['jsoncheck', '--json'], 0, ['jsoncheck']),
    ('同名首路径多文件', ['jsoncheck', 'other.json', '--json'], 0, ['jsoncheck', 'other.json']),
    ('同名首路径stdin不能混用', ['jsoncheck', '-', '--json'], 2, None),
    ('同名首路径不被man吞掉', ['jsoncheck', '--man'], 2, None),
    ('同名首路径不被completion吞掉', ['jsoncheck', '--completion', 'bash'], 2, None),
    ('同名exe路径', ['jsoncheck.exe', '--json'], 0, ['jsoncheck.exe']),
    ('响应文件同名路径', ['@args.rsp'], 0, ['jsoncheck']),
    ('物理分隔逐字保留', ['--json', '--', 'jsoncheck', '@literal', '--json'], 0, ['jsoncheck', '@literal', '--json']),
    ('未知选项不变文件', ['--json', '--bogus', '--', 'jsoncheck'], 2, None),
    ('显式stdin', ['--json', '-'], 0, ['-']),
    ('省略stdin', ['--json'], 0, ['-']),
    ('自引用响应文件', ['--json', '@cycle.rsp'], 2, None),
    ('互引用响应文件', ['@a.rsp'], 2, None),
    ('响应文件BOM与引号', ['@quoted.rsp'], 0, ['jsoncheck']),
    ('嵌套响应文件', ['@repeat.rsp'], 0, ['jsoncheck', 'other.json']),
    ('缺失响应文件', ['@missing.rsp'], 2, None),
    ('目录响应文件', ['@.'], 2, None),
]
if os.name != 'nt':
    os.mkfifo(root / 'pipe.rsp')
    (root / 'linked.rsp').symlink_to('args.rsp')
    cases += [('FIFO响应文件', ['@pipe.rsp'], 2, None), ('响应普通文件链接', ['@linked.rsp'], 0, ['jsoncheck'])]
rows = []
for name, args, expected, sources in cases:
    r = subprocess.run([str(exe), *args], cwd=root, input=b'{"stdin":true}', capture_output=True, timeout=10)
    valid = r.returncode == expected
    if sources is not None:
        try:
            documents = [json.loads(line) for line in r.stdout.decode('utf-8', 'strict').splitlines()]
            valid &= [item['result']['source'] for item in documents] == sources and all(item['ok'] for item in documents) and not r.stderr
        except (ValueError, KeyError, TypeError):
            valid = False
    rows.append(dict(name=name, command=[str(exe), *args], cwd=str(root), expected=expected, exit=r.returncode,
        stdout_base64=base64.b64encode(r.stdout).decode(), stderr_base64=base64.b64encode(r.stderr).decode(), passed=bool(valid)))
a.report.write_text(json.dumps(dict(executable=str(exe), sha256=hashlib.sha256(exe.read_bytes()).hexdigest(), platform=os.name,
    completed=True, records=rows, passed=sum(x['passed'] for x in rows), failed=sum(not x['passed'] for x in rows)), ensure_ascii=False, indent=2), encoding='utf-8')
print(f"{sum(x['passed'] for x in rows)}/{len(rows)} passed")
raise SystemExit(0 if all(x['passed'] for x in rows) else 1)
