"""F11：从明确 Git 发布提交补建 Go 归档，保全原始双流及源码快照。"""
import argparse
from datetime import datetime, timezone
import hashlib
import io
import json
import os
from pathlib import Path
import platform
import subprocess
import tarfile


def digest(p):
    return hashlib.sha256(Path(p).read_bytes()).hexdigest()


def save(p, value):
    p.write_text(json.dumps(value, ensure_ascii=False, indent=2), encoding='utf-8')


def command(argv, cwd, root, name, sha, env):
    start = datetime.now(timezone.utc).isoformat()
    result = subprocess.run(argv, cwd=cwd, env=env, capture_output=True)
    out, err = root / (name + '.stdout'), root / (name + '.stderr')
    out.write_bytes(result.stdout)
    err.write_bytes(result.stderr)
    row = dict(command=argv, cwd=str(cwd), actualBuildSha=sha, platform=platform.platform(),
               startedAt=start, finishedAt=datetime.now(timezone.utc).isoformat(), exitCode=result.returncode,
               environment={k: env[k] for k in ('GOWORK', 'CGO_ENABLED', 'GOOS', 'GOARCH') if k in env},
               stdoutPath=str(out), stdoutSha256=digest(out), stderrPath=str(err), stderrSha256=digest(err))
    save(root / (name + '.json'), row)
    if result.returncode:
        raise RuntimeError(f'{name} 退出 {result.returncode}；原始记录已保存')
    return row


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--repo', type=Path, required=True)
    p.add_argument('--output', type=Path, required=True)
    p.add_argument('--tool', choices=['emptyx', 'exitx'], required=True)
    p.add_argument('--source-root', type=Path, help='Linux可用本批私有原生文件系统目录')
    p.add_argument('--ref', help='实际构建提交；缺省为产品标签，非标签构建须另附全部输入等价证明')
    a = p.parse_args()
    root = a.output.resolve()
    root.mkdir(parents=True, exist_ok=False)
    version = {'emptyx': '0.4.2', 'exitx': '0.4.1'}[a.tool]
    tag = f'{a.tool}-v{version}'
    sha = subprocess.check_output(['git', '-C', str(a.repo), 'rev-parse', (a.ref or tag) + '^{commit}'], text=True).strip()
    archive = subprocess.check_output(['git', '-C', str(a.repo), '-c', 'core.autocrlf=false', 'archive', sha, 'xutils-go'])
    archive_path = root / 'source.tar'
    archive_path.write_bytes(archive)
    source = a.source_root.resolve() if a.source_root else root / 'source'
    source.mkdir()
    with tarfile.open(fileobj=io.BytesIO(archive)) as tar:
        tar.extractall(source, filter='data')
    snapshot = {str(f.relative_to(source)).replace('\\', '/'): digest(f) for f in source.rglob('*') if f.is_file()}
    save(root / 'source-files.json', snapshot)
    env = dict(os.environ, GOWORK='off', CGO_ENABLED='0')
    env.pop('GOOS', None)
    env.pop('GOARCH', None)
    cwd = source / 'xutils-go'
    records = [command(['go', 'version'], cwd, root, 'toolchain', sha, env),
               command(['go', 'test', './...'], cwd, root, 'go-test', sha, env),
               command(['go', 'vet', './...'], cwd, root, 'go-vet', sha, env)]
    env.update(GOOS='windows' if os.name == 'nt' else 'linux', GOARCH='amd64')
    target = root / (a.tool + ('.exe' if os.name == 'nt' else ''))
    records.append(command(['go', 'build', '-trimpath', '-ldflags', '-s -w', '-o', str(target), './cmd/' + a.tool],
                           cwd, root, 'release-build', sha, env))
    after = {str(f.relative_to(source)).replace('\\', '/'): digest(f) for f in source.rglob('*') if f.is_file()}
    if after != snapshot:
        raise RuntimeError('构建过程修改了源码快照')
    save(root / 'build-manifest.json', dict(schemaVersion=1, tool=a.tool, version=version, tag=tag,
         actualBuildSha=sha, origin='F11新补建；不是历史原件', builtAt=datetime.now(timezone.utc).isoformat(),
         platform=env['GOOS'], path=str(target), sha256=digest(target), sourceArchive=str(archive_path),
         sourceArchiveSha256=digest(archive_path), sourceFiles=str(root / 'source-files.json'), sourceDirectory=str(source), sourceUnchanged=True,
         toolchain=(root / 'toolchain.stdout').read_text(), records=records))
    print(json.dumps(dict(tool=a.tool, sha=sha, artifact=str(target), sha256=digest(target)), ensure_ascii=False))


if __name__ == '__main__':
    main()
