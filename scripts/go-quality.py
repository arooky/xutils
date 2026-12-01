"""Go 本地质量门禁：原生 test/vet/race 与可达漏洞；原件和未覆盖范围分别记录。"""
import argparse
from collections import Counter, defaultdict
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import platform
import signal
import shutil
import subprocess
import sys
import tempfile
import time

REPO = Path(__file__).resolve().parents[1]
POLICY = json.loads(Path(__file__).with_suffix('.json').read_text(encoding='utf-8'))


def require(ok, message):
    if not ok:
        raise ValueError(message)


def digest(path):
    with Path(path).open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def objects(text):
    """govulncheck 输出连续 JSON 对象，不能按行或单个 JSON 文档解析。"""
    decoder = json.JSONDecoder()
    offset = 0
    result = []
    while offset < len(text):
        if text[offset].isspace():
            offset += 1
            continue
        value, offset = decoder.raw_decode(text, offset)
        require(isinstance(value, dict), 'JSON 流成员必须是对象')
        result.append(value)
    require(result, 'JSON 流为空')
    return result


def vulnerability_result(text, code, expected_roots, database=None):
    require(code == 0, '漏洞扫描未正常结束')
    messages = objects(text)
    require(set(messages[0]) == {'config'}, '缺少首条扫描配置')
    configs = [m['config'] for m in messages if 'config' in m]
    require(len(configs) == 1, '扫描配置缺失或重复')
    config = configs[0]
    expected = dict(protocol_version='v1.0.0', scanner_name='govulncheck',
                    scanner_version=POLICY['govulncheckVersion'], go_version=POLICY['goVersion'],
                    scan_level='symbol', scan_mode='source', db=database or POLICY['database'])
    require(all(config.get(k) == v for k, v in expected.items()), '扫描器/Go/数据库/扫描层次不符')
    modified = config.get('db_last_modified', '')
    require(modified and datetime.fromisoformat(modified.replace('Z', '+00:00')).tzinfo, '缺少数据库时间')
    sboms = [m['SBOM'] for m in messages if 'SBOM' in m]
    require(len(sboms) == 1, '缺少或重复扫描范围')
    sbom = sboms[0]
    require(sbom.get('go_version') == POLICY['goVersion'], 'SBOM Go 版本不符')
    require(set(expected_roots) <= set(sbom.get('roots', [])), '扫描缺包，不能记为全范围通过')
    osv_ids = {m['osv']['id'] for m in messages if 'osv' in m}
    findings = []
    for message in messages:
        require(len(message) == 1 and next(iter(message)) in {'config', 'SBOM', 'osv', 'progress', 'finding'}, '未知/损坏消息')
        if 'finding' not in message:
            continue
        finding = message['finding']
        require(finding.get('osv') in osv_ids, '发现缺少对应公告')
        frames = finding.get('trace')
        require(isinstance(frames, list) and frames and frames[0].get('module'), '发现缺少调用/依赖轨迹')
        frame = frames[0]
        level = 'symbol' if frame.get('function') else 'package' if frame.get('package') else 'module'
        findings.append(dict(level=level, **finding))
    reachable = sorted({f['osv'] for f in findings if f['level'] == 'symbol'})
    return dict(passed=not reachable, reachable=reachable, findings=findings, config=config, sbom=sbom)


def test_result(text, code, expected_packages, excluded=None):
    require(code == 0, 'Go 测试失败；查看原始输出')
    events = objects(text)
    require(not any(e.get('Action') == 'fail' or 'DATA RACE' in e.get('Output', '') for e in events), '测试失败或发现数据竞争')
    terminal = {e['Package']: e['Action'] for e in events if not e.get('Test') and e.get('Action') in ('pass', 'skip', 'fail')}
    require(all(terminal.get(p) == 'pass' for p in expected_packages), '有测试的包未完整执行')
    tests = [e for e in events if e.get('Test') and e.get('Action') in ('pass', 'skip')]
    require(any(e['Action'] == 'pass' for e in tests), '没有通过的测试')
    if not excluded:
        require(any(e.get('Test') == POLICY['raceExcludedTest'] and e['Action'] == 'pass' for e in tests), '普通资源上限测试必须实际通过')
    output = defaultdict(str)
    for event in events:
        if event.get('Test') and event.get('Action') == 'output':
            output[(event['Package'], event['Test'])] += event.get('Output', '')
    skipped = [dict(package=e['Package'], test=e['Test'], output=output[(e['Package'], e['Test'])]) for e in tests if e['Action'] == 'skip']
    # 这些属于准备失败，不能借 Go 的 SKIP 获得通过；平台/发布专属用例另外披露。
    for skip in skipped:
        require(not any(s in skip['output'] for s in ('PATH 中无 go', '缺少 samples/fixtures', '以 root 运行', 'root 可')), '必要准备缺失：' + skip['test'])
    return dict(counts=dict(Counter(e['Action'] for e in tests)), skips=skipped,
                packages=len(expected_packages), excluded=excluded,
                scope='仅已执行的插桩测试进程；普通 go build 子程序不计入 race 覆盖' if excluded else '普通 module 测试，含原资源阈值')


