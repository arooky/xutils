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
POLICY_FILE = Path(__file__).with_suffix('.json')
POLICY = json.loads(POLICY_FILE.read_text(encoding='utf-8'))
RETRY_SECONDS = 120


class MissingDatabaseTime(ValueError):
    """扫描正常结束、范围完整且无可达发现，唯独配置未返回数据库时间。"""

    def __init__(self, result):
        super().__init__('缺少数据库时间')
        self.result = result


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
    for message in messages:
        require(len(message) == 1 and next(iter(message)) in {'config', 'SBOM', 'osv', 'progress', 'finding'}
                and isinstance(next(iter(message.values())), dict), '未知/损坏消息')
    require(set(messages[0]) == {'config'}, '缺少首条扫描配置')
    configs = [m['config'] for m in messages if 'config' in m]
    require(len(configs) == 1, '扫描配置缺失或重复')
    config = configs[0]
    expected = dict(protocol_version='v1.0.0', scanner_name='govulncheck',
                    scanner_version=POLICY['govulncheckVersion'], go_version=POLICY['goVersion'],
                    scan_level='symbol', scan_mode='source', db=database or POLICY['database'])
    require(all(config.get(k) == v for k, v in expected.items()), '扫描器/Go/数据库/扫描层次不符')
    sboms = [m['SBOM'] for m in messages if 'SBOM' in m]
    require(len(sboms) == 1, '缺少或重复扫描范围')
    sbom = sboms[0]
    require(sbom.get('go_version') == POLICY['goVersion'], 'SBOM Go 版本不符')
    require(set(expected_roots) <= set(sbom.get('roots', [])), '扫描缺包，不能记为全范围通过')
    osv_ids = {m['osv']['id'] for m in messages if 'osv' in m}
    findings = []
    for message in messages:
        if 'finding' not in message:
            continue
        finding = message['finding']
        require(finding.get('osv') in osv_ids, '发现缺少对应公告')
        frames = finding.get('trace')
        require(isinstance(frames, list) and frames and isinstance(frames[0], dict)
                and frames[0].get('module'), '发现缺少调用/依赖轨迹')
        frame = frames[0]
        level = 'symbol' if frame.get('function') else 'package' if frame.get('package') else 'module'
        findings.append(dict(level=level, **finding))
    reachable = sorted({f['osv'] for f in findings if f['level'] == 'symbol'})
    result = dict(passed=False, reachable=reachable, findings=findings, config=config, sbom=sbom)
    # 时间缺失不能遮住同一条流里的范围错误、损坏数据或真实发现。
    if 'db_last_modified' not in config:
        require(not reachable, '可达漏洞阻断：'+', '.join(reachable))
        raise MissingDatabaseTime(result)
    modified = config['db_last_modified']
    require(isinstance(modified, str) and modified and datetime.fromisoformat(modified.replace('Z', '+00:00')).tzinfo,
            '数据库时间无效')
    result['passed'] = not reachable
    return result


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


def retry_inputs(cache, temporary, output):
    """绑定本次进程使用的目录和策略，不接受其他运行生成的报告。"""
    root = cache.resolve(strict=True)
    children = [root/name for name in ('gopath', 'mod', 'build')]
    require(all(p.resolve(strict=True) == p for p in children), '缓存子目录重定向')
    directories = {}
    for path in (*children, temporary, output):
        resolved = path.resolve(strict=True)
        require(resolved.is_dir() and all(not resolved.is_relative_to(p) and not Path(p).is_relative_to(resolved)
                                          for p in directories), '缓存、临时目录和原件目录必须隔离')
        stat = resolved.stat()
        directories[str(resolved)] = [stat.st_dev, stat.st_ino]
    require(json.loads(POLICY_FILE.read_text(encoding='utf-8')) == POLICY, '检查期间策略变化')
    return dict(directories=directories, policyHash=digest(POLICY_FILE), driverHash=digest(__file__),
                platform=platform.platform())


def verify_streams(output, commands):
    for row in commands:
        require(row['exitCode'] == 0, '前置命令失败：'+row['name'])
        for stream in ('stdout', 'stderr'):
            path = output/(row['name']+'.'+stream)
            require(path.is_file() and not path.is_symlink() and digest(path) == row[stream+'Hash'],
                    '命令原件缺失或变化：'+path.name)


