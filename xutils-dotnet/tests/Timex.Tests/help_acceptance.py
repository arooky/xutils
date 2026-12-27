"""实际消费当前帮助及九条示例；只在私有目录运行Git和生成文档。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess

p = argparse.ArgumentParser(description=__doc__)
p.add_argument('executable', type=Path)
p.add_argument('--out', required=True, type=Path)
a = p.parse_args()
exe, root = a.executable.resolve(), a.out.resolve()
root.mkdir(parents=True, exist_ok=False)
env = {**os.environ, 'HOME': str(root), 'USERPROFILE': str(root), 'NO_COLOR': '1',
       'GIT_CONFIG_NOSYSTEM': '1', 'GIT_CONFIG_GLOBAL': os.devnull}
for name in list(env):
    if name.startswith('GIT_') and name not in ('GIT_CONFIG_NOSYSTEM', 'GIT_CONFIG_GLOBAL'):
        del env[name]
rows = []
flags = subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0

def call(name, args):
    r = subprocess.run([str(exe), *args], cwd=root, env=env, capture_output=True,
                       creationflags=flags, timeout=30)
    (root / (name + '.stdout')).write_bytes(r.stdout)
    (root / (name + '.stderr')).write_bytes(r.stderr)
    text = r.stdout.decode('utf-8', 'strict')
    assert (r.stderr.startswith(b"git version ") if name == "forward" else not r.stderr), (name, r)
    assert r.returncode == 0 and not r.stdout.startswith(b'\xef\xbb\xbf'), (name, r)
    return text

help_text = call('help', ['-h'])
expected = ['timex -- git --version', 'timex --runs 5 --warmup 1 -- git --version',
            'timex --timeout 5s -- git --version',
            'timex --min-time 500ms --max-runs 20 -- git --version',
            'timex --json -- git --version',
            'timex --json --discard-child-output -- git --version',
            'timex --json --child-output-dir . -- git --version',
            'timex --completion bash > timex-completion.bash', 'timex --man > timex.1']
declared = [line.strip() for line in help_text.splitlines() if line.startswith('  timex ')][3:]
assert declared == expected, declared
assert '必须用 -- 分隔被测命令及其参数' in help_text and '子进程输出转到 stderr，stdout 只写一份报告' in help_text
assert '查看版本' in help_text and '查看用法和示例' in help_text
assert 'envelope' not in help_text and '标准流读写失败' not in help_text and '退出码表' not in help_text
rows.append(dict(name='帮助示例清单与参数建议', passed=True))
for name, args, count in [
    ('single', ['--', 'git', '--version'], 1),
    ('warmup', ['--runs', '5', '--warmup', '1', '--', 'git', '--version'], 6),
    ('timeout', ['--timeout', '5s', '--', 'git', '--version'], 1),
    ('sampling', ['--min-time', '500ms', '--max-runs', '20', '--', 'git', '--version'], None)]:
    text = call(name, args)
    seen = sum(line.startswith('git version ') for line in text.splitlines())
    assert (seen == count if count is not None else 1 <= seen <= 20) and 'Command:' in text, (name, text)
    rows.append(dict(name=name, passed=True, child_runs=seen))
for name, options in [('forward', []), ('discard', ['--discard-child-output']), ('split', ['--child-output-dir', '.'])]:
    body = json.loads(call(name, ['--json', *options, '--', 'git', '--version']))
    assert body['ok'] and body['result']['timings'][0]['exit_code'] == 0
    assert body['result']['child_output'] == dict(forward='stderr', discard='discard', split='files')[name]
    if name == 'split':
        assert (root/'stdout.bin').read_bytes().startswith(b'git version ') and not (root/'stderr.bin').read_bytes()
    else:
        assert not (root/'stdout.bin').exists() and not (root/'stderr.bin').exists()
    rows.append(dict(name=name, passed=True))
completion = call('completion', ['--completion', 'bash'])
assert completion.startswith('# timex') and 'complete -o filenames' in completion
(root / 'timex-completion.bash').write_text(completion, encoding='utf-8')
rows.append(dict(name='补全生成示例', passed=True))
manual = call('manual', ['--man'])
assert manual.startswith('.TH TIMEX 1') and '0.8.0' in manual
(root / 'timex.1').write_text(manual, encoding='utf-8')
rows.append(dict(name='手册生成示例', passed=True))
r = subprocess.run(['git', 'init', '-q'], cwd=root, env=env, capture_output=True, creationflags=flags, timeout=15)
assert r.returncode == 0 and not r.stderr
body = json.loads(call('manual-json', ['--json', '--runs', '3', '--', 'git', 'diff', '--quiet']))
assert body['ok'] and body['version'] == '0.8.0' and body['result']['runs'] == 3
rows.append(dict(name='手册静默JSON示例', passed=True))
result = dict(executable=str(exe), sha256=hashlib.sha256(exe.read_bytes()).hexdigest(), records=rows,
              passed=len(rows), failed=0)
(root / 'summary.json').write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps(result, ensure_ascii=False, indent=2))
