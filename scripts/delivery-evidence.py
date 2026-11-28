"""F11 双平台归档来源检查：显式原始记录、Go实物元数据和发布源码等价核验。"""
import argparse
from datetime import datetime, timezone
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import fnmatch
import shlex
import subprocess
import sys

sys.dont_write_bytecode = True
spec = importlib.util.spec_from_file_location('installed_status', Path(__file__).with_name('installed-status.py'))
installed = importlib.util.module_from_spec(spec)
spec.loader.exec_module(installed)


def local_path(value):
    value = str(value).replace('\\', '/')
    if os.name == 'nt' and value.startswith('/mnt/') and len(value) > 7 and value[6] == '/':
        return Path(value[5].upper() + ':' + value[6:])
    if os.name != 'nt' and re.match(r'^[A-Za-z]:/', value):
        return Path('/mnt/' + value[0].lower() + value[2:])
    return Path(value)


def digest(path):
    return installed.sha256(local_path(path))


def git(repo, *args):
    return subprocess.check_output(['git', '-C', str(repo), *args])


def pointer(document, value):
    for part in value.strip('/').split('/') if value else []:
        part = part.replace('~1', '/').replace('~0', '~')
        document = document[int(part)] if isinstance(document, list) else document[part]
    return document


def evidence_json(evidence):
    path = local_path(evidence['path'])
    if digest(path) != evidence['sha256']:
        raise ValueError('原始证据hash不符')
    return json.loads(path.read_text(encoding='utf-8-sig'))


def original_binding(proof, entry):
    """字段路径必须明确指向原始SHA及同工件hash/路径，不从宽泛文本拼接。"""
    data = evidence_json(proof['document'])
    build_data = evidence_json(proof['buildDocument']) if proof.get('buildDocument') else data
    build = pointer(build_data, proof['buildPointer'])
    artifact = pointer(data, proof['artifactPointer'])
    if build != entry['sourceCommit']:
        raise ValueError('原始构建SHA不符')
    if str(pointer(artifact, proof['hashPointer'])).lower() != entry['sha256']:
        raise ValueError('原始同工件hash不符')
    path = proof.get('artifactPathKey') or str(pointer(artifact, proof['pathPointer']))
    if Path(path.replace('\\', '/')).name != entry['tool'] + ('.exe' if entry['platform'] == 'windows' else ''):
        raise ValueError('原始工件工具/平台文件名不符')
    if proof.get('buildDocument'):
        # 本批仅Newerx原记录将源SHA、观察记录拆开；必须同时回读原执行脚本和源SHA输出。
        if entry['tool'] != 'newerx' or proof['buildPointer'] != '/actualBuildSha':
            raise ValueError('不支持无明确链路的跨文件来源绑定')
        chain = proof['sourceChain']
        for document in (chain['sourceOutput'], chain['buildScript']):
            if digest(document['path']) != document['sha256']:
                raise ValueError('原始源链hash不符')
        source = local_path(chain['sourceOutput']['path']).read_text(encoding='utf-8-sig').strip()
        script = local_path(chain['buildScript']['path']).read_text(encoding='utf-8-sig')
        output_name = local_path(chain['sourceOutput']['path']).name
        directory = Path(path.replace('\\', '/')).parent.name
        if source != build or 'git rev-parse HEAD' not in script or output_name not in script or directory not in script:
            raise ValueError('原执行脚本、源SHA输出和工件输出目录缺少共同链路')
    return True


def go_metadata(path, entry):
    r = subprocess.run(['go', 'version', '-m', str(local_path(path))], capture_output=True, timeout=30)
    text = r.stdout.decode('utf-8', errors='strict')
    fields = dict(re.findall(r'^\s*build\s+(\S+?)=(.*)$', text, re.M))
    modulepath = re.search(r'^\s*path\s+(\S+)', text, re.M)
    if (r.returncode or not modulepath or modulepath[1] != 'github.com/xutils/xutils-go/cmd/' + entry['tool'] or
            fields.get('vcs.revision') != entry['sourceCommit'] or fields.get('vcs.modified') != 'false' or
            fields.get('GOOS') != entry['platform'] or fields.get('GOARCH') != 'amd64'):
        raise ValueError('Go实物构建metadata与工具/平台/SHA/干净状态不符')
    return dict(command=['go', 'version', '-m', str(local_path(path))], exitCode=r.returncode,
                stdout=text, stderr=r.stderr.decode('utf-8'), fields=fields)