def run_gate(repo, go, scanner, cc, cache, output, *, retry_missing_db_time=False):
    require(all(p.is_file() for p in (go, scanner, cc)), 'Go/govulncheck/C 编译器缺失')
    output.mkdir(parents=True, exist_ok=False)
    cache.mkdir(parents=True, exist_ok=True)
    for child in ('gopath', 'mod', 'build'):
        (cache/child).mkdir(exist_ok=True)
    report = dict(schema=1, status='failed', started=datetime.now(timezone.utc).isoformat(),
                  commands=[], source={}, platform=platform.platform(),
                  tools={str(p): digest(p) for p in (go, scanner, cc)}, policy=POLICY)
    # Go 将 GOTMPDIR 用于测试临时文件；Linux 必须短路径，避免 AF_UNIX 的 108 字节限制。
    temporary = Path(tempfile.mkdtemp(prefix='xg-', dir=None if os.name == 'nt' else '/tmp'))
    report['temporary'] = str(temporary)
    env = environment(go, cc, cache, temporary)

    def command(name, argv, cwd=None, cgo='1', deadline=None):
        out, err = output/(name+'.stdout'), output/(name+'.stderr')
        start = time.monotonic()
        require(deadline is None or start < deadline, '重扫时间已用尽')
        row = dict(name=name, command=[str(a) for a in argv], cwd=str(cwd or repo/'xutils-go'), cgo=cgo,
                   exitCode=None)
        report['commands'].append(row)
        try:
            with out.open('xb') as stdout, err.open('xb') as stderr:
                process = subprocess.Popen(row['command'], cwd=row['cwd'], env=dict(env, CGO_ENABLED=cgo),
                                           stdout=stdout, stderr=stderr, start_new_session=os.name != 'nt')
                try:
                    code = row['exitCode'] = process.wait(timeout=900 if deadline is None else max(0, deadline-time.monotonic()))
                except (subprocess.TimeoutExpired, KeyboardInterrupt):
                    row['timedOutOrInterrupted'] = True
                    if os.name == 'nt':
                        subprocess.run(['taskkill', '/PID', str(process.pid), '/T', '/F'], capture_output=True)
                    else:
                        os.killpg(process.pid, signal.SIGKILL)
                    row['exitCode'] = process.wait()
                    raise
        finally:
            row.update(seconds=round(time.monotonic()-start, 3), stdoutHash=digest(out), stderrHash=digest(err))
        print(name + ': ' + str(code), flush=True)
        return code, out.read_text(encoding='utf-8')

    def checked(name, argv, **kwargs):
        code, text = command(name, argv, **kwargs)
        require(code == 0, name + ' 失败')
        return text

    def verify_inputs(stage):
        require(report['source']['files'] == {p:digest(repo/p) for p in inputs}, '检查期间源码输入变化')
        require(sha == checked(stage+'-head', ['git', 'rev-parse', 'HEAD'], cwd=repo).strip(), '检查期间提交变化')
        require(not checked(stage+'-status', ['git', 'status', '--porcelain'], cwd=repo).strip(), '检查后工作树发生变化')
        if retry_missing_db_time:
            require(retry_inputs(cache, temporary, output) == retry['inputs'], '策略、平台、脚本或目录变化')
            require(report['tools'] == {str(p): digest(p) for p in (go, scanner, cc)}, '检查期间工具链变化')
            verify_streams(output, report['commands'])

    def scan(suffix='', deadline=None):
        report['vulnerabilities'] = {}
        for name, cgo, args, expected in [('product-cgo0','0',['./cmd/...'],roots), ('product-cgo1','1',['./cmd/...'],roots),
                                          ('tests-cgo1','1',['-test','./...'],{p['ImportPath'] for p in packages})]:
            code, text = command('vuln-'+name+suffix, [scanner, '-json', '-db', POLICY['database'], *args],
                                 cgo=cgo, deadline=deadline)
            try:
                result = vulnerability_result(text, code, expected)
            except MissingDatabaseTime as error:
                report['vulnerabilities'][name] = error.result
                raise
            report['vulnerabilities'][name] = result
            require(result['passed'], '可达漏洞阻断：'+', '.join(result['reachable']))

    try:
        if retry_missing_db_time:
            retry = report['databaseRetry'] = dict(trigger=None, timeoutSeconds=RETRY_SECONDS,
                                                   inputs=retry_inputs(cache, temporary, output))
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
        try:
            scan()
        except MissingDatabaseTime as error:
            failed = report['commands'][-1]
            if not retry_missing_db_time or (output/(failed['name']+'.stderr')).stat().st_size:
                raise
            retry.update(trigger=failed['name'], reason=str(error), firstResults=report['vulnerabilities'])
            verify_inputs('retry')
            print('官方数据库未返回更新时间，重新执行三组扫描（仅一次）', file=sys.stderr, flush=True)
            scan('-retry', time.monotonic()+RETRY_SECONDS)
        verify_inputs('final')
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
    parser.add_argument('--retry-missing-db-time', action='store_true',
                        help='仅当官方数据库缺更新时间且其余检查通过时，在本次门禁内重扫三组一次（共 120 秒）')
    for option in ('go', 'govulncheck', 'cc', 'cache', 'output'):
        parser.add_argument('--'+option, required=True, type=Path)
    args = parser.parse_args()
    try:
        report = run_gate(*(p.absolute() for p in (args.repo,args.go,args.govulncheck,args.cc,args.cache,args.output)),
                          retry_missing_db_time=args.retry_missing_db_time)
        print('Go 本地门禁：'+report['status']+'；原件：'+str(args.output/'report.json'))
        if 'error' in report:
            print(report['error'], file=sys.stderr)
        return 0 if report['status'] == 'passed' else 1
    except (OSError, ValueError) as error:
        print(str(error), file=sys.stderr)
        return 1


if __name__ == '__main__':
    sys.exit(main())
