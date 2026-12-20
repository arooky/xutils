"""F09 只读外部 PATH 与明确归档实物审计。原型来自20261123-remediation，仅保留必要职责。"""
import argparse
import base64
from collections import Counter
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

from importlib.util import module_from_spec, spec_from_file_location

sys.dont_write_bytecode = True

_spec = spec_from_file_location('version_index', Path(__file__).with_name('version-index.py'))
_module = module_from_spec(_spec)
_spec.loader.exec_module(_module)
TOOLS = _module.TOOLS
_probe_spec = spec_from_file_location('consume_distribution', Path(__file__).with_name('consume-distribution.py'))
_probes = module_from_spec(_probe_spec)
_probe_spec.loader.exec_module(_probes)
PLATFORM = 'windows' if os.name == 'nt' else 'linux' if sys.platform.startswith('linux') else sys.platform


def sha256(path):
    with Path(path).open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()


def native(path):
    # 不执行脚本、批处理、shell函数、别名或任意清单中新增的工具名。
    with Path(path).open('rb') as f:
        magic = f.read(4)
    return magic[:2] == b'MZ' if PLATFORM == 'windows' else magic == b'\x7fELF'


def probe(path, arguments, timeout=10, cwd=None):
    command = [str(path), *arguments]
    options = {'creationflags': subprocess.CREATE_NO_WINDOW} if os.name == 'nt' else {'start_new_session': True}
    try:
        r = subprocess.run(command, cwd=cwd, input=b'', capture_output=True, timeout=timeout, **options)
        return {'command': command, 'exitCode': r.returncode, 'stdout': r.stdout.decode('utf-8-sig', errors='replace'),
                'stderr': r.stderr.decode('utf-8-sig', errors='replace'),
                'stdoutBase64': base64.b64encode(r.stdout).decode('ascii'), 'stderrBase64': base64.b64encode(r.stderr).decode('ascii')}
    except subprocess.TimeoutExpired as e:
        return {'command': command, 'exitCode': 124, 'timedOut': True,
                'stdoutBase64': base64.b64encode(e.stdout or b'').decode('ascii'),
                'stderrBase64': base64.b64encode(e.stderr or b'').decode('ascii')}
    except OSError as e:
        return {'command': command, 'exitCode': None, 'osError': e.errno}


def version(response, tool):
    match = re.fullmatch(re.escape(tool) + r'\s+(\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]+)?)', response.get('stdout', '').strip())
    return match[1] if match and response['exitCode'] == 0 else None


def provenance(digest, tool, archive_rows):
    candidates = [a for a in archive_rows if a['tool'] == tool and a['platform'] == PLATFORM and a.get('verified')]
    matched = [a for a in candidates if a['sha256'] == digest]
    if matched:
        return 'archive-match', [a['path'] for a in matched]
    return ('archive-mismatch' if candidates else 'insufficient-evidence'), []


def binding_record(value, entry, inherited_build=None):
    """只接受同一结构化工件的hash/build绑定；文本中分别出现不构成证明。"""
    if isinstance(value, dict):
        build_keys = ('buildSHA', 'buildSha', 'build_sha', 'actualBuildSha', 'actual_build_and_full_test_sha', 'actual_build_and_full_tests_sha', 'source_sha', 'builtFrom', 'sourceSha')
        build = next((value[k] for k in build_keys if isinstance(value.get(k), str)), inherited_build)
        path = value.get('path', value.get('preservedPath', ''))
        if 'sha256' in value and path and re.fullmatch(r'[0-9a-f]{40}', str(value.get('sha', ''))):
            build = value['sha']
        digest = value.get('sha256', '')
        if (isinstance(digest, str) and digest.lower() == entry['sha256'].lower() and
                build == entry.get('sourceCommit') and isinstance(path, str) and
                Path(path.replace('\\', '/')).name == Path(entry['path']).name):
            return True
        return any(binding_record(v, entry, build) for v in value.values())
    if isinstance(value, list):
        return any(binding_record(v, entry, inherited_build) for v in value)
    return False


