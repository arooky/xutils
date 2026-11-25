import argparse, base64, hashlib, json, os, subprocess
from pathlib import Path

p = argparse.ArgumentParser()
p.add_argument('executable', type=Path)
p.add_argument('--fixtures', type=Path, required=True)
p.add_argument('--report', type=Path, required=True)
a = p.parse_args()
root = a.fixtures.resolve()
root.mkdir(parents=True, exist_ok=False)
exe = a.executable.resolve()
env = {k: v for k, v in os.environ.items() if not k.startswith('GIT_')}
empty = root / 'empty-config'
empty.write_text('', encoding='utf-8')
(root / 'empty-hooks').mkdir()
(root / 'empty-template').mkdir()
env.update(GIT_CONFIG_GLOBAL=str(empty), GIT_CONFIG_SYSTEM=str(empty), GIT_CONFIG_NOSYSTEM='1', GIT_TEMPLATE_DIR=str(root / 'empty-template'), HOME=str(root), USERPROFILE=str(root), XDG_CONFIG_HOME=str(root), NO_COLOR='1', DOTNET_DbgEnableMiniDump='0', COMPlus_DbgEnableMiniDump='0')

def git(repo, *args):
    r = subprocess.run(['git', '-C', str(repo), '-c', 'core.hooksPath=' + str(root / 'empty-hooks'), *args], env=env, capture_output=True, timeout=15)
    assert r.returncode == 0, r.stderr
    return r.stdout.decode('utf-8').strip()

outer = root / 'outer'
outer.mkdir()
repos = [outer, outer / 'gitrecent', outer / 'gitrecent.exe']
for i, repo in enumerate(repos):
    repo.mkdir(exist_ok=True)
    git(repo, 'init', '-q', '-b', 'master')
    (repo / '中文 文件.txt').write_text(str(i), encoding='utf-8')
    git(repo, 'add', '--', '中文 文件.txt')
    git(repo, '-c', 'user.name=合成作者', '-c', 'user.email=probe@example.invalid', 'commit', '-q', '-m', f'独立仓库{i}')
heads = [git(repo, 'rev-parse', 'HEAD') for repo in repos]
(outer / 'self.rsp').write_text('@self.rsp', encoding='utf-8')
(outer / 'a.rsp').write_text('@b.rsp', encoding='utf-8')
(outer / 'b.rsp').write_text('@a.rsp', encoding='utf-8')
for i in range(1500):
    (outer / f'deep{i}.rsp').write_text(f'@deep{i+1}.rsp' if i < 1499 else '--limit 1', encoding='utf-8')
(outer / 'ordinary.rsp').write_text('\ufeff# 整行注释\n"gitrecent"\n--author "合成作者"\n--\n"中文 文件.txt"\n', encoding='utf-8')
rows = []

def run(name, args, head=None, expected=0):
    row = dict(name=name, args=args, expected=expected, passed=False)
    try:
        r = subprocess.run([str(exe), *args], cwd=outer, env=env, capture_output=True, timeout=6)
        row.update(exit=r.returncode, stdout_base64=base64.b64encode(r.stdout).decode(), stderr_base64=base64.b64encode(r.stderr).decode())
        v = json.loads(r.stdout.decode('utf-8', 'strict'))
        row['passed'] = r.returncode == expected and not r.stderr and (v['ok'] and v['result']['head'] == head if head else not v['ok'] and v['error']['code'] == 'usage')
    except (subprocess.TimeoutExpired, ValueError, KeyError, UnicodeError) as e:
        row['reason'] = type(e).__name__
    rows.append(row)
    a.report.write_text(json.dumps(dict(executable=str(exe), sha256=hashlib.sha256(exe.read_bytes()).hexdigest(), heads=heads, records=rows, passed=sum(x['passed'] for x in rows), failed=sum(not x['passed'] for x in rows)), ensure_ascii=False, indent=2), encoding='utf-8')

for i, name in enumerate(['gitrecent', 'gitrecent.exe'], 1):
    run('同名仓库首参数-' + name, [name, '--json'], heads[i])
    run('同名仓库路径筛选-' + name, [name, '--json', '--', '中文 文件.txt'], heads[i])
    run('显式相对路径对照-' + name, ['./' + name, '--json'], heads[i])
run('自引用', ['--json', '@self.rsp'], expected=2)
run('互引用', ['--json', '@a.rsp'], expected=2)
run('深层1500', ['--json', '@deep0.rsp'], heads[0])
run('官方分词BOM注释和分隔', ['--json', '@ordinary.rsp'], heads[1])
run('缺失响应文件', ['--json', '@missing.rsp'], expected=2)
run('目录不是响应文件', ['--json', '@gitrecent'], expected=2)
if os.name == 'posix':
    (outer / 'regular-link.rsp').symlink_to(outer / 'ordinary.rsp')
    (outer / 'directory-link.rsp').symlink_to(outer / 'gitrecent', target_is_directory=True)
    os.mkfifo(outer / 'fifo.rsp')
    (outer / 'fifo-link.rsp').symlink_to(outer / 'fifo.rsp')
    run('普通文件链接', ['--json', '@regular-link.rsp'], heads[1])
    for name in ['directory-link.rsp', 'fifo.rsp', 'fifo-link.rsp']:
        run('非普通响应文件-' + name, ['--json', '@' + name], expected=2)
for name in ['gitrecent', 'gitrecent.exe']:
    r = subprocess.run([str(exe), name], cwd=outer, env=env, capture_output=True, timeout=6)
    row = dict(name='同名仓库人类轨-' + name, args=[name], exit=r.returncode, stdout_base64=base64.b64encode(r.stdout).decode(), stderr_base64=base64.b64encode(r.stderr).decode())
    text = r.stdout.decode('utf-8', 'strict')
    row['passed'] = r.returncode == 0 and not r.stderr and f'独立仓库{1 if name == "gitrecent" else 2}' in text and '独立仓库0' not in text
    rows.append(row)
a.report.write_text(json.dumps(dict(executable=str(exe), sha256=hashlib.sha256(exe.read_bytes()).hexdigest(), completed=True, heads=heads, records=rows, passed=sum(x['passed'] for x in rows), failed=sum(not x['passed'] for x in rows)), ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps(dict(passed=sum(x['passed'] for x in rows), failed=sum(not x['passed'] for x in rows)), ensure_ascii=False))
raise SystemExit(int(any(not x['passed'] for x in rows)))
