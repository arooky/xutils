"""消费实际产物生成的Bash/PowerShell脚本，核对默认入口候选。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess

p = argparse.ArgumentParser()
p.add_argument('--exe', required=True)
p.add_argument('--out', required=True)
p.add_argument('--bash', required=True)
p.add_argument('--pwsh', required=True)
a = p.parse_args()
exe = Path(a.exe).resolve()
root = Path(a.out).resolve()
assert not root.exists(), '拒绝覆盖证据'
root.mkdir(parents=True)
fixture = root / 'files'
fixture.mkdir()
for name in ['README.txt', 'convert', '--example', '中文 空格.txt']:
    (fixture / name).write_text('sample', encoding='utf-8')
cases = [
    ('encx --files0-f', ['--files0-from'], []),
    ('encx find --files0-f', ['--files0-from'], []),
    ('encx --files0-from R', ['README.txt'], ['inspect']),
    ('encx convert --files0-f', [], ['--files0-from']),
    ('encx newline --files0-f', [], ['--files0-from']),
    ('encx ', ['inspect', 'README.txt'], []),
    ('encx --expect-encoding u', ['utf-8'], []),
    ('encx README.txt --expect-n', ['--expect-newline'], []),
    ('encx --exclude convert R', ['README.txt'], []),
    ('encx -- con', ['convert'], []),
    ('encx -- --ex', ['--example'], ['--expect-encoding', '--exclude']),
    ('encx inspect -- --ex', ['--example'], ['--expect-encoding', '--exclude']),
    ('encx --expect-newline cr', ['cr', 'crlf'], []),
    ('encx convert --to cp', ['cp932', 'cp1252'], []),
    ('encx man ', [], ['README.txt', 'convert']),
    ('encx completion b', ['bash'], ['README.txt']),
]
for shell in ['bash', 'pwsh']:
    cp = subprocess.run([str(exe), 'completion', shell], capture_output=True, timeout=10)
    assert cp.returncode == 0 and not cp.stderr
    (root / ('encx.' + ('ps1' if shell == 'pwsh' else 'bash'))).write_bytes(cp.stdout)
rows = []
bash_code = 'cd "$1" || exit; source "$2" || exit; COMP_LINE="$3"; COMP_POINT=${#COMP_LINE}; COMPREPLY=(); _encx_complete; printf "%s\\0" "${COMPREPLY[@]}"'
for line, required, forbidden in cases:
    cp = subprocess.run([a.bash, '--noprofile', '--norc', '-c', bash_code, 'encx-test', fixture.as_posix(), (root / 'encx.bash').as_posix(), line], capture_output=True, env={**os.environ, 'LC_ALL': 'C.UTF-8'}, timeout=10)
    values = [x for x in cp.stdout.decode('utf-8').split('\0') if x]
    ok = cp.returncode == 0 and not cp.stderr and all(x in values for x in required) and all(x not in values for x in forbidden)
    rows.append(dict(shell='bash', line=line, values=values, passed=ok, stderr=cp.stderr.decode('utf-8')))
(root / 'cases.json').write_text(json.dumps([x[0] for x in cases]), encoding='utf-8')
(root / 'consume.ps1').write_text(r"""param($Root)
$ErrorActionPreference='Stop'
. (Join-Path $Root 'encx.ps1')
Set-Location (Join-Path $Root 'files')
$cases = Get-Content (Join-Path $Root 'cases.json') -Raw | ConvertFrom-Json
$results = foreach($line in $cases) {
    $result = TabExpansion2 -inputScript $line -cursorColumn $line.Length
    @{line=$line;values=@($result.CompletionMatches | ForEach-Object {$_.ListItemText})}
}
ConvertTo-Json -InputObject @($results) -Depth 6 -Compress
""", encoding='utf-8')
cp = subprocess.run([a.pwsh, '-NoProfile', '-File', str(root / 'consume.ps1'), str(root)], capture_output=True, timeout=20)
assert cp.returncode == 0, cp.stderr.decode('utf-8')
outputs = json.loads(cp.stdout)
assert len(outputs) == len(cases)
for output, (line, required, forbidden) in zip(outputs, cases):
    values = output['values']
    rows.append(dict(shell='pwsh', line=line, values=values, passed=all(x in values for x in required) and all(x not in values for x in forbidden)))
report = dict(artifact=str(exe), sha256=hashlib.sha256(exe.read_bytes()).hexdigest(), passed=sum(x['passed'] for x in rows), failed=sum(not x['passed'] for x in rows), records=rows)
with (root / 'summary.json').open('x', encoding='utf-8') as f:
    json.dump(report, f, ensure_ascii=False, indent=2)
print(report['passed'], '通过', report['failed'], '失败')
raise SystemExit(1 if report['failed'] else 0)
