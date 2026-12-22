"""门禁协议与真实负控制；合成漏洞仅存在于测试私有数据库。"""
import argparse
import contextlib
import importlib.util
import io
import json
import os
from pathlib import Path
import subprocess
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

SPEC = importlib.util.spec_from_file_location('go_quality', Path(__file__).resolve().parents[1]/'go-quality.py')
G = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(G)


def fixture():
    return [{'config': dict(protocol_version='v1.0.0', scanner_name='govulncheck', scanner_version=G.POLICY['govulncheckVersion'],
                           go_version=G.POLICY['goVersion'], db=G.POLICY['database'], db_last_modified='2026-11-24T15:56:00Z', scan_level='symbol', scan_mode='source')},
            {'SBOM': dict(go_version=G.POLICY['goVersion'], roots=['example.test/main'])}]


def encode(messages):
    return '\n'.join(json.dumps(m, indent=2) for m in messages)


class Contract(unittest.TestCase):
    def scan(self, messages, code=0):
        return G.vulnerability_result(encode(messages), code, ['example.test/main'])

    def test_clean_complete_stream(self):
        self.assertTrue(self.scan(fixture())['passed'])

    def test_zero_exit_reachable_is_failure(self):
        m = fixture()+[{'osv': {'id':'GO-TEST'}}, {'finding': {'osv':'GO-TEST', 'trace':[{'module':'stdlib','package':'fmt','function':'Println'}]}}]
        self.assertFalse(self.scan(m)['passed'])

    def test_module_and_package_findings_retained(self):
        for frame, level in [({'module':'m'},'module'),({'module':'m','package':'p'},'package')]:
            m=fixture()+[{'osv':{'id':'GO-TEST'}},{'finding':{'osv':'GO-TEST','trace':[frame]}}]
            result=self.scan(m)
            self.assertTrue(result['passed']);self.assertEqual(result['findings'][0]['level'],level)

    def test_fail_closed_config(self):
        for field, value in [('scan_level','module'),('scan_mode','binary'),('db','file:///fake'),('go_version','go1.27.3'),('scanner_version','v1.0.0'),('protocol_version','v2'),('db_last_modified','')]:
            with self.subTest(field=field), self.assertRaises(ValueError):
                m=fixture();m[0]['config'][field]=value;self.scan(m)

    def test_nonzero_and_missing_scope(self):
        for m, code in [(fixture(),1),(fixture()[:1],0),(fixture()[1:],0),(fixture()+[fixture()[0]],0)]:
            with self.subTest(m=m,code=code),self.assertRaises(ValueError):self.scan(m,code)
        m=fixture();m[1]['SBOM']['roots']=[]
        with self.assertRaises(ValueError):self.scan(m)

    def test_malformed_truncated_and_unknown(self):
        for text in ['', '{}', '[]', encode(fixture())+'{', encode(fixture())+'null', encode(fixture())+'{"future":{}}']:
            with self.subTest(text=text),self.assertRaises(ValueError):G.vulnerability_result(text,0,['example.test/main'])

    def test_findings_need_evidence(self):
        for f in [{'osv':'missing','trace':[{'module':'m'}]},{'osv':'GO-TEST','trace':[]},{'osv':'GO-TEST','trace':[{}]}]:
            with self.subTest(f=f),self.assertRaises(ValueError):self.scan(fixture()+[{'osv':{'id':'GO-TEST'}},{'finding':f}])

    def test_test_events_require_real_package_and_resource_success(self):
        events=[dict(Package='p',Test=G.POLICY['raceExcludedTest'],Action='pass'),dict(Package='p',Action='pass')]
        self.assertEqual(G.test_result(encode(events),0,{'p'})['counts'],{'pass':1})
        for changed, code, packages in [(events,1,{'p'}),(events,0,{'missing'}),(events[1:],0,{'p'}),
                                        (events+[dict(Package='p',Action='output',Output='DATA RACE')],0,{'p'})]:
            with self.subTest(code=code,packages=packages),self.assertRaises(ValueError):G.test_result(encode(changed),code,packages)

    def test_missing_fixture_skip_not_success(self):
        events=[dict(Package='p',Test='t',Action='skip'),dict(Package='p',Test='t',Action='output',Output='缺少 samples/fixtures/logx'),
                dict(Package='p',Test='ok',Action='pass'),dict(Package='p',Action='pass')]
        with self.assertRaises(ValueError):G.test_result(encode(events),0,{'p'},'resource')

    def test_caller_cannot_disable_gate(self):
        original=dict(os.environ)
        try:
            os.environ.update(GOFLAGS='-run=Nothing',GOSUMDB='off',GOVULNDB='file:///fake',GORACE='exitcode=0',CGO_ENABLED='0',DNSX_TEST_BINARY='old')
            env=G.environment(Path('/private/go'),Path('/private/gcc'),Path('/cache'),Path('/temp'))
            self.assertNotIn('GOFLAGS',env);self.assertNotIn('GOVULNDB',env);self.assertNotIn('DNSX_TEST_BINARY',env)
            self.assertEqual(env['GOSUMDB'],'sum.golang.org');self.assertEqual(env['CGO_ENABLED'],'1')
            self.assertEqual(env['GORACE'],'atexit_sleep_ms=0')
        finally:
            os.environ.clear();os.environ.update(original)