def source_git_status(entry, inventory, git_dir):
    status = {'objectExists': None, 'objectType': None, 'ancestor': None, 'sourceVersion': None, 'versionMatches': None, 'ok': False}
    if not git_dir or not re.fullmatch(r'[0-9a-f]{40}', entry.get('sourceCommit', '')):
        return status
    tool = next((r for r in inventory['tools'] if r['tool'] == entry['tool']), None)
    if not tool or not re.fullmatch(r'[0-9a-f]{40}', tool.get('tagCommit', '')):
        return status
    prefix = ['git', '--git-dir', str(git_dir)]
    exists = subprocess.run([*prefix, 'cat-file', '-t', entry['sourceCommit']], capture_output=True, timeout=30)
    status['objectExists'] = exists.returncode == 0
    status['objectType'] = exists.stdout.decode('ascii', errors='replace').strip() if status['objectExists'] else None
    if status['objectType'] != 'commit':
        return status
    r = subprocess.run([*prefix, 'merge-base', '--is-ancestor', entry['sourceCommit'], tool['tagCommit']], capture_output=True, timeout=30)
    status['ancestor'] = r.returncode == 0 if r.returncode in (0, 1) else None
    blob = subprocess.run([*prefix, 'show', entry['sourceCommit'] + ':' + tool['effectiveSource']], capture_output=True, timeout=30)
    issues = []
    if blob.returncode == 0 and tool['stack'] in ('dotnet', 'go', 'cpp'):
        status['sourceVersion'] = _module.extract(entry['tool'], tool['stack'],
                                                  blob.stdout.decode('utf-8-sig', errors='replace'), issues)
    status['versionMatches'] = bool(status['sourceVersion'] and not issues and status['sourceVersion'] == entry.get('version'))
    status['ok'] = bool(status['ancestor'] and status['versionMatches'])
    return status


def identity_probes(path, tool):
    # 归档从Windows保全时可能丢失Linux执行位；只对任务临时副本chmod，原归档保持只读。
    with tempfile.TemporaryDirectory(prefix='xutils-f09-identity-') as temporary:
        root = Path(temporary)
        target = path
        result = {}
        if os.name != 'nt' and not os.access(path, os.X_OK):
            target = root / path.name
            shutil.copyfile(path, target)
            target.chmod(0o700)
            result.update(stagedPath=str(target), stagedSha256=sha256(target), stagingReason='归档缺执行位；仅临时同字节副本')
        cwd = root / 'cwd'
        cwd.mkdir()
        result['versionProbe'] = probe(target, ['--version'], cwd=cwd)
        result['helpProbe'] = probe(target, ['--help'], cwd=cwd)
        result['jsonProbe'] = probe(target, safe_json_args(tool), cwd=cwd)
        return result


