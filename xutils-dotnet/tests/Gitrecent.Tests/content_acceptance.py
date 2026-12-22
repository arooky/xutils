"""在隔离仓库中验证索引原件，保存实物原始双流和 Git 对照。"""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import subprocess

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('executable', type=Path)
parser.add_argument('--fixtures', type=Path, required=True)
parser.add_argument('--report', type=Path, required=True)
args = parser.parse_args()
exe = args.executable.resolve()
root = args.fixtures.resolve()
repo = root / '中 文'
repo.mkdir(parents=True)
(root / 'template').mkdir()
env = {k: os.environ[k] for k in ('PATH', 'SystemRoot', 'WINDIR', 'TEMP', 'TMP', 'DOTNET_ROOT') if k in os.environ}
env.update(HOME=str(root), USERPROFILE=str(root), XDG_CONFIG_HOME=str(root), GIT_CONFIG_GLOBAL=os.devnull,
           GIT_CONFIG_NOSYSTEM='1', GIT_TEMPLATE_DIR=str(root / 'template'), NO_COLOR='1')
rows = []


def record(cmd, code, out, err, ok):
    rows.append(dict(command=cmd, exit=code, stdout_base64=base64.b64encode(out).decode(),
                     stderr_base64=base64.b64encode(err).decode(), passed=ok))
    assert ok, (cmd, code, out[:200], err[:500])


def git(*cmd, data=b''):
    argv = ['git', '-c', 'commit.gpgSign=false', '-c', 'user.name=测试', '-c', 'user.email=x@example.invalid', *cmd]
    r = subprocess.run(argv, cwd=repo, env=env, input=data, capture_output=True, timeout=20)
    record(argv, r.returncode, r.stdout, r.stderr, r.returncode == 0)
    return r.stdout


def query(*cmd, code=0, data=b'', cwd=None):
    index = repo / '.git/index'
    before = index.read_bytes(), index.stat().st_mtime_ns
    r = subprocess.run([str(exe), *cmd], cwd=cwd or repo, env=env, input=b'ignored', capture_output=True, timeout=35)
    record(cmd, r.returncode, r.stdout, r.stderr,
           r.returncode == code and r.stdout == data and bool(r.stderr) == bool(code))
    assert before == (index.read_bytes(), index.stat().st_mtime_ns)


def original(name, data):
    entry = git('--literal-pathspecs', 'ls-files', '--stage', '-z', '--', name)
    header, path = entry.split(b'\t', 1)
    assert path == name.encode() + b'\0'
    oid = header.split()[1].decode()
    assert git('--no-replace-objects', 'cat-file', 'blob', oid) == data
    query('--staged-content=' + name, data=data)
    return oid


