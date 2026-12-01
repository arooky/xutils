"""门禁协议与真实负控制；合成漏洞仅存在于测试私有数据库。"""
import argparse
import copy
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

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
    result=unittest.TextTestRunner(verbosity=2).run(unittest.defaultTestLoader.loadTestsFromTestCase(Contract))
    if not result.wasSuccessful():raise SystemExit(1)
    if any(vars(args).values()):
        if not all(vars(args).values()):parser.error('真实负控制须同时提供五个路径参数')
        native_controls(args)