class DatabaseRetry(unittest.TestCase):
    """只替换子进程，走实际门禁、原件落盘、校验与报告生成。"""
    scans = ['vuln-product-cgo0', 'vuln-product-cgo1', 'vuln-tests-cgo1']
    package = 'example.test/cmd/main'

    def gate(self, responses, *, enabled=True, change=None, overlap=False):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            go, scanner, cc = [root/name for name in ('go', 'scanner', 'cc')]
            cache = root/'cache'
            output = cache/'build'/'gate' if overlap else root/'gate'
            for path in (go, scanner, cc, root/'go.mod'):
                path.write_bytes(b'original')
            events = encode([dict(Package=self.package, Test=G.POLICY['raceExcludedTest'], Action='pass'),
                             dict(Package=self.package, Action='pass')])
            files = {
                'source-files': 'go.mod',
                'go-environment': json.dumps(dict(GOVERSION=G.POLICY['goVersion'], GOARCH='amd64',
                                                   GOOS='windows' if os.name == 'nt' else 'linux', CGO_ENABLED='1')),
                'scanner-buildinfo': '\tmod\tgolang.org/x/vuln\t'+G.POLICY['govulncheckVersion']+'\t',
                'compiler-runtime': str(cc),
                'packages': encode([dict(ImportPath=self.package, TestGoFiles=['a_test.go']),
                                    dict(ImportPath='example.test/lib')]),
                'test': events, 'race': events,
            }
            calls = []
            waits = {}
            clock = SimpleNamespace(now=0)
            clock.monotonic = lambda: clock.now

            def popen(argv, *, stdout, stderr, env, **kwargs):
                name = Path(stdout.name).stem
                calls.append(name)
                self.assertEqual(env['GOMODCACHE'], str(cache/'mod'))
                self.assertEqual(env['GOCACHE'], str(cache/'build'))
                text = 'a'*40 if name.endswith('-head') else files.get(name, '')
                code = 0
                case = responses.get(name, 'ok')
                if name.startswith('vuln-'):
                    self.assertEqual(argv[0], str(scanner))
                    self.assertEqual(env['CGO_ENABLED'], '0' if 'cgo0' in name else '1')
                    stream = fixture()
                    stream[1]['SBOM']['roots'] = [self.package]
                    if '-test' in argv:
                        stream[1]['SBOM']['roots'].append('example.test/lib')
                    if case not in ('ok', 'slow', 'known-vulnerability'):
                        del stream[0]['config']['db_last_modified']
                    if case in ('reachable', 'known-vulnerability'):
                        stream += [{'osv': {'id': 'GO-TEST'}},
                                   {'finding': {'osv': 'GO-TEST', 'trace': [{'module': 'm', 'function': 'F'}]}}]
                    elif case == 'fault':
                        code = 7
                    elif case == 'diagnostic':
                        stderr.write(b'scanner error')
                    elif case == 'wrong-db':
                        stream[0]['config']['db'] = 'file:///other'
                    elif case == 'partial':
                        stream[1]['SBOM']['roots'] = []
                    elif case == 'invalid-time':
                        stream[0]['config']['db_last_modified'] = 'invalid'
                    text = encode(stream)+('{' if case == 'damaged' else '')
                if change:
                    text, code = change(name, root, text, code)
                stdout.write(text.encode())

                class Process:
                    def wait(self, timeout):
                        waits[name] = timeout
                        if case == 'slow':
                            clock.now += 120
                        return code
                return Process()

            processes = SimpleNamespace(**vars(subprocess))
            processes.Popen = popen
            argv = ['go-quality.py', '--repo', str(root), '--go', str(go), '--govulncheck', str(scanner),
                    '--cc', str(cc), '--cache', str(cache), '--output', str(output)]
            if enabled:
                argv.append('--retry-missing-db-time')
            with (patch.object(G.sys, 'argv', argv), patch.object(G, 'subprocess', processes), patch.object(G, 'time', clock),
                  contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO())):
                code = G.main()
            report = json.loads((output/'report.json').read_text(encoding='utf-8'))
            self.assertEqual(code, 0 if report['status'] == 'passed' else 1)
            self.assertTrue(report['temporaryRemoved'])
            self.assertEqual(calls, [r['name'] for r in report['commands']])
            if not change:
                for row in report['commands']:
                    for stream in ('stdout', 'stderr'):
                        self.assertEqual(row[stream+'Hash'], G.digest(output/(row['name']+'.'+stream)))
            return report, calls, waits

    def test_single_retry_rescans_every_group_and_keeps_originals(self):
        for trigger in self.scans:
            with self.subTest(trigger=trigger):
                report, calls, waits = self.gate({trigger: 'missing'})
                self.assertEqual(report['status'], 'passed', report.get('error'))
                retry = report['databaseRetry']
                self.assertEqual(retry['trigger'], trigger)
                self.assertEqual(len(retry['firstResults']), self.scans.index(trigger)+1)
                first = retry['firstResults'][trigger[5:]]
                self.assertFalse(first['passed'])
                self.assertNotIn('db_last_modified', first['config'])
                self.assertEqual(set(report['vulnerabilities']), {n[5:] for n in self.scans})
                for name in ('fixtures', 'modules-download', 'modules-verify', 'packages', 'test', 'vet', 'race'):
                    self.assertEqual(calls.count(name), 1)
                self.assertEqual([n for n in calls if n.startswith('vuln-')],
                                 self.scans[:self.scans.index(trigger)+1]+[n+'-retry' for n in self.scans])
                for name, cgo, args in zip(self.scans, ['0','1','1'], [['./cmd/...'], ['./cmd/...'], ['-test','./...']]):
                    row = report['commands'][calls.index(name+'-retry')]
                    self.assertEqual(row['cgo'], cgo)
                    self.assertEqual(row['command'][1:], ['-json', '-db', G.POLICY['database'], *args])
                    self.assertTrue(0 < waits[row['name']] <= 120)
                    self.assertIn('db_last_modified', report['vulnerabilities'][name[5:]]['config'])
                self.assertTrue(all(r['exitCode'] == 0 for r in report['commands']))

    def test_default_does_not_retry_and_success_needs_no_retry(self):
        report, calls, _ = self.gate({self.scans[0]: 'missing'}, enabled=False)
        self.assertEqual(report['status'], 'failed')
        self.assertEqual(calls[-1], self.scans[0])
        report, calls, _ = self.gate({})
        self.assertEqual(report['status'], 'passed')
        self.assertIsNone(report['databaseRetry']['trigger'])
        self.assertEqual([n for n in calls if n.startswith('vuln-')], self.scans)

    def test_no_recovery_for_other_failures_or_second_missing_time(self):
        for stage in ('', '-retry'):
            for case in ('reachable', 'known-vulnerability', 'fault', 'diagnostic', 'wrong-db',
                         'partial', 'damaged', 'invalid-time', 'missing'):
                if case == 'missing' and not stage:
                    continue
                with self.subTest(stage=stage, case=case):
                    last = self.scans[0]+stage
                    report, calls, _ = self.gate({self.scans[0]: 'missing', last: case})
                    self.assertEqual(report['status'], 'failed')
                    self.assertEqual(calls[-1], last)
                    self.assertEqual(calls.count(last), 1)
                    self.assertEqual(report['commands'][-1]['exitCode'], 7 if case == 'fault' else 0)
                    if case in ('reachable', 'known-vulnerability'):
                        self.assertIn('GO-TEST', report['error'])

    def test_retry_shares_one_deadline(self):
        first = self.scans[0]
        report, calls, _ = self.gate({first: 'missing', first+'-retry': 'slow'})
        self.assertEqual(report['status'], 'failed')
        self.assertEqual(calls[-1], first+'-retry')
        self.assertIn('时间已用尽', report['error'])

    def test_changed_inputs_or_evidence_block_recovery(self):
        for item in ('go.mod', 'scanner', 'gate/test.stdout', 'gate/race.stderr', 'gate/vet.stdout',
                     'retry-head', 'retry-status', 'vet', 'final'):
            def change(name, root, text, code):
                if name == item:
                    return 'changed', 1 if item == 'vet' else 0
                if name == self.scans[0] and ('/' in item or item in ('go.mod', 'scanner')):
                    if item == 'gate/vet.stdout':
                        (root/item).unlink()
                    else:
                        (root/item).write_bytes(b'changed')
                if item == 'final' and name == self.scans[-1]+'-retry':
                    (root/'gate'/f'{self.scans[0]}.stdout').write_bytes(b'changed')
                return text, code

            with self.subTest(item=item):
                report, calls, _ = self.gate({self.scans[0]: 'missing'}, change=change)
                self.assertEqual(report['status'], 'failed')
                self.assertEqual(self.scans[0]+'-retry' in calls, item == 'final')
        report, calls, _ = self.gate({}, overlap=True)
        self.assertEqual((report['status'], calls), ('failed', []))


