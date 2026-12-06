"""有界fuzz驱动契约；显式Go参数才执行独立合成模块真实负控制。"""
import argparse
import copy
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0,str(ROOT/'scripts'))
spec = importlib.util.spec_from_file_location('urlx_fuzz',ROOT/'scripts/urlx-fuzz.py')
F = importlib.util.module_from_spec(spec)
spec.loader.exec_module(F)


class Contracts(unittest.TestCase):
    def test_owned_cleanup_handles_readonly_module_directories(self):
        with tempfile.TemporaryDirectory(prefix='xuf-cleanup-') as folder:
            root=Path(folder);owned=root/'urlx-owned';nested=owned/'mod/example.test@v1/deep'
            nested.mkdir(parents=True);data=nested/'file';data.write_bytes(b'fixture')
            sibling=root/'preserved';sibling.write_bytes(b'outside')
            data.chmod(0o400)
            for directory in (nested,nested.parent,owned/'mod'):
                directory.chmod(0o500)
            F.remove_owned(owned)
            self.assertFalse(owned.exists());self.assertEqual(sibling.read_bytes(),b'outside')
            with self.assertRaises(ValueError):F.remove_owned(root)

    def test_owned_cleanup_preserves_linked_external_directory(self):
        with tempfile.TemporaryDirectory(prefix='xuf-links-') as folder:
            root=Path(folder);owned=root/'urlx-owned';outside=root/'outside';owned.mkdir();outside.mkdir()
            protected=outside/'protected';protected.write_bytes(b'outside')
            link=owned/'link'
            if os.name == 'nt':
                result=subprocess.run(['cmd','/d','/c','mklink','/J',str(link),str(outside)],capture_output=True,timeout=10)
                self.assertEqual(result.returncode,0,result.stderr)
            else:
                link.symlink_to(outside,target_is_directory=True)
            try:
                with self.assertRaisesRegex(ValueError,'链接'):F.remove_owned(owned)
                self.assertTrue(owned.exists());self.assertEqual(protected.read_bytes(),b'outside')
            finally:
                if os.name == 'nt':link.rmdir()
                else:link.unlink()
            F.remove_owned(owned)
            self.assertEqual(protected.read_bytes(),b'outside')

    def test_source_hidden_names_do_not_relax_evidence_paths(self):
        with tempfile.TemporaryDirectory(prefix='xuf-source-') as folder:
            root=Path(folder);path=root/'xutils-go/.gitattributes'
            path.parent.mkdir();path.write_text('* text=auto',encoding='utf-8')
            self.assertEqual(F.source_file(root,'xutils-go/.gitattributes'),path)
            for relative in ('../escape','/absolute','C:/outside','xutils-go/../.gitattributes','xutils-go//.gitattributes','xutils-go\\.gitattributes'):
                with self.subTest(relative=relative),self.assertRaises(ValueError):F.source_file(root,relative)
            with self.assertRaises(ValueError):F.R.safe_file(root,'xutils-go/.gitattributes')

    def test_replay_late_errors_cannot_pass(self):
        good=dict(replay_status='passed',replay_exit_code=0,temporary_removed=True,source_verified=True)
        self.assertTrue(F.replay_succeeded(good))
        for changes in (dict(error='来源变化'),dict(cleanup_error='清理失败'),dict(source_verified=False),
                        dict(temporary_removed=False),dict(replay_status='failed'),dict(replay_exit_code=17)):
            self.assertFalse(F.replay_succeeded(dict(good,**changes)))

    def test_final_resource_sample_catches_fast_file_growth(self):
        with tempfile.TemporaryDirectory(prefix='xuf-budget-') as folder:
            work=Path(folder)
            (work/'source').mkdir()
            out,err=work/'out',work/'err'
            out.touch();err.touch()
            with patch.dict(F.POLICY,cache_bytes=512,source_bytes=256):
                F.resource_check(work,out,err)
                subprocess.run([sys.executable,'-c','from pathlib import Path;Path('+repr(str(work/'source'/'growth'))+').write_bytes(b"x"*300)'],check=True,timeout=10)
                with self.assertRaisesRegex(ValueError,'源码副本'):
                    F.resource_check(work,out,err)
                (work/'source'/'growth').write_bytes(b'x'*600)
                with self.assertRaisesRegex(ValueError,'2GiB'):
                    F.resource_check(work,out,err)

    def test_corpus_identity_paths_and_originals_are_strict(self):
        with tempfile.TemporaryDirectory(prefix='xuf-report-') as folder:
            evidence=Path(folder)
            target,name=F.TARGETS[0],'0123456789abcdef'
            relative='corpus/'+target+'/'+name
            path=evidence/relative;path.parent.mkdir(parents=True);path.write_bytes(b'go test fuzz v1\nstring("x")\n')
            checksum=F.digest(path)
            case=dict(target=target,name=name,path=relative,sha='a'*40,sha256=checksum,bytes=path.stat().st_size,run_regex='^'+target+'/'+name+'$')
            report=dict(schema=1,ok=False,sha='a'*40,policy=F.POLICY,targets=[target],seconds=1,files={relative:checksum},
                        commands=[],results=[],corpus=[case],error='合成失败',temporary_removed=True)
            def save(value):
                p=evidence/'report.json';p.write_text(json.dumps(value),encoding='utf-8')
                (evidence/'report.sha256').write_text(F.digest(p),encoding='ascii')
            save(report);self.assertFalse(F.load_report(evidence)['ok'])
            for changes in (dict(target='FuzzOther'),dict(name='../escape'),dict(path='/absolute'),dict(path='../escape'),
                            dict(path='corpus/'+target+'/other'),dict(sha='b'*40),dict(run_regex='.*'),dict(bytes=0),dict(sha256='0'*64)):
                altered=copy.deepcopy(report);altered['corpus'][0].update(changes);save(altered)
                with self.subTest(changes=changes),self.assertRaises(ValueError):F.load_report(evidence)
            altered=copy.deepcopy(report);altered['corpus']*=2;save(altered)
            with self.assertRaises(ValueError):F.load_report(evidence)
            altered=copy.deepcopy(report);altered['corpus']=[];save(altered)
            with self.assertRaises(ValueError):F.load_report(evidence)

    def test_targets_and_budgets(self):
        self.assertEqual(F.selected(None,60),list(F.TARGETS))
        self.assertEqual(F.selected([F.TARGETS[2],F.TARGETS[0]],1),[F.TARGETS[0],F.TARGETS[2]])
        for targets,seconds in ((['FuzzOther'],1),(['^Fuzz'],1),([F.TARGETS[0]]*2,1),(None,0),(None,-1),(None,121),(None,1.5),(None,True)):
            with self.subTest(targets=targets,seconds=seconds),self.assertRaises(ValueError):
                F.selected(targets,seconds)

    def test_mutation_evidence_not_baseline(self):
        good = ('fuzz: elapsed: 0s, gathering baseline coverage: 15/15 completed\n'
                'fuzz: elapsed: 0s, gathering baseline coverage: 15/15 completed, now fuzzing with 2 workers\n'
                'fuzz: elapsed: 3s, execs: 1234 (411/sec), new interesting: 7 (total: 22)\nPASS\n')
        self.assertEqual(F.mutation_result(good)['executions'],1234)
        for text in ('PASS',good.replace('1234','15'),good.replace('2 workers','1 workers'),
                     good.replace('PASS','FAIL'),good.replace('15/15','14/15'),good+'no fuzz tests to fuzz'):
            with self.subTest(text=text),self.assertRaises(ValueError):
                F.mutation_result(text)

    def test_external_environment_cannot_shrink_gate(self):
        changes=dict(GOFLAGS='-run=^$',GOSUMDB='off',GOTOOLCHAIN='auto',GOMAXPROCS='99',CGO_ENABLED='1',URLX_TEST_BINARY='old')
        old = {key:os.environ.get(key) for key in changes}
        try:
            os.environ.update(changes)
            env = F.environment(Path(sys.executable),Path('/private'))
            self.assertNotIn('GOFLAGS',env)
            self.assertNotIn('URLX_TEST_BINARY',env)
            self.assertEqual((env['GOSUMDB'],env['GOMAXPROCS'],env['CGO_ENABLED']),('sum.golang.org','2','0'))
        finally:
            # 只还原本例触碰的变量；Windows putenv空值语义会破坏其他组件的既有空变量。
            for key,value in old.items():
                if value is None:
                    os.environ.pop(key,None)
                else:
                    os.environ[key]=value

    def test_missing_go_and_existing_output_rejected(self):
        with tempfile.TemporaryDirectory(prefix='xuf-contract-') as folder:
            root = Path(folder)
            with self.assertRaises(ValueError):
                F.run(ROOT,root/'missing-go',root,root/'output')
            output = root/'present'
            output.mkdir()
            with self.assertRaises(ValueError):
                F.run(ROOT,Path(sys.executable),root,output)

    def test_cli_invalid_targets_budget_and_extra_commands(self):
        with tempfile.TemporaryDirectory(prefix='xuf-cli-') as folder:
            common=[sys.executable,str(ROOT/'scripts/urlx-fuzz.py'),'run','--go',str(Path(folder)/'missing'),
                    '--cache',folder,'--output',str(Path(folder)/'out')]
            for extra in (['--target','Other'],['--target','^Fuzz'],['--target',F.TARGETS[0],'--target',F.TARGETS[0]],
                          ['--seconds','0'],['--seconds','-1'],['--seconds','121'],['--seconds','1.5'],['--','arbitrary-command']):
                with self.subTest(extra=extra):
                    value=subprocess.run(common+extra,capture_output=True,timeout=10)
                    self.assertNotEqual(value.returncode,0)

    def test_exit_timeout_and_normal_exit_clean_descendants(self):
        with tempfile.TemporaryDirectory(prefix='xuf-process-') as folder:
            root = Path(folder)
            marker = root/'late'
            descendant = 'import time,pathlib;time.sleep(1.5);pathlib.Path('+repr(str(marker))+').write_text("生存")'
            for wait in (True,False):
                program = ('import subprocess,sys,time;subprocess.Popen([sys.executable,"-c",'+repr(descendant)+']);print("后代已启动",flush=True);'
                           + ('time.sleep(20)' if wait else 'sys.exit(0)'))
                with (root/('out-'+str(wait))).open('wb') as out,(root/('err-'+str(wait))).open('wb') as err:
                    status,code = F.R.execute([sys.executable,'-I','-c',program],0.6,out,err,dict(os.environ),cwd=root)
                self.assertEqual((status,code),('timeout',None) if wait else ('passed',0))
                time.sleep(1.7)
                self.assertFalse(marker.exists(),'正常退出/超时均必须清理后代')
            with (root/'fail.out').open('wb') as out,(root/'fail.err').open('wb') as err:
                self.assertEqual(F.R.execute([sys.executable,'-c','import sys;sys.exit(17)'],5,out,err,dict(os.environ),cwd=root),('failed',17))

    def test_resource_guard_cleans_descendants(self):
        with tempfile.TemporaryDirectory(prefix='xuf-resource-') as folder:
            root=Path(folder)
            marker=root/'late'
            code='import time,pathlib;time.sleep(1);pathlib.Path('+repr(str(marker))+').write_text("生存")'
            started=time.monotonic()
            def limit():
                if time.monotonic()-started > 0.4:
                    raise ValueError('合成资源预算失败')
            with (root/'out').open('wb') as out,(root/'err').open('wb') as err,self.assertRaises(ValueError):
                F.R.execute([sys.executable,'-c',code],5,out,err,dict(os.environ),cwd=root,guard=limit)
            time.sleep(1.1)
            self.assertFalse(marker.exists())

    def test_catalog_keeps_real_fuzz_explicit(self):
        catalog=json.loads((ROOT/'scripts/regression-checks.json').read_text(encoding='utf-8'))
        profiles={p['id']:p['checks'] for p in catalog['profiles']}
        self.assertIn('urlx-fuzz-contract',profiles['repository'])
        self.assertNotIn('urlx-fuzz-native',profiles['repository'])
        self.assertNotIn('urlx-fuzz-native',profiles['ci-contract'])
        self.assertNotIn('urlx-fuzz-contract',profiles['ci-contract'])
        self.assertEqual(profiles['urlx-fuzz'],['urlx-fuzz-contract','urlx-fuzz-native'])