def archive_audit(entries, inventory=None, git_dir=None):
    rows = []
    for entry in entries:
        if entry['tool'] not in TOOLS or entry['platform'] not in ('windows', 'linux'):
            raise ValueError('归档清单工具名或平台不在允许范围')
        row = dict(entry, verified=False)
        rows.append(row)
        path = Path(entry['path'])
        if not path.is_file():
            row['status'] = 'missing-artifact'
            continue
        row['actualSha256'] = sha256(path)
        if row['actualSha256'] != entry['sha256']:
            row['status'] = 'artifact-hash-mismatch'
            continue
        bound = False
        row['evidence'] = []
        for evidence_path in entry.get('evidencePaths', []):
            evidence = Path(evidence_path)
            if evidence.is_file():
                try:
                    bound |= binding_record(json.loads(evidence.read_text(encoding='utf-8-sig')), entry)
                except (ValueError, UnicodeError):
                    pass
                row['evidence'].append({'path': str(evidence), 'sha256': sha256(evidence)})
        row['structuredBinding'] = bound
        row['sourceGit'] = source_git_status(entry, inventory or {'tools': []}, git_dir)
        row['buildIsTagAncestor'] = row['sourceGit']['ancestor']
        row['sourceBound'] = bound and row['sourceGit']['ok']
        row['sourceIssues'] = []
        if not bound:
            row['sourceIssues'].append('指定原始证据未形成同工件路径/hash/实际buildSHA的结构化绑定；不等于历史从未验收')
        if not row['sourceGit']['ok']:
            row['sourceIssues'].append('实际buildSHA未知，或Git对象/产品标签祖先/当时有效版本未全部核实；详见sourceGit')
        # documentary来源绑定与当前平台实跑分开；外平台hash仍可核对但不冒称已实跑。
        row['verified'] = row['sourceBound']
        row['status'] = 'documented-artifact' if row['sourceBound'] else 'insufficient-source-evidence'
        if entry['platform'] != PLATFORM:
            continue
        if not native(path):
            row.update(status='not-native', verified=False)
            continue
        row.update(identity_probes(path, entry['tool']))
        row['actualVersion'] = version(row['versionProbe'], entry['tool'])
        # 只允许仓库内冻结的无外部命令/网络/写入JSON负例。
        try:
            model = json.loads(row['jsonProbe'].get('stdout', ''))
            row['jsonVersion'] = model['version']
            row['jsonTool'] = model['tool']
        except (ValueError, KeyError, TypeError):
            row['jsonVersion'] = None
        row['sameBinary'] = sha256(path) == row['actualSha256'] and row.get('stagedSha256', row['actualSha256']) == row['actualSha256']
        row['identityOk'] = (row['sameBinary'] and row['actualVersion'] == entry['version'] and
                             row['helpProbe']['exitCode'] == 0 and bool(row['helpProbe'].get('stdout')) and
                             _probes.valid_json_probe(row['jsonProbe'], entry['tool'], entry['version']))
        if not row['identityOk']:
            row['status'] = 'identity-check-failed'
            row['verified'] = False
        else:
            row['status'] = 'identity-verified' if row['sourceBound'] else 'identity-verified-source-unproven'
    return rows


def safe_json_args(tool):
    # 解析期/缺失输入的错误envelope也能检验JSON版本，不执行子命令、不接触真实业务数据。
    return {
        'pathx': ['normalize', '.', '--json'], 'whichx': ['resolve', 'f09-definitely-missing-command', '--json'],
        'urlx': ['https://example.invalid/', '--json'], 'exitx': ['0', '--json'],
        'dnsx': ['bad domain', '--json'], 'portcheck': ['bad-target', '--json'],
        'driftx': ['diff', 'f09-missing-a.json', 'f09-missing-b.json', '--json'],
        'runx': ['show', 'f09-missing-record', '--json'], 'gitrecent': ['--json', '--days', 'invalid'],
        'gitwhy': ['--json'], 'sizex': ['f09-missing-input', '--json'],
    }.get(tool, ['--json', '--f09-invalid-option'])


def installed_audit(inventory, archive_rows):
    rows = []
    for entry in inventory['tools']:
        tool = entry['tool']
        if tool not in TOOLS:
            raise ValueError('拒绝执行未知工具')
        row = {'tool': tool, 'expectedVersion': entry['effectiveVersion'], 'selectedPath': None,
               'provenance': 'not-applicable'}
        rows.append(row)
        # 显式PATH而非当前目录搜索；Windows防止shutil.which隐式加cwd。
        located = locate_external(tool)
        if not located:
            row['status'] = 'not-on-external-path'
            continue
        path = Path(located).absolute()
        row.update(selectedPath=str(path), resolvedPath=str(path.resolve()))
        try:
            if not native(path):
                row['status'] = 'not-native-skipped'
                continue
            row['sha256'] = sha256(path)
            row['versionProbe'] = probe(path, ['--version'])
            row['actualVersion'] = version(row['versionProbe'], tool)
            if sha256(path) != row['sha256']:
                row['status'] = 'changed-during-probe'
            elif row['versionProbe'].get('timedOut'):
                row['status'] = 'probe-timeout'
            elif row['actualVersion'] is None:
                row['status'] = 'invalid-version-response'
            else:
                row['status'] = 'matches-source-version' if row['actualVersion'] == row['expectedVersion'] else 'version-drift'
                row['provenance'], row['matchedArchives'] = provenance(row['sha256'], tool, archive_rows)
        except OSError as e:
            row.update(status='cannot-read-or-run', osError=e.errno)
    return rows