def go_inputs(repo, sha, tool):
    """闭包包含两平台全部非测试文件、嵌入资源、模块锁；不依赖人为列单个主文件。"""
    names = git(repo, 'ls-tree', '-r', '--name-only', sha, 'xutils-go').decode().splitlines()
    module = git(repo, 'show', sha + ':xutils-go/go.mod').decode()
    prefix = re.search(r'^module\s+(\S+)', module, re.M)[1] + '/'
    if re.search(r'^\s*(replace|use)\b', module, re.M):
        raise ValueError('等价规则不支持replace/workspace；需另行完整证明')
    pending, packages, result = ['cmd/' + tool], set(), {}
    for n in ('xutils-go/go.mod', 'xutils-go/go.sum'):
        if n in names:
            result[n] = git(repo, 'rev-parse', sha + ':' + n).decode().strip()
    while pending:
        package = pending.pop()
        if package in packages:
            continue
        packages.add(package)
        base = 'xutils-go/' + package + '/'
        selected = [n for n in names if n.startswith(base) and '/' not in n[len(base):] and not n.endswith('_test.go')]
        if not selected:
            raise ValueError('本地依赖包缺输入：' + package)
        for n in selected:
            result[n] = git(repo, 'rev-parse', sha + ':' + n).decode().strip()
        for n in selected:
            if n.endswith('.go'):
                text = git(repo, 'show', sha + ':' + n).decode()
                pending += [s[len(prefix):] for s in re.findall(r'"([^"\n]+)"', text) if s.startswith(prefix)]
                for directive in re.findall(r'^\s*//go:embed\s+(.+)$', text, re.M):
                    # 不认识的复杂转义直接拒绝；当前两工具无复杂指令。保守包含目录全部资源。
                    if '\\' in directive or '`' in directive:
                        raise ValueError('等价规则不支持复杂embed转义')
                    for pattern in shlex.split(directive):
                        pattern = pattern.removeprefix('all:')
                        if pattern.startswith('/') or '..' in pattern.split('/'):
                            raise ValueError('非法embed输入')
                        matches = [p for p in names if p.startswith(base) and
                                   (fnmatch.fnmatchcase(p[len(base):], pattern) or
                                    p[len(base):].startswith(pattern.rstrip('/') + '/'))]
                        if not matches:
                            raise ValueError('embed资源输入缺失')
                        for p in matches:
                            result[p] = git(repo, 'rev-parse', sha + ':' + p).decode().strip()
    return result


def verify_equivalence(repo, entry, proof):
    kind = proof.get('kind')
    if not ((kind == 'go-transitive-inputs-v1' and entry['tool'] in ('portcheck', 'exitx')) or
            (kind == 'cpp-entire-tree-v1' and entry['tool'] == 'ownx')):
        raise ValueError('不支持的源码等价规则')
    tagsha = git(repo, 'rev-parse', entry['tag'] + '^{commit}').decode().strip()
    if proof.get('tagCommit') != tagsha or proof.get('actualBuildSha') != entry['sourceCommit']:
        raise ValueError('等价证明提交与清单不符')
    if kind == 'cpp-entire-tree-v1':
        # Ownx原验收SHA来自重排前分支：整个C++树（含测试、CMake、vcpkg锁）必须相等。
        at_tag = {'xutils-cpp': git(repo, 'rev-parse', tagsha + ':xutils-cpp').decode().strip()}
        at_build = {'xutils-cpp': git(repo, 'rev-parse', entry['sourceCommit'] + ':xutils-cpp').decode().strip()}
    else:
        at_tag = go_inputs(repo, tagsha, entry['tool'])
        at_build = go_inputs(repo, entry['sourceCommit'], entry['tool'])
    if not at_tag or at_tag != at_build or proof.get('inputs') != at_build:
        raise ValueError('全部构建输入不一致、缺失或证明伪造')
    return dict(ok=True, policy=proof['kind'], inputCount=len(at_build), tagCommit=tagsha,
                actualBuildSha=entry['sourceCommit'], inputs=at_build)


