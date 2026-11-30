"""F03 最终保全原件补证：真实屏幕、UTF8字节和模式保持分别验收。"""
import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys


def sha(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def write(path, value):
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2), encoding='utf-8')


def host_state():
    k = ctypes.WinDLL('kernel32', use_last_error=True)
    k.GetStdHandle.argtypes = [ctypes.c_ulong]
    k.GetStdHandle.restype = ctypes.c_void_p
    k.GetConsoleMode.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_ulong)]
    modes = []
    for stream in [-10, -11, -12]:
        mode = ctypes.c_ulong()
        ok = k.GetConsoleMode(k.GetStdHandle(stream & 0xffffffff), ctypes.byref(mode))
        modes.append(mode.value if ok else None)
    return {'cp': [k.GetConsoleCP(), k.GetConsoleOutputCP()], 'stdio_modes': modes}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--repo', required=True)
    p.add_argument('--run', required=True)
    p.add_argument('--pwsh', required=True)
    a = p.parse_args()
    repo, run = Path(a.repo).resolve(), Path(a.run).resolve()
    run.mkdir(parents=True, exist_ok=True)
    def git(*args, cwd=repo):
        r = subprocess.run(['git', '-C', str(cwd), *args], capture_output=True, encoding='utf-8', check=True)
        return r.stdout.strip()
    common = Path(git('rev-parse', '--path-format=absolute', '--git-common-dir'))
    runs = common / 'xutils-workflow/runs'
    manifest_path = runs / '20261128-f11/artifact-manifest.json'
    prior_path = runs / '20261129-cli-contract-coverage/f03-binding.json'
    manifest = json.loads(manifest_path.read_text(encoding='utf-8-sig'))
    prior = json.loads(prior_path.read_text(encoding='utf-8-sig'))
    artifacts, bindings = [], []
    before = host_state()
    fixture = run / 'fixtures/中文路径'
    fixture.mkdir(parents=True, exist_ok=False)
    command = fixture / '中文工具.exe'
    command.write_bytes(b'F03 filename-only executable candidate\r\n')
    snapshot = fixture / 'snapshot.json'
    write(snapshot, {'path': str(fixture), 'pathext': '.EXE'})
    gr = fixture / '中文仓库'
    gr.mkdir()
    git('init', '--quiet', cwd=gr)
    tracked = gr / '中文文件.txt'
    tracked.write_text('第一行中文\n第二行中文\n', encoding='utf-8')
    git('add', '--', tracked.name, cwd=gr)
    git('-c', 'user.name=补证作者', '-c', 'user.email=f03@example.invalid', '-c', 'commit.gpgsign=false', 'commit', '--quiet', '-m', '中文提交说明', cwd=gr)
    for tool in ['whichx', 'gitwhy']:
        item = next(x for x in manifest['artifacts'] if x['tool'] == tool and x['platform'] == 'windows')
        old = next(x for x in prior['tools'] if x['tool'] == tool)
        exe = Path(item['path'])
        assert sha(exe) == item['sha256']
        assert git('cat-file', '-t', item['tag']) == 'tag'
        assert git('rev-parse', item['tag'] + '^{}') == item['tagCommit'] == old['merge']
        scope = ['xutils-dotnet/src/' + ('Whichx' if tool == 'whichx' else 'Gitwhy'), 'xutils-dotnet/Directory.Build.props', 'xutils-dotnet/Directory.Build.targets', 'xutils-dotnet/global.json']
        if tool == 'gitwhy':
            scope += ['xutils-dotnet/shared/XUtils.Cli']
        diffs = []
        for left, right in [(item['sourceCommit'], old['acceptedSha']), (old['acceptedSha'], item['tagCommit'])]:
            diff = git('diff', '--name-only', left, right, '--', *scope)
            assert not diff, (tool, left, right, diff)
            diffs.append({'from': left, 'to': right, 'paths': scope, 'changed': []})
        docs = item['binding'].get('documents', [item['binding'].get('document')])
        for doc in docs:
            assert sha(doc['path']) == doc['sha256']
        bindings.append({'tool': tool, 'version': item['version'], 'path': str(exe), 'sha256': sha(exe), 'buildSha': item['sourceCommit'], 'acceptedSha': old['acceptedSha'], 'tag': item['tag'], 'tagCommit': item['tagCommit'], 'sourceEquivalence': diffs, 'bindingDocuments': docs})
        if tool == 'whichx':
            cases = [
                {'args': ['--help'], 'channel': 'stdout', 'exit_code': 0, 'contains': '用法'},
                {'args': ['中文工具', '--env', str(snapshot)], 'channel': 'stdout', 'exit_code': 0, 'contains': '中文工具'},
                {'args': ['--未知选项'], 'channel': 'stderr', 'exit_code': 2, 'contains': '未知选项'},
            ]
            whichx = exe
        else:
            cases = [
                {'args': ['--help'], 'channel': 'stdout', 'exit_code': 0, 'contains': '用法'},
                {'args': [str(tracked)], 'channel': 'stdout', 'exit_code': 0, 'contains': '中文提交说明'},
                {'args': [str(tracked), '--line', '1'], 'channel': 'stdout', 'exit_code': 0, 'contains': '补证作者'},
                {'args': ['--未知选项'], 'channel': 'stderr', 'exit_code': 2, 'contains': '选项拼写'},
            ]
        artifacts.append({'tool': tool, 'path': str(exe), 'source': '最终保全NativeAOT原件 build=' + item['sourceCommit'], 'cases': cases})
    write(run / 'artifact-binding.json', {'passed': True, 'sourceManifestSha256': sha(manifest_path), 'priorBindingSha256': sha(prior_path), 'artifacts': bindings})
    config = run / 'console-config.json'
    write(config, {'artifacts': artifacts})
    probe = repo / 'scripts/tests/dotnet-terminal-contract.py'
    result = subprocess.run([sys.executable, '-B', str(probe), '--config', str(config), '--pwsh', a.pwsh, '--out', str(run / 'console')], capture_output=True)
    (run / 'terminal.stdout').write_bytes(result.stdout)
    (run / 'terminal.stderr').write_bytes(result.stderr)
    summary = json.loads((run / 'console/summary.json').read_text(encoding='utf-8'))
    assert result.returncode == 0, '真实控制台门禁失败；查console/summary.json'
    controls = [x for x in summary['records'] if x['mode'] != 'pipe']
    assert len(controls) == 112 and all(x['modes_before'] == x['modes_after'] and x['cp_before'] == x['cp_after'] and x['controls_ok'] and x['passed'] for x in controls)
    # Whichx仅承诺UTF8字节stdin。直接输入UTF8字节，不通过PowerShell编码管道。
    si = subprocess.STARTUPINFO()
    si.dwFlags = subprocess.STARTF_USESHOWWINDOW
    si.wShowWindow = 0
    data = '中文工具\n'.encode('utf-8')
    child = subprocess.run([str(whichx), '-', '--env', str(snapshot)], input=data, capture_output=True, startupinfo=si, creationflags=subprocess.CREATE_NEW_CONSOLE, timeout=20)
    (run / 'whichx-stdin-stdout.bin').write_bytes(child.stdout)
    (run / 'whichx-stdin-stderr.bin').write_bytes(child.stderr)
    assert child.returncode == 0 and not child.stderr and os.path.normcase(str(command)) in os.path.normcase(child.stdout.decode('utf-8'))
    assert not child.stdout.startswith(b'\xef\xbb\xbf')
    after = host_state()
    assert before == after, '宿主CP或可观测模式改变'
    for item in bindings:
        assert sha(item['path']) == item['sha256']
    write(run / 'acceptance.json', {'passed': True, 'implementationSha': git('rev-parse', 'HEAD'), 'terminalProbeSha256': sha(probe), 'controlReports': len(controls), 'pipeReports': len(summary['records']) - len(controls), 'passedRecords': summary['passed'], 'failedRecords': summary['failed'], 'hostBefore': before, 'hostAfter': after, 'whichxStdin': {'encoding': 'UTF8字节', 'inputHex': data.hex(), 'exitCode': child.returncode, 'stdoutSha256': sha(run / 'whichx-stdin-stdout.bin')}, 'boundaries': ['经典隐藏Windows控制台；不是字体与所有终端模拟器验收', '非BMP glyph不由ReadConsoleOutputW证明', 'Linux及其他十产品沿历史证据，本轮未重跑', '不调查Whichx历史134根因']})
    print(json.dumps({'passed': True, 'controlReports': 112, 'pipeReports': 7, 'whichxStdin': 'passed', 'hostPreserved': True}, ensure_ascii=False))


if __name__ == '__main__':
    main()
