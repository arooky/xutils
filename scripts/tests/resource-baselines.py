"""本地实物资源对照。两目录各含 <工具> 或 <工具>/<工具>，Windows 使用 .exe。
输出写入全新目录。保留原脚本门禁，单次耗时含进程启动，不承诺稳定加速。
"""

import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import platform
import subprocess
import sys
import time
import traceback


ROOT = Path(__file__).resolve().parents[2]
TESTS = ROOT / 'xutils-dotnet/tests'
WINDOWS = os.name == 'nt'
PEAK = 'GetProcessMemoryInfo.PeakWorkingSetSize' if WINDOWS else 'GNU time %M，最大 RSS（KiB×1024）'


def check(condition, message):
    if not condition:
        raise ValueError(message)


def digest(path):
    value = hashlib.sha256()
    with path.open('rb') as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b''):
            value.update(block)
    return value.hexdigest()


def read_json(path):
    return json.loads(path.read_text(encoding='utf-8'))


def identify(folder, tool):
    name = tool + ('.exe' if WINDOWS else '')
    choices = [p for p in (folder / name, folder / tool / name) if p.is_file()]
    check(len(choices) == 1, f'{folder} 中需要唯一的 {name}')
    path = choices[0].resolve()
    result = subprocess.run([path, '--version'], capture_output=True, stdin=subprocess.DEVNULL,
                            timeout=15, check=True)
    tokens = result.stdout.decode().split()
    check(not result.stderr and len(tokens) == 2 and tokens[0] == tool, f'版本输出异常 {path}')
    return dict(path=str(path), version=tokens[1], sha256=digest(path))


def helper(folder, *argv):
    with (folder / 'helper.stdout').open('xb') as out, (folder / 'helper.stderr').open('xb') as err:
        subprocess.run(argv, stdin=subprocess.DEVNULL, stdout=out, stderr=err, check=True)


def windows_peak(process):
    # 保留已退出进程的句柄，避免毫秒级进程在首次采样前结束。
    class Counters(ctypes.Structure):
        _fields_ = [('size', ctypes.c_uint32), ('faults', ctypes.c_uint32), ('peak', ctypes.c_size_t),
                    ('rest', ctypes.c_size_t * 7)]
    values = Counters()
    if not ctypes.windll.psapi.GetProcessMemoryInfo(ctypes.c_void_p(int(process._handle)),
                                                   ctypes.byref(values), ctypes.sizeof(values)):
        raise ctypes.WinError()
    return values.peak


def measure(folder, prefix, executable, args, expected_exit):
    command = [executable['path'], *args]
    if not WINDOWS:
        evidence = folder / (prefix + '.peak-kib')
        command = ['/usr/bin/time', '-q', '-f', '%M', '-o', evidence, '--', *command]
    output = folder / (prefix + '.stdout')
    error = folder / (prefix + '.stderr')
    with output.open('xb') as out, error.open('xb') as err:
        start = time.perf_counter()
        with subprocess.Popen(command, cwd=folder, stdin=subprocess.DEVNULL, stdout=out, stderr=err) as process:
            code = process.wait()
            elapsed = (time.perf_counter() - start) * 1000
            peak = windows_peak(process) if WINDOWS else int(evidence.read_text()) * 1024
    check(code == expected_exit and not error.stat().st_size, f'{prefix} 退出码 {code} 或诊断异常，见 {error}')
    envelope = read_json(output)
    check(envelope['version'] == executable['version'], f'{prefix} 版本不符')
    return envelope, dict(ms=elapsed, peak_bytes=peak, exit=code, method=PEAK)


def pair(name, runs, **info):
    check(set(runs) == {'baseline', 'candidate'}, f'{name} 缺少对照')
    for label, row in runs.items():
        check(row['ms'] > 0 and row['peak_bytes'] > 0, f'{name} {label} 缺少有效资源数据')
    return dict(case=name, **info, **runs)


def gitrecent(folder, binaries):
    fixtures, report = folder / 'fixtures', folder / 'report.json'
    helper(folder, sys.executable, '-B', TESTS / 'Gitrecent.Tests/large_acceptance.py',
           binaries['candidate']['path'], '--baseline', binaries['baseline']['path'],
           '--fixtures', fixtures, '--report', report)
    data = read_json(report)
    check(data['paths'] == 50000 and len(data['runs']) == 4, '大提交样本不完整')
    method = PEAK if WINDOWS else '每 20ms 读取主进程 VmHWM，运行中采样下界'
    rows = []
    for mode in ('ordinary', 'range'):
        runs = {}
        hashes = set()
        for run in data['runs']:
            if run['mode'] != mode:
                continue
            label = run['label']
            check(run['passed'] and run['exit'] == 0 and run['sha256'] == binaries[label]['sha256'],
                  f'{label} {mode} 结果或实物不符')
            hashes.add(digest(fixtures / (label + mode + '.out')))
            runs[label] = dict(ms=run['seconds'] * 1000, peak_bytes=run['process_peak_kib'] * 1024,
                               exit=run['exit'], method=method)
        check(len(hashes) == 1, f'{mode} 前后输出不同')
        rows.append(pair(mode, runs, paths=data['paths'], stdout_sha256=hashes.pop()))
    return rows


