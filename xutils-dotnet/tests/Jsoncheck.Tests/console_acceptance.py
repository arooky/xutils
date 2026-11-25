"""Jsoncheck真实Windows控制台门禁；屏幕正负控制、独立路由、真实键盘事件及取消。"""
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
        spec = importlib.util.spec_from_file_location('jsoncheck_screen_observer', observer_path)
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        module.worker(request_path)
        request = json.loads(Path(request_path).read_text(encoding='utf-8'))
        report = Path(request['report'])
        row = json.loads(report.read_text(encoding='utf-8'))
        after = modes()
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
    if os.name != 'nt':
        p.error('需要Windows真实控制台API')
    if a.output_worker:
        return output_worker(a.output_worker, a.screen_worker)
    exe = a.executable.resolve()
    root = a.out.resolve()
    root.mkdir(parents=True, exist_ok=False)
    config = root / '中文 配置.json'
    config.write_text('{"中文":"结果"}', encoding='utf-8')
    cases = [] if a.input_only else [('help', ['-h'], '检查JSON', 0),
             ('result', [str(config)], '中文 配置.json', 0),
             ('value', ['--get', '/中文', str(config)], '结果', 0),
             ('error', [str(root / '不存在的中文配置.json')], '不存在的中文配置.json', 4)]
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
        child = subprocess.run(cmd, capture_output=True, startupinfo=startup, creationflags=subprocess.CREATE_NEW_CONSOLE, timeout=25)
        report.with_name(report.stem + '-worker-stderr.bin').write_bytes(child.stderr)
        if child.returncode or not report.exists():
            raise RuntimeError((cmd, child.returncode, child.stdout, child.stderr))
        return json.loads(report.read_text(encoding='utf-8'))

    for name, argv, expected, code in cases:
        # 此处只执行help或合成配置查询，不列出/读取宿主环境块。
        pipe = subprocess.run([str(exe), *argv], capture_output=True, timeout=15)
        stream, other = (pipe.stdout, pipe.stderr) if code == 0 else (pipe.stderr, pipe.stdout)
        decoded = stream.decode('utf-8', 'strict')
        rows.append(dict(name=name + '-pipe', passed=pipe.returncode == code and expected in decoded and not other and not stream.startswith(b'\xef\xbb\xbf')))
        for cp in [936, 65001]:
            for shell in ['native', 'pwsh']:
                command = [str(exe), *argv]
                if shell == 'pwsh':
                    quote = lambda s: "'" + s.replace("'", "''") + "'"
                    command = [a.pwsh, '-NoLogo', '-NoProfile', '-NonInteractive', '-Command', '& ' + ' '.join(quote(s) for s in command) + '; exit $LASTEXITCODE']
                for redirect in ['console', 'stdout-file', 'stderr-file', 'files']:
                    report = root / f'{name}-{cp}-{shell}-{redirect}.json'
                    row = child_worker(command, report, cp=cp, expected=expected,
                                       channel='stdout' if code == 0 else 'stderr', redirects=redirect)
                    row['passed'] = all(row[k] for k in ['has_expected', 'controls_ok', 'routes_ok', 'bytes_ok', 'modes_preserved']) and row['cp_before'] == row['cp_after'] and row['exit_code'] == code
                    rows.append(dict(name=report.stem, passed=row['passed'], evidence=str(report)))
    if a.input_worker:
        for mode in ['json', 'jsonl']:
            for label, value in [('short', '中文配置值'), ('long', '中' * 1534 + '😀')]:
                for cp in [936, 65001]:
                    for cancel in [False, True]:
                        report = root / f'input-{mode}-{label}-{cp}-{"cancel" if cancel else "eof"}.json'
                        row = child_worker([str(exe), '--input-format', mode, '--get', '/value', '-'], report,
                                           cp=cp, line=json.dumps({'value': value}, ensure_ascii=False), cancel=cancel,
                                           require_output_before_eof=mode == 'jsonl')
                        out = base64.b64decode(row['stdout_base64'])
                        before_end = base64.b64decode(row['stdout_before_end_base64'])
                        def matches(data):
                            try: return json.loads(data.decode('utf-8', 'strict')) == value
                            except (ValueError, UnicodeError): return False
                        expected_output = matches(out) if mode == 'jsonl' or not cancel else not out
                        incremental = matches(before_end) if mode == 'jsonl' else not before_end
                        passed = all(row[k] for k in ['capture_started_before_input', 'capture_complete', 'utf8_valid', 'environment_preserved', 'environment_stable_during_read', 'events_consumed', 'waited_for_more_input']) and not row['capture_errors'] and not row['timed_out'] and not row['stderr_base64'] and not row['stderr_before_end_base64'] and expected_output and incremental and not out.startswith(b'\xef\xbb\xbf')
                        passed = passed and (row['exit_code'] in [3221225786, -1073741510] if cancel else row['exit_code'] == 0)
                        rows.append(dict(name=report.stem, passed=passed, exact_value=expected_output,
                                         expected_before_eof=incremental, evidence=str(report)))
    after = [kernel.GetConsoleCP(), kernel.GetConsoleOutputCP()]
    result = dict(executable=str(exe), sha256=digest, screen_worker_sha256=hashlib.sha256(a.screen_worker.read_bytes()).hexdigest(),
                  input_worker_sha256=hashlib.sha256(a.input_worker.read_bytes()).hexdigest() if a.input_worker else None,
                  records=rows, parent_before=before, parent_after=after,
                  passed=sum(r['passed'] for r in rows), failed=sum(not r['passed'] for r in rows),
                  scope='中文屏幕字符与正负控制；非BMP glyph不由ReadConsoleOutputW证明。真实CONIN严格UTF8/JSON值断言，JSONL未EOF先产出，读取期间CP和模式连续观察，CtrlC保留既定取消行为。', diagnose=a.diagnose)
    (root / 'summary.json').write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
    print(f"{result['passed']}通过，{result['failed']}失败；报告：{root / 'summary.json'}")
    return int((bool(result['failed']) and not a.diagnose) or before != after or hashlib.sha256(exe.read_bytes()).hexdigest() != digest)


if __name__ == '__main__':
    sys.exit(main())