def native_controls(args):
    output=args.output.absolute();output.mkdir(parents=True,exist_ok=False)
    cache=args.cache.absolute();cache.mkdir(parents=True,exist_ok=True)
    for p in ('gopath','mod','build'):(cache/p).mkdir(exist_ok=True)
    results=[]
    with tempfile.TemporaryDirectory(prefix='xg-',dir=None if os.name=='nt' else '/tmp') as temp:
        env=G.environment(args.go.absolute(),args.cc.absolute(),cache,Path(temp))
        def run(name,cmd,cwd):
            p=subprocess.run(list(map(str,cmd)),cwd=cwd,env=env,capture_output=True,timeout=120)
            (output/(name+'.stdout')).write_bytes(p.stdout);(output/(name+'.stderr')).write_bytes(p.stderr)
            results.append(dict(name=name,command=list(map(str,cmd)),exitCode=p.returncode))
            return p
        source=output/'probe';source.mkdir()
        (source/'go.mod').write_text('module example.test/probe\n\ngo 1.27\n')
        (source/'main.go').write_text('package main\nimport "fmt"\nfunc main(){fmt.Println("合成漏洞调用")}\n',encoding='utf-8')
        (source/'race_test.go').write_text('package main\nimport ("testing";"sync")\nfunc TestRace(t *testing.T){var n int;var w sync.WaitGroup;w.Add(2);for i:=0;i<2;i++{go func(){defer w.Done();for j:=0;j<10000;j++{n++}}()};w.Wait();t.Log(n)}\n')
        race=run('race-detected',[args.go,'test','-race','-count=1','-json','.'],source)
        assert race.returncode != 0 and b'DATA RACE' in race.stdout+race.stderr
        with_test={ 'example.test/probe' }
        try:G.test_result(race.stdout.decode(),race.returncode,with_test,'resource')
        except ValueError:pass
        else:raise AssertionError('门禁未拒绝真实 race')
        (source/'race_test.go').write_text('package main\nimport "testing"\nfunc TestSafe(t *testing.T){main()}\n')
        safe=run('race-safe',[args.go,'test','-race','-count=1','-json','.'],source)
        assert G.test_result(safe.stdout.decode(),safe.returncode,with_test,'resource')['counts']['pass']==1
        db=output/'synthetic-db';(db/'index').mkdir(parents=True);(db/'ID').mkdir()
        modified='2026-12-01T00:00:00Z';vid='GO-2099-0001'
        (db/'index/db.json').write_text(json.dumps({'modified':modified}))
        (db/'index/modules.json').write_text(json.dumps([{'path':'stdlib','vulns':[{'id':vid,'modified':modified}]}]))
        entry=dict(schema_version='1.3.1',id=vid,modified=modified,published=modified,
                   details='仅用于门禁负控制，不是真实安全公告',affected=[dict(package={'name':'stdlib','ecosystem':'Go'},
                   ranges=[{'type':'SEMVER','events':[{'introduced':'0'}]}],ecosystem_specific={'imports':[{'path':'fmt','symbols':['Println']} ]})])
        (db/'ID'/f'{vid}.json').write_text(json.dumps(entry))
        vuln=run('synthetic-reachable',[args.govulncheck,'-json','-db',db.as_uri(),'.'],source)
        result=G.vulnerability_result(vuln.stdout.decode(),vuln.returncode,with_test,db.as_uri())
        assert vuln.returncode==0 and not result['passed'] and vid in result['reachable']
        (output/'synthetic-result.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
        missing=(output/'absent-db').as_uri()
        fail=run('missing-db',[args.govulncheck,'-json','-db',missing,'.'],source)
        assert fail.returncode != 0
        try:G.vulnerability_result(fail.stdout.decode(),fail.returncode,with_test,missing)
        except ValueError:pass
        else:raise AssertionError('缺数据库不能通过')
    (output/'native-controls.json').write_text(json.dumps(dict(passed=True,commands=results),ensure_ascii=False,indent=2),encoding='utf-8')
    print('真实负控制通过：数据竞争、正常对照、JSON退出0可达发现、缺数据库。')


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    for name in ('go','govulncheck','cc','cache','output'):parser.add_argument('--'+name,type=Path)
    args=parser.parse_args()
    suite = unittest.TestSuite(unittest.defaultTestLoader.loadTestsFromTestCase(case) for case in (Contract, DatabaseRetry))
    result=unittest.TextTestRunner(verbosity=2).run(suite)
    if not result.wasSuccessful():raise SystemExit(1)
    if any(vars(args).values()):
        if not all(vars(args).values()):parser.error('真实负控制须同时提供五个路径参数')
        native_controls(args)