def jsoncheck(folder, binaries):
    inputs = folder / 'inputs'
    helper(folder, sys.executable, '-B', TESTS / 'Jsoncheck.Tests/benchmark_inputs.py', inputs)
    cases = read_json(inputs / 'cases.json')
    check([case.get('assertions', 0) for case in cases] == [0, 0, 1, 128], 'JSON 样本不完整')
    rows = []
    for i, case in enumerate(cases):
        args = case['argv']
        source = inputs / args[1]
        size = source.stat().st_size
        check(i >= 2 or size == (10, 100)[i] * 1024**2, '数组字节数不符')
        expected = case['expected']
        pointers = [arg.split(':', 1)[1] for arg in args[3::2]]
        check(len(pointers) == case.get('assertions', 0), '断言参数数量不符')
        results, runs = {}, {}
        for label, exe in binaries.items():
            prefix = f'{label}-{i}'
            env, runs[label] = measure(inputs, prefix, exe, args, 0)
            result = results[label] = env['result']
            check(env['tool'] == 'jsoncheck' and env['ok'] is True and env['error'] is None
                  and result['valid'] is True and result['bytes'] == size and result['source'] == source.name
                  and all(result[k] == v for k, v in expected.items()), f'{prefix} 校验摘要不符')
            assertions = result.get('assertions') or []
            check([a['pointer'] for a in assertions] == pointers and
                  all(a['passed'] is True and a['expected_type'] == a['actual_type'] == 'number'
                      and a['error_code'] is None for a in assertions), f'{prefix} 断言顺序、类型或结果不符')
        check(results['baseline'] == results['candidate'], f'{case["name"]} 前后结果不符')
        rows.append(pair(case['name'], runs, input_bytes=size, input_sha256=digest(source)))
    return rows


def diffline(folder, binaries):
    samples = folder / 'samples'
    helper(folder, 'pwsh', '-NoProfile', '-NonInteractive', '-File',
           ROOT / 'scripts/tests/diffline-resources.Tests.ps1', '-Executable', binaries['candidate']['path'],
           '-BaselineExecutable', binaries['baseline']['path'], '-RunDirectory', samples)
    rows = {}
    kinds = ('same', 'small', 'high', 'shared', 'repeated', 'crossing', 'moved')
    for count, group in [(2000, kinds), (4000, kinds[2:]), (8000, ('high',))]:
        for kind in group:
            rows[f'{kind}-{count}'] = {}
    for item in read_json(samples / 'summary.json'):
        label = {'baseline': 'baseline', 'fixed': 'candidate'}[item['variant']]
        name = f'{item["kind"]}-{item["countPerSide"]}'
        check(label not in rows[name] and item['passed'] and item['sha256'].lower() == binaries[label]['sha256'],
              f'{name} 结果或实物不符')
        rows[name][label] = dict(ms=item['elapsedMs'], peak_bytes=item['peakWorkingSetBytes'],
                                 exit=item['exit'], method=item['peakMethod'])
    # 专项门禁只对候选运行此样本。追加旧版，保持原候选的 64 MiB 门禁。
    name = 'high-8000'
    args = ['--json', samples / f'left-{name}.txt', samples / f'right-{name}.txt']
    old, rows[name]['baseline'] = measure(samples, 'baseline-' + name, binaries['baseline'], args, 1)
    new = read_json(samples / f'fixed-{name}.stdout')
    check(old['error']['code'] == 'different' and old['result'] == new['result'], '8000 行前后结果不符')
    return [pair(case, runs) for case, runs in rows.items()]


def main():
    tools = {'gitrecent': gitrecent, 'jsoncheck': jsoncheck, 'diffline': diffline}
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bin', type=Path, required=True, help='候选实物目录')
    parser.add_argument('--baseline', type=Path, required=True, help='基线实物目录')
    parser.add_argument('--out', type=Path, required=True, help='全新结果与样本目录')
    parser.add_argument('--tool', choices=tools, action='append', help='仅测指定工具，可重复，默认全部')
    args = parser.parse_args()
    if platform.system() not in ('Windows', 'Linux'):
        parser.error('仅支持 Windows 和 Linux')
    args.out.mkdir(parents=True, exist_ok=False)
    root = args.out.resolve()
    os.environ.update(POWERSHELL_TELEMETRY_OPTOUT='1', POWERSHELL_UPDATECHECK='Off')
    report = dict(os=platform.system(), arch=platform.machine(), tools={}, passed=True)
    for name in dict.fromkeys(args.tool or tools):
        folder = root / name
        folder.mkdir()
        entry = report['tools'][name] = {}
        try:
            binaries = entry['binaries'] = dict(baseline=identify(args.baseline, name),
                                                candidate=identify(args.bin, name))
            check(binaries['baseline']['sha256'] != binaries['candidate']['sha256'], f'{name} 实物相同')
            entry['pairs'] = tools[name](folder, binaries)
            for exe in binaries.values():
                check(digest(Path(exe['path'])) == exe['sha256'], f'{name} 运行中实物变更')
            print(f'{name} 通过 {len(entry["pairs"])} 组实物对照', flush=True)
        except Exception as exc:
            entry['error'] = str(exc)
            report['passed'] = False
            traceback.print_exc()
    with (root / 'summary.json').open('x', encoding='utf-8') as out:
        json.dump(report, out, ensure_ascii=False, indent=2)
    return 0 if report['passed'] else 1


if __name__ == '__main__':
    sys.exit(main())
