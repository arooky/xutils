"""Gitrecent真实Windows控制台门禁；屏幕正负控制与独立stdout/stderr路由；不配置输入。"""
import argparse
import base64
import ctypes as c
from ctypes import wintypes as w
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
sys.dont_write_bytecode = True


def output_worker(request_path, observer_path):
    # 复用成熟屏幕观察器；额外核对输入/输出模式，不能仅检测代码页。
    kernel = c.WinDLL('kernel32', use_last_error=True)
    kernel.CreateFileW.argtypes = [w.LPCWSTR, w.DWORD, w.DWORD, c.c_void_p, w.DWORD, w.DWORD, w.HANDLE]
    kernel.CreateFileW.restype = w.HANDLE
    kernel.GetConsoleMode.argtypes = [w.HANDLE, c.POINTER(w.DWORD)]
    kernel.CloseHandle.argtypes = [w.HANDLE]
    handles = [kernel.CreateFileW(name, 0xC0000000, 3, None, 3, 0, None) for name in ['CONIN$', 'CONOUT$']]
    def modes():
        result = []
        for handle in handles:
            mode = w.DWORD()
            if not kernel.GetConsoleMode(handle, c.byref(mode)):
                raise c.WinError(c.get_last_error())
            result.append(mode.value)
        return result
    before = modes()
    try:
        spec = importlib.util.spec_from_file_location('gitrecent_screen_observer', observer_path)
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        module.worker(request_path)
        request = json.loads(Path(request_path).read_text(encoding='utf-8'))
        report = Path(request['report'])
        row = json.loads(report.read_text(encoding='utf-8'))
        after = modes()
        channel = request.get('channel', 'stdout')
        text = row['file_text'].get(channel, row['rendered'])
        row['all_expected'] = all(value in text for value in request['expected_all'])
        row.update(input_mode_before=before[0], input_mode_after=after[0],
                   output_mode_expected=row['console_mode'], output_mode_after=after[1],
                   modes_preserved=before[0] == after[0] and row['console_mode'] == after[1])
        report.write_text(json.dumps(row, ensure_ascii=False, indent=2), encoding='utf-8')
    finally:
        for handle in handles:
            kernel.CloseHandle(handle)


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('executable', nargs='?', type=Path)
    p.add_argument('--out', type=Path)
    p.add_argument('--pwsh')
    p.add_argument('--screen-worker', required=True, type=Path)
    p.add_argument('--input-worker', type=Path)
    p.add_argument('--output-worker')
    p.add_argument('--input-only', action='store_true')
    p.add_argument('--diagnose', action='store_true')
    a = p.parse_args()
    a.screen_worker = a.screen_worker.resolve()
    if os.name != 'nt':
        p.error('需要Windows真实控制台API')
    if a.output_worker:
        return output_worker(a.output_worker, a.screen_worker)
    exe = a.executable.resolve()
    root = a.out.resolve()
    root.mkdir(parents=True, exist_ok=False)
    empty = root / 'empty-config'; empty.write_text('', encoding='utf-8')
    # PowerShell以PATHEXT判断原生可执行文件；省略会异步关联打开，造成假空输出。
    env = {key: os.environ[key] for key in ['PATH', 'PATHEXT', 'SystemRoot', 'WINDIR', 'TEMP', 'TMP'] if key in os.environ}
    env.update(HOME=str(root), USERPROFILE=str(root), XDG_CONFIG_HOME=str(root), GIT_CONFIG_GLOBAL=str(empty),
        GIT_CONFIG_SYSTEM=str(empty), GIT_CONFIG_NOSYSTEM='1', NO_COLOR='1')
    repo = root / '中文 仓库'; repo.mkdir()
    for args in [['init', '-q', '-b', 'master'], ['config', 'user.name', '合成作者'], ['config', 'user.email', 'probe@example.invalid']]:
        result = subprocess.run(['git', '-C', str(repo), *args], env=env, capture_output=True, timeout=15)
        assert result.returncode == 0, result.stderr
    (repo / '中文 文件.cs').write_text('合成内容', encoding='utf-8')
    for args in [['add', '--', '中文 文件.cs'], ['-c', 'commit.gpgsign=false', 'commit', '-q', '-m', '新增中文功能']]:
        result = subprocess.run(['git', '-C', str(repo), *args], env=env, capture_output=True, timeout=15)
        assert result.returncode == 0, result.stderr
    cases = [('help', ['-h'], ['查看近期提交', '查看用法和示例', '查看版本'], 0),
             ('result', [str(repo)], ['合成作者', '新增中文功能', '中文 文件.cs'], 0),
             ('quiet', ['-q', str(repo)], ['中文 文件.cs'], 0),
             ('error', [str(root / '不存在的中文仓库')], ['不存在的中文仓库', '请确认仓库目录存在'], 4)]
    rows = []
    kernel = c.WinDLL('kernel32')
    before = [kernel.GetConsoleCP(), kernel.GetConsoleOutputCP()]
    digest = hashlib.sha256(exe.read_bytes()).hexdigest()
    startup = subprocess.STARTUPINFO()
    startup.dwFlags = subprocess.STARTF_USESHOWWINDOW
    startup.wShowWindow = 0

    def child_worker(command, report, **request):
        request_path = report.with_name(report.stem + '-request.json')
        request_path.write_text(json.dumps(dict(command=command, report=str(report), **request), ensure_ascii=False), encoding='utf-8')
        if 'line' in request:
            cmd = [sys.executable, str(a.input_worker), '--worker', str(request_path)]
        else:
            cmd = [sys.executable, str(Path(__file__).resolve()), '--screen-worker', str(a.screen_worker), '--output-worker', str(request_path)]
        child = subprocess.run(cmd, capture_output=True, startupinfo=startup, creationflags=subprocess.CREATE_NEW_CONSOLE, timeout=25, env=env, cwd=root)
        report.with_name(report.stem + '-worker-stderr.bin').write_bytes(child.stderr)
        if child.returncode or not report.exists():
            raise RuntimeError((cmd, child.returncode, child.stdout, child.stderr))
        return json.loads(report.read_text(encoding='utf-8'))

    for name, argv, expected, code in cases:
        # 此处只执行help或合成配置查询，不列出/读取宿主环境块。
        pipe = subprocess.run([str(exe), *argv], capture_output=True, timeout=15, env=env)
        stream, other = (pipe.stdout, pipe.stderr) if code == 0 else (pipe.stderr, pipe.stdout)
        decoded = stream.decode('utf-8', 'strict')
        rows.append(dict(name=name + '-pipe', passed=pipe.returncode == code and all(value in decoded for value in expected) and not other and not stream.startswith(b'\xef\xbb\xbf')))
        for cp in [936, 65001]:
            for shell in ['native', 'pwsh']:
                command = [str(exe), *argv]
                if shell == 'pwsh':
                    quote = lambda s: "'" + s.replace("'", "''") + "'"
                    command = [a.pwsh, '-NoLogo', '-NoProfile', '-NonInteractive', '-Command', '& ' + ' '.join(quote(s) for s in command) + '; exit $LASTEXITCODE']
                for redirect in ['console', 'stdout-file', 'stderr-file', 'files']:
                    report = root / f'{name}-{cp}-{shell}-{redirect}.json'
                    row = child_worker(command, report, cp=cp, expected=expected[0], expected_all=expected,
                                       channel='stdout' if code == 0 else 'stderr', redirects=redirect)
                    row['passed'] = all(row[k] for k in ['has_expected', 'controls_ok', 'routes_ok', 'bytes_ok', 'modes_preserved', 'all_expected']) and row['cp_before'] == row['cp_after'] and row['exit_code'] == code
                    rows.append(dict(name=report.stem, passed=row['passed'], evidence=str(report)))
    for cp in [936, 65001]:
        report = root / f'content-{cp}.json'
        row = child_worker([str(exe), '--repo', str(repo), '--staged-content', '中文 文件.cs'],
                           report, cp=cp, expected='原始字节', expected_all=['管道', '原始字节'],
                           channel='stderr', redirects='console')
        passed = (row['exit_code'] == 2 and row['all_expected'] and row['controls_ok']
                  and row['modes_preserved'] and row['cp_before'] == row['cp_after']
                  and '合成内容' not in row['rendered'])
        rows.append(dict(name=report.stem, passed=passed, evidence=str(report)))
    after = [kernel.GetConsoleCP(), kernel.GetConsoleOutputCP()]
    result = dict(executable=str(exe), sha256=digest, completed=True, screen_worker_sha256=hashlib.sha256(a.screen_worker.read_bytes()).hexdigest(),
                  input_worker_sha256=hashlib.sha256(a.input_worker.read_bytes()).hexdigest() if a.input_worker else None,
                  records=rows, parent_before=before, parent_after=after,
                  passed=sum(r['passed'] for r in rows), failed=sum(not r['passed'] for r in rows),
                  scope='中文屏幕字符、帮助/作者/主题/文件/错误与正负控制；非BMP glyph不由ReadConsoleOutputW证明。本工具不读stdin，真实CtrlC进程边界独立验证。', diagnose=a.diagnose)
    (root / 'summary.json').write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
    print(f"{result['passed']}通过，{result['failed']}失败；报告：{root / 'summary.json'}")
    return int((bool(result['failed']) and not a.diagnose) or before != after or hashlib.sha256(exe.read_bytes()).hexdigest() != digest)


if __name__ == '__main__':
    sys.exit(main())