def check():
    git('init', '-q', '-b', 'main')
    (repo / 'README.md').write_bytes(b'one\n')
    git('add', '--', 'README.md')
    (repo / 'README.md').write_bytes(b'one\ntwo\nthree\n')
    old = original('README.md', b'one\n')
    query('--staged', '--files-only', '--existing', '-0', data=b'README.md\0')
    assert (repo / 'README.md').read_bytes() == b'one\ntwo\nthree\n'
    (repo / 'sub').mkdir()
    query('--repo', str(repo / 'sub'), '--staged-content', 'README.md', data=b'one\n', cwd=root)
    query('--staged-content', 'readme.md', code=4)
    query('--staged-content', '../README.md', code=3)
    query('--staged-content', 'README.md', '--staged', code=2)
    (repo / 'intent').write_bytes(b'new')
    git('add', '-N', '--', 'intent')
    query('--staged-content', 'intent', code=4)
    git('rm', '-q', '--cached', '--', 'intent')
    git('commit', '-qm', '起点')
    git('mv', 'README.md', '改 名')
    (repo / 'README.md').write_bytes(b'rebuilt')
    query('--staged-content', 'README.md', code=4)
    original('改 名', b'one\n')
    git('add', '--', 'README.md')
    original('README.md', b'rebuilt')
    git('rm', '-qf', 'README.md')
    query('--staged-content', 'README.md', code=4)

    data = b'\xff\x00\r\n' + '中文'.encode() + bytes(range(256))
    blob = git('hash-object', '-w', '--stdin', data=data).strip().decode()
    empty = git('hash-object', '-w', '--stdin').strip().decode()
    names = ['src/中 文', '-', '--help', '--json', '--', '@literal', 'a=b']
    if os.name != 'nt':
        names.extend([':x', ':(glob)**', 'a\nb\t\r', 'a\\b', '*', ' [a] '])
    for name in names:
        git('update-index', '--add', '--cacheinfo', '100755', blob, name)
        original(name, data)
    query('--staged-content', '@literal', data=data)
    (repo / 'response').write_text('--staged-content @literal', encoding='utf-8')
    query('@response', data=data)
    query('--staged-content', '-', data=data)
    query('--staged-content', 'src', code=3)
    if os.name == 'nt':
        query('--staged-content', 'src\\中 文', data=data)
    git('update-index', '--skip-worktree', 'src/中 文')
    query('--staged-content', 'src/中 文', data=data, cwd=repo / 'sub')
    git('update-index', '--add', '--cacheinfo', '100644', empty, 'empty')
    original('empty', b'')
    (repo / '.gitattributes').write_bytes(b'*.bin filter=fail diff=fail\n')
    git('config', 'filter.fail.required', 'true')
    git('config', 'filter.fail.smudge', 'exit 42')
    git('config', 'diff.fail.textconv', 'exit 43')
    git('update-index', '--add', '--cacheinfo', '100644', blob, 'file.bin')
    git('replace', blob, old)
    assert git('cat-file', 'blob', blob) == b'one\n'
    original('file.bin', data)
    git('replace', '-d', blob)
    git('update-index', '--add', '--cacheinfo', '120000', blob, 'link')
    git('update-index', '--add', '--cacheinfo', '160000', git('rev-parse', 'HEAD').strip().decode(), 'module')
    for name in ['link', 'module']:
        query('--staged-content', name, code=3)
    git('update-index', '--add', '--cacheinfo', '100644', 'a' * 40, 'absent')
    query('--staged-content', 'absent', code=4)
    git('update-index', '--index-info', data=f'100644 {old} 2\tconflict\n100644 {blob} 3\tconflict\n'.encode())
    query('--staged-content', 'conflict', code=1)
    query('--staged-content', 'file.bin', data=data)

    with (root / 'out.bin').open('wb') as target:
        cmd = ['--staged-content', 'file.bin']
        r = subprocess.run([str(exe), *cmd], cwd=repo, env=env, stdout=target, stderr=subprocess.PIPE, timeout=35)
    content = (root / 'out.bin').read_bytes()
    record(cmd, r.returncode, content, r.stderr, r.returncode == 0 and content == data and not r.stderr)
    read_fd, write_fd = os.pipe()
    os.close(read_fd)
    with os.fdopen(write_fd, 'wb') as pipe:
        r = subprocess.run([str(exe), *cmd], cwd=repo, env=env, stdout=pipe, stderr=subprocess.PIPE, timeout=35)
    record(cmd, r.returncode, b'', r.stderr, r.returncode == 1 and bool(r.stderr))
    if os.name == 'posix':
        import pty
        master, slave = pty.openpty()
        try:
            r = subprocess.run([str(exe), *cmd], cwd=repo, env=env, stdout=slave, stderr=subprocess.PIPE, timeout=35)
            os.set_blocking(master, False)
            try:
                out = os.read(master, 1024)
            except BlockingIOError:
                out = b''
            record(cmd, r.returncode, out, r.stderr, r.returncode == 2 and not out and '管道'.encode() in r.stderr)
        finally:
            os.close(master)
            os.close(slave)


complete = False
try:
    check()
    complete = True
finally:
    args.report.write_text(json.dumps(dict(executable=str(exe), sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),
                                           completed=complete, records=rows), ensure_ascii=False, indent=2), encoding='utf-8')
print(f'逐字节验收通过，共 {len(rows)} 次调用。')