def native_controls(args):
    output=args.output.absolute()
    output.mkdir(parents=True,exist_ok=False)
    cache=args.cache.absolute()
    cache.mkdir(parents=True,exist_ok=True)
    root=Path(tempfile.mkdtemp(prefix='urlx-controls-',dir=cache))
    controls=[]
    try:
        # 把超时及正常退出的后代清理原始输出另行留存，和产品fuzz日志分开。
        for waits in (True,False):
            marker=output/('late-'+str(waits))
            descendant='import time,pathlib;time.sleep(1.5);pathlib.Path('+repr(str(marker))+').write_text("生存")'
            code=('import subprocess,sys,time;subprocess.Popen([sys.executable,"-c",'+repr(descendant)+']);print("后代已启动",flush=True);'
                  +('time.sleep(20)' if waits else 'sys.exit(0)'))
            name='process-timeout' if waits else 'process-normal-exit'
            with (output/(name+'.stdout')).open('wb') as out,(output/(name+'.stderr')).open('wb') as err:
                status,exit_code=F.R.execute([sys.executable,'-I','-c',code],0.6,out,err,dict(os.environ),cwd=root)
            time.sleep(1.7)
            assert not marker.exists()
            assert (status,exit_code)==(('timeout',None) if waits else ('passed',0))
            controls.append(dict(name=name,status=status,exit_code=exit_code,descendant_removed=True,marker_absent=True,
                                 wall_seconds=0.6,delayed_write_seconds=1.5,checked_after_seconds=1.7))
        repo=root/'repo'
        package=repo/'xutils-go/internal/urlx/core'
        package.mkdir(parents=True)
        (repo/'scripts').mkdir()
        for name in ('urlx-fuzz.py','regression.py','go-quality.json'):
            shutil.copyfile(ROOT/'scripts'/name,repo/'scripts'/name)
        (repo/'xutils-go/go.mod').write_text('module example.test/urlx-controls\n\ngo 1.27.4\n',encoding='utf-8')
        # seed均安全；长度1的突变必失败，因此必须真实进入fuzz才得到失败输入。
        failing='''package core
import "testing"
func FuzzParseNoPanic(f *testing.F) { f.Add("seed"); f.Fuzz(func(t *testing.T,s string) { if len(s)==1 { t.Fatal("合成变异故障") } }) }
func FuzzCodecRoundTrip(f *testing.F) { f.Add("seed"); f.Fuzz(func(t *testing.T,s string) {}) }
func FuzzSetPreservesUntouched(f *testing.F) { f.Add("seed"); f.Fuzz(func(t *testing.T,s string) {}) }
'''
        testfile=package/'fuzz_test.go'
        testfile.write_text(failing,encoding='utf-8')
        git_count=[0]
        def git(*argv):
            result=subprocess.run(['git',*argv],cwd=repo,capture_output=True,timeout=30)
            git_count[0]+=1
            prefix='git-'+str(git_count[0])
            (output/(prefix+'.stdout')).write_bytes(result.stdout)
            (output/(prefix+'.stderr')).write_bytes(result.stderr)
            assert result.returncode==0,(argv,result.stderr.decode('utf-8','replace'))
        git('init','-q')
        git('config','user.name','Urlx 合成验收')
        git('config','user.email','urlx-controls@example.invalid')
        git('config','commit.gpgSign','false')
        git('config','core.autocrlf','false')
        git('add','.')
        git('commit','-qm','合成变异负控制')
        script=repo/'scripts/urlx-fuzz.py'
        def invoke(name,arguments,expected):
            argv=[sys.executable,str(script),*map(str,arguments)]
            with (output/(name+'.stdout')).open('wb') as out,(output/(name+'.stderr')).open('wb') as err:
                status,code=F.R.execute(argv,240,out,err,dict(os.environ),cwd=repo)
            controls.append(dict(name=name,argv=argv,status=status,exit_code=code,expected=expected))
            assert status != 'timeout' and code==expected, controls[-1]
        common=['--repo',repo,'--go',args.go.absolute(),'--cache',cache]
        # 以独立合成仓库的固定策略制造确定的版本不匹配，不依赖宿主默认Go。
        policy_file=repo/'scripts/go-quality.json'
        original_policy=policy_file.read_bytes()
        policy=json.loads(original_policy);policy['goVersion']='go0.0.0'
        policy_file.write_text(json.dumps(policy),encoding='utf-8')
        git('add','.');git('commit','-qm','合成固定版本不匹配')
        invoke('wrong-version',['run',*common,'--output',output/'wrong'],1)
        wrong=json.loads((output/'wrong/report.json').read_text(encoding='utf-8'))
        assert 'Go固定版本不符' in wrong.get('error',''),wrong
        policy_file.write_bytes(original_policy)
        git('add','.');git('commit','-qm','恢复合成固定版本策略')
        invoke('failure',['run',*common,'--output',output/'failure','--target',F.TARGETS[0],'--seconds',8],1)
        failed=F.load_report(output/'failure')
        assert failed['corpus'] and failed['results'][0]['status']=='failed', failed
        raw=(output/'failure'/F.TARGETS[0]).with_suffix('.stdout').read_text(encoding='utf-8')
        assert 'now fuzzing with 2 workers' in raw and 'Failing input written' in raw, raw
        case=failed['corpus'][0]
        assert case['sha']==failed['sha'] and failed['temporary_removed']
        invoke('replay',['replay',*common,'--output',output/'replay','--evidence',output/'failure','--case',case['target']+'/'+case['name']],1)
        replay=json.loads((output/'replay/report.json').read_text(encoding='utf-8'))
        assert replay['replay_exit_code'] not in (0,None) and replay['temporary_removed'],replay
        invoke('failed-verify',['verify','--evidence',output/'failure'],1)
        saved=(output/'failure'/case['path']).read_bytes()
        # 原受验SHA的输入copy后在独立修复提交执行相同单例。
        testfile.write_text(failing.replace('if len(s)==1','if false'),encoding='utf-8')
        fixture=package/'testdata/fuzz'/case['target']/case['name']
        fixture.parent.mkdir(parents=True)
        fixture.write_bytes(saved)
        git('add','.')
        git('commit','-qm','修复合成故障并保留确定性输入')
        env=F.environment(args.go.absolute(),root)
        for name in ('tmp','gopath','mod','build'):
            (root/name).mkdir(exist_ok=True)
        argv=[str(args.go.absolute()),'test','-p=2','-count=1','-v','-run='+case['run_regex'],F.PACKAGE]
        with (output/'fixed.stdout').open('wb') as out,(output/'fixed.stderr').open('wb') as err:
            status,code=F.R.execute(argv,180,out,err,env,cwd=repo/'xutils-go')
        assert (status,code)==('passed',0)
        controls.append(dict(name='fixed-single-case',argv=argv,status=status,exit_code=code,sha=subprocess.check_output(['git','rev-parse','HEAD'],cwd=repo,text=True).strip()))
        invoke('positive',['run',*common,'--output',output/'positive','--seconds',2],0)
        passed=F.load_report(output/'positive')
        assert passed['ok'] and len(passed['results'])==3
        invoke('positive-verify',['verify','--evidence',output/'positive'],0)
        # 报告以及原始双流缺失/改写都不得复查通过；每次恢复原字节。
        for relative in ('report.json',passed['commands'][-1]['stdout']):
            path=output/'positive'/relative
            original=path.read_bytes()
            path.write_bytes(original+'篡改'.encode())
            invoke('tamper-'+path.name,['verify','--evidence',output/'positive'],1)
            path.write_bytes(original)
            path.unlink()
            invoke('missing-'+path.name,['verify','--evidence',output/'positive'],1)
            path.write_bytes(original)
        (output/'report.json').write_text(json.dumps(dict(ok=True,controls=controls,
                   product_findings=False,scope='独立合成模块：失败/保全/原SHA重放/修复对照，与产品结论分开'),ensure_ascii=False,indent=2),encoding='utf-8')
    finally:
        F.remove_owned(root)


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    for option in ('go','cache','output'):
        parser.add_argument('--'+option,type=Path)
    args,remaining=parser.parse_known_args()
    supplied=[bool(args.go),bool(args.cache),bool(args.output)]
    if any(supplied) and not all(supplied):
        parser.error('真实负控制需要同时提供--go/--cache/--output')
    result=unittest.TextTestRunner(verbosity=2).run(unittest.defaultTestLoader.loadTestsFromTestCase(Contracts))
    if not result.wasSuccessful():
        sys.exit(1)
    if all(supplied):
        native_controls(args)