def locate_external(tool, path_value=None):
    # 明确排除空/相对PATH条目，不调用会隐式搜索Windows cwd的shutil.which。
    for directory in (os.environ.get('PATH', '') if path_value is None else path_value).split(os.pathsep):
        root = Path(directory)
        if not directory or not root.is_absolute():
            continue
        candidate = root / (tool + ('.exe' if os.name == 'nt' else ''))
        if candidate.is_file() and (os.name == 'nt' or os.access(candidate, os.X_OK)):
            return str(candidate)
    return None


def valid_inventory(data):
    """索引检查失败时也可能写出 JSON。在执行任何归档或 PATH 程序前检查完整性。"""
    if (not isinstance(data, dict) or data.get('ok') is not True or data.get('issues') != []
            or data.get('scope') not in ('source', 'full') or not isinstance(data.get('commit'), str)
            or not re.fullmatch(r'[0-9a-f]{40}', data['commit'])):
        return False
    rows = data.get('tools')
    return (isinstance(rows, list) and len(rows) == len(TOOLS)
            and all(isinstance(row, dict) and isinstance(row.get('tool'), str)
                    and isinstance(row.get('effectiveVersion'), str)
                    and re.fullmatch(_module.VERSION, row['effectiveVersion']) for row in rows)
            and {row['tool'] for row in rows} == TOOLS)


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--inventory', type=Path, required=True)
    p.add_argument('--archives', type=Path, help='显式归档清单；没有时来源分类为证据不足')
    p.add_argument('--git-dir', type=Path, help='只读Git common-dir，用于核实实际buildSHA为产品标签祖先；不提供则不确认来源')
    p.add_argument('--output', type=Path, required=True)
    a = p.parse_args()
    inventory = json.loads(a.inventory.read_text(encoding='utf-8-sig'))
    if not valid_inventory(inventory):
        p.error('请提供已通过核对的完整版本索引，停止探测本机程序')
    entries = json.loads(a.archives.read_text(encoding='utf-8-sig')) if a.archives else []
    archives = archive_audit(entries, inventory, a.git_dir)
    installed = installed_audit(inventory, archives)
    report = {'schemaVersion': 1, 'capturedAt': datetime.now(timezone.utc).isoformat(), 'platform': PLATFORM,
              'sourceCommit': inventory['commit'], 'tools': installed, 'archives': archives,
              'summary': dict(Counter(r['status'] for r in installed)),
              'provenanceSummary': dict(Counter(r['provenance'] for r in installed)),
              'limitations': ['仅显式PATH内原生程序，不代表shell函数/别名/脚本/PATHEXT或当前目录的用户实际解析；须另核Get-Command/command -v',
                              '来源匹配仅表示文件SHA256等于有指定来源记录的归档；不等于可复现构建或安全签名',
                              '同版本不能证明来源；缺PATH不代表未实现；未替换安装、未改PATH',
                              '归档版本/帮助/JSON只检验同一文件身份，不代替完整产品验收']}
    a.output.parent.mkdir(parents=True, exist_ok=True)
    with a.output.open('x', encoding='utf-8') as f:
        json.dump(report, f, ensure_ascii=False, indent=2)
    print(json.dumps({k: report[k] for k in ('platform', 'summary', 'provenanceSummary')}, ensure_ascii=False))
    # 已识别旧安装及缺证据是报告结论；探测失败与本平台明确归档身份失败属于门禁错误。
    failed = any(r['status'] not in ('version-drift', 'matches-source-version', 'not-on-external-path') for r in installed)
    failed |= any(r['platform'] == PLATFORM and r['status'] not in ('identity-verified', 'identity-verified-source-unproven', 'missing-artifact') for r in archives)
    return 1 if failed else 0


if __name__ == '__main__':
    sys.exit(main())