def environment(go, cc, cache, temporary):
    env = dict(os.environ)
    # 防止外部 GOFLAGS/-run、GOVULNDB、GOSUMDB=off、GORACE=exitcode=0 等缩小门禁。
    for key in list(env):
        if key.startswith(('GO', 'CGO_')) or key.endswith(('_TEST_BINARY', '_TEST_HELPER')):
            env.pop(key, None)
    env.update(GOENV='off', GOTOOLCHAIN='local', GOWORK='off', GOPROXY='https://proxy.golang.org',
               GOSUMDB='sum.golang.org', GOGC='100', GORACE='atexit_sleep_ms=0',
               CGO_ENABLED='1', CC=str(cc), GOPATH=str(cache/'gopath'), GOMODCACHE=str(cache/'mod'),
               GOCACHE=str(cache/'build'), GOTMPDIR=str(temporary),
               TMP=str(temporary), TEMP=str(temporary), TMPDIR=str(temporary),
               PATH=str(go.parent)+os.pathsep+str(cc.parent)+os.pathsep+env.get('PATH', ''))
    return env


def run_gate(repo, go, scanner, cc, cache, output):
    require(all(p.is_file() for p in (go, scanner, cc)), 'Go/govulncheck/C 编译器缺失')
    output.mkdir(parents=True, exist_ok=False)
    cache.mkdir(parents=True, exist_ok=True)
    for child in ('gopath', 'mod', 'build'):
        (cache/child).mkdir(exist_ok=True)
    # Go 将 GOTMPDIR 用于测试临时文件；Linux 必须短路径，避免 AF_UNIX 的 108 字节限制。
    temporary = Path(tempfile.mkdtemp(prefix='xg-', dir=None if os.name == 'nt' else '/tmp'))
    env = environment(go, cc, cache, temporary)
    report = dict(schema=1, status='failed', started=datetime.now(timezone.utc).isoformat(),
                  commands=[], source={}, platform=platform.platform(), temporary=str(temporary),
                  tools={str(p): digest(p) for p in (go, scanner, cc)}, policy=POLICY)

    def command(name, argv, cwd=None, cgo='1'):
        out, err = output/(name+'.stdout'), output/(name+'.stderr')
        start = time.monotonic()
        row = dict(name=name, command=[str(a) for a in argv], cwd=str(cwd or repo/'xutils-go'), cgo=cgo)
        report['commands'].append(row)
        with out.open('xb') as stdout, err.open('xb') as stderr:
            process = subprocess.Popen(row['command'], cwd=row['cwd'], env=dict(env, CGO_ENABLED=cgo),
                                       stdout=stdout, stderr=stderr, start_new_session=os.name != 'nt')
            try:
                code = process.wait(timeout=900)
            except (subprocess.TimeoutExpired, KeyboardInterrupt):
                if os.name == 'nt':
                    subprocess.run(['taskkill', '/PID', str(process.pid), '/T', '/F'], capture_output=True)
                else:
                    os.killpg(process.pid, signal.SIGKILL)
                process.wait()
                row['timedOutOrInterrupted'] = True
                raise
        row.update(exitCode=code, seconds=round(time.monotonic()-start, 3),
                   stdoutHash=digest(out), stderrHash=digest(err))
        print(name + ': ' + str(code), flush=True)
        return code, out.read_text(encoding='utf-8')

    def checked(name, argv, **kwargs):
        code, text = command(name, argv, **kwargs)
        require(code == 0, name + ' 失败')
        return text

    try:
        require(not checked('source-status', ['git', 'status', '--porcelain'], cwd=repo).strip(), '门禁要求已提交的干净工作树')
        sha = checked('source-head', ['git', 'rev-parse', 'HEAD'], cwd=repo).strip()
        inputs = checked('source-files', ['git', 'ls-files', 'xutils-go', 'samples/generate.ps1'], cwd=repo).splitlines()
        report['source'] = dict(sha=sha, files={p:digest(repo/p) for p in inputs})
        actual = json.loads(checked('go-environment', [go, 'env', '-json', 'GOOS', 'GOARCH', 'GOVERSION', 'CGO_ENABLED']))
        require(actual['GOVERSION'] == POLICY['goVersion'] and actual['CGO_ENABLED'] == '1', 'Go 版本/CGO 不符')
        target = actual['GOOS']+'/'+actual['GOARCH']
        require(target in POLICY['platforms'] and actual['GOOS'] == ('windows' if os.name == 'nt' else sys.platform), '必须在支持的原生平台实跑')
        report['target'] = target
        buildinfo = checked('scanner-buildinfo', [go, 'version', '-m', scanner])
        require('\tmod\tgolang.org/x/vuln\t'+POLICY['govulncheckVersion']+'\t' in buildinfo, '扫描器版本不符')
        checked('compiler', [cc, '--version'])
        if os.name == 'nt':
            library = checked('compiler-runtime', [cc, '--print-file-name', 'libsynchronization.a']).strip()
            require(Path(library).is_file(), 'Windows race 需要支持的 mingw-w64 runtime')
        checked('fixtures', ['pwsh', '-NoProfile', '-File', repo/'samples/generate.ps1'], cwd=repo)
        checked('modules-download', [go, 'mod', 'download'])
        checked('modules-verify', [go, 'mod', 'verify'])
        packages = objects(checked('packages', [go, 'list', '-json', './...']))
        with_tests = {p['ImportPath'] for p in packages if p.get('TestGoFiles') or p.get('XTestGoFiles')}
        roots = {p['ImportPath'] for p in packages if '/cmd/' in p['ImportPath']}
        require(with_tests and roots, '未发现模块包')
        report['packages'] = packages
        code, text = command('test', [go, 'test', '-count=1', '-json', './...'])
        report['test'] = test_result(text, code, with_tests)
        checked('vet', [go, 'vet', './...'])
        excluded = POLICY['raceExcludedTest']
        code, text = command('race', [go, 'test', '-race', '-count=1', '-json', '-skip', '^'+excluded+'$', './...'])
        report['race'] = test_result(text, code, with_tests, excluded)
        report['vulnerabilities'] = {}
        for name, cgo, args, expected in [('product-cgo0','0',['./cmd/...'],roots), ('product-cgo1','1',['./cmd/...'],roots),
                                          ('tests-cgo1','1',['-test','./...'],{p['ImportPath'] for p in packages})]:
            code, text = command('vuln-'+name, [scanner, '-json', '-db', POLICY['database'], *args], cgo=cgo)
            result = vulnerability_result(text, code, expected)
            report['vulnerabilities'][name] = result
            require(result['passed'], '可达漏洞阻断：'+', '.join(result['reachable']))
        require(report['source']['files'] == {p:digest(repo/p) for p in inputs}, '检查期间源码输入变化')
        require(sha == checked('final-head', ['git', 'rev-parse', 'HEAD'], cwd=repo).strip(), '检查期间提交变化')
        require(not checked('final-status', ['git', 'status', '--porcelain'], cwd=repo).strip(), '检查后工作树发生变化')
        report['status'] = 'passed'
    except (ValueError, TypeError, KeyError, OSError, subprocess.SubprocessError, KeyboardInterrupt) as error:
        report['error'] = str(error)
    finally:
        # 只清理本次 mkdtemp 返回的目录；不删除用户指定缓存/证据目录。
        try:
            require(temporary.name.startswith('xg-') and not temporary.is_symlink(), '临时目录归属变化')
            shutil.rmtree(temporary)
            report['temporaryRemoved'] = True
        except (OSError, ValueError) as error:
            report['status'] = 'failed'
            report['cleanupError'] = str(error)
        report['finished'] = datetime.now(timezone.utc).isoformat()
        (output/'report.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
    return report


def main():
    parser = argparse.ArgumentParser(description='原生 Go 全模块质量门禁；不会触发 CI 或更新安装。')
    parser.add_argument('--repo', type=Path, default=REPO)
    for option in ('go', 'govulncheck', 'cc', 'cache', 'output'):
        parser.add_argument('--'+option, required=True, type=Path)
    args = parser.parse_args()
    try:
        report = run_gate(*(p.absolute() for p in (args.repo,args.go,args.govulncheck,args.cc,args.cache,args.output)))
        print('Go 本地门禁：'+report['status']+'；原件：'+str(args.output/'report.json'))
        if 'error' in report:
            print(report['error'], file=sys.stderr)
        return 0 if report['status'] == 'passed' else 1
    except (OSError, ValueError) as error:
        print(str(error), file=sys.stderr)
        return 1


if __name__ == '__main__':
    sys.exit(main())