def verify_entry(repo, entry, inventory, run_identity=True):
    row = dict(tool=entry['tool'], platform=entry['platform'], version=entry['version'], path=entry['path'], ok=False)
    try:
        tool = next(t for t in inventory['tools'] if t['tool'] == entry['tool'])
        if (entry['version'] != tool['effectiveVersion'] or entry['tag'] != tool['tag'] or
                entry['tagCommit'] != tool['tagCommit'] or entry['platform'] not in ('windows', 'linux')):
            raise ValueError('工具/版本/标签/平台不符')
        if digest(entry['path']) != entry['sha256']:
            raise ValueError('归档实物hash不符')
        for document in entry.get('buildEvidence', []) + entry.get('historicalEvidence', []):
            if isinstance(document, dict) and 'path' in document and 'sha256' in document:
                if digest(document['path']) != document['sha256']:
                    raise ValueError('引用构建证据hash不符')
        # repo可以是worktree，git-dir显式从实际仓库解析，不能假设.git为目录。
        git_dir = local_path(git(repo, 'rev-parse', '--path-format=absolute', '--git-common-dir').decode().strip())
        status = installed.source_git_status(entry, inventory, git_dir)
        row['sourceGit'] = status
        if not status['versionMatches']:
            raise ValueError('实际构建提交版本不符')
        if not status['ancestor']:
            row['equivalence'] = verify_equivalence(repo, entry, entry.get('equivalence', {}))
        proof = entry['binding']
        if proof['kind'] == 'go-embedded':
            row['goMetadata'] = go_metadata(entry['path'], entry)
        elif proof['kind'] == 'original-json':
            original_binding(proof, entry)
        elif proof['kind'] == 'legacy-f09':
            normalized = dict(entry, path=str(local_path(entry['path'])))
            if not any(installed.binding_record(evidence_json(d), normalized) for d in proof['documents']):
                raise ValueError('F09原始结构化绑定失效')
        elif proof['kind'] == 'new-rebuild':
            original_binding(proof, entry)
            build = evidence_json(proof['document'])
            if (not build['sourceUnchanged'] or build['tag'] != entry['tag'] or build['tool'] != entry['tool'] or
                    build['platform'] != entry['platform'] or len(build['records']) != 4):
                raise ValueError('新补建记录不完整')
            if digest(build['sourceArchive']) != build['sourceArchiveSha256']:
                raise ValueError('源码归档hash不符')
            raw = git(repo, '-c', 'core.autocrlf=false', 'archive', entry['sourceCommit'], 'xutils-go')
            if hashlib.sha256(raw).hexdigest() != build['sourceArchiveSha256']:
                raise ValueError('源码归档不是声明的实际Git提交')
            commands = [r['command'] for r in build['records']]
            if commands[:3] != [['go', 'version'], ['go', 'test', './...'], ['go', 'vet', './...']]:
                raise ValueError('补建缺少完整Go test/vet门禁')
            if commands[3] != ['go', 'build', '-trimpath', '-ldflags', '-s -w', '-o', build['path'], './cmd/' + entry['tool']]:
                raise ValueError('补建Release命令/工具/路径不符')
            for record in build['records']:
                if record['exitCode'] != 0 or record['actualBuildSha'] != entry['sourceCommit']:
                    raise ValueError('补建门禁失败或错SHA')
                for stream in ('stdout', 'stderr'):
                    if digest(record[stream + 'Path']) != record[stream + 'Sha256']:
                        raise ValueError('补建原始双流hash不符')
        else:
            raise ValueError('未知来源证明类型')
        row['sourceBound'] = True
        if run_identity and entry['platform'] == installed.PLATFORM:
            row.update(installed.identity_probes(local_path(entry['path']), entry['tool']))
            model = json.loads(row['jsonProbe'].get('stdout', ''))
            if (installed.version(row['versionProbe'], entry['tool']) != entry['version'] or
                    row['helpProbe']['exitCode'] != 0 or not row['helpProbe'].get('stdout') or
                    model['tool'] != entry['tool'] or model['version'] != entry['version'] or digest(entry['path']) != entry['sha256']):
                raise ValueError('version/help/JSON同实物身份不符')
            row['identityOk'] = True
        row['ok'] = True
    except (ValueError, KeyError, OSError, subprocess.SubprocessError, StopIteration) as error:
        row['error'] = str(error)
    return row


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--repo', type=Path, required=True)
    p.add_argument('--manifest', type=Path, required=True)
    p.add_argument('--inventory', type=Path, required=True)
    p.add_argument('--output', type=Path, required=True)
    a = p.parse_args()
    manifest = json.loads(a.manifest.read_text(encoding='utf-8-sig'))
    inventory = json.loads(a.inventory.read_text(encoding='utf-8-sig'))
    entries = manifest['artifacts']
    pairs = {(e['tool'], e['platform']) for e in entries}
    expected = {(t, p) for t in installed.TOOLS for p in ('windows', 'linux')}
    if len(entries) != 60 or pairs != expected:
        raise ValueError('清单必须恰好覆盖30工具双平台60工件')
    rows = [verify_entry(a.repo.resolve(), e, inventory) for e in entries]
    report = dict(schemaVersion=1, checkedAt=datetime.now(timezone.utc).isoformat(), platform=installed.PLATFORM,
                  checkerCommit=git(a.repo, 'rev-parse', 'HEAD').decode().strip(), manifestSha256=digest(a.manifest),
                  tools=30, artifacts=rows, ok=all(r['ok'] for r in rows))
    with a.output.open('x', encoding='utf-8') as f:
        json.dump(report, f, ensure_ascii=False, indent=2)
    print(json.dumps(dict(ok=report['ok'], artifacts=len(rows), errors=[r for r in rows if not r['ok']]), ensure_ascii=False))
    return 0 if report['ok'] else 1


if __name__ == '__main__':
    sys.exit(main())
