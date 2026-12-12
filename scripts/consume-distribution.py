"""从已复制离仓的完整分发目录验证当前/历史/差量旧包、30工具及真实跨版事务。"""
import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import platform
import shutil
import subprocess
import sys

sys.dont_write_bytecode=True
SAFE={'pathx':['normalize','.','--json'],'whichx':['resolve','f11-definitely-missing-command','--json'],
      'urlx':['https://example.invalid/','--json'],'exitx':['0','--json'],
      'dnsx':['bad domain','--json'],'portcheck':['bad-target','--json'],
      'driftx':['diff','f11-missing-a.json','f11-missing-b.json','--json'],
      'runx':['show','f11-missing-record','--json'],'gitrecent':['--json','--days','invalid'],
      'gitwhy':['--json'],'sizex':['f11-missing-input','--json']}


def upgrade_plan(work, representative, delta_pairs):
    """历史代表和本批差量各有独立安装根，同工具的不同旧版覆盖均保留。"""
    for kind,pairs in [('historical',representative),('delta',delta_pairs)]:
        for old,new in pairs:
            yield dict(kind=kind,old=old,new=new,private=work/('upgrade-'+kind+'-'+new['tool']))


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bundle',type=Path,required=True)
    parser.add_argument('--work',type=Path,required=True)
    parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--manager',type=Path,help='另行取得的可信新版release-package.py；复制到离仓目录后用setup/status/rollback验收，不改冻结bundle')
    a=parser.parse_args();a.work.mkdir(exist_ok=False)
    bundle=a.work/'distribution';shutil.copytree(a.bundle,bundle)
    manager=None
    if a.manager:
        manager=a.work/'manager'/'release-package.py';manager.parent.mkdir()
        shutil.copyfile(a.manager,manager)
    spec=importlib.util.spec_from_file_location('package',bundle/'release-package.py')
    p=importlib.util.module_from_spec(spec);spec.loader.exec_module(p)
    index=p.verify_bundle(bundle)
    if p.sha((bundle/'release-package.py').read_bytes())!=index['verifierSha256']:raise ValueError('随包校验器hash不符')
    report=dict(system=platform.platform(),machine=platform.machine(),platform=p.SYSTEM,sourceBundle=str(a.bundle),
                privateWork=str(a.work),indexSha256=p.sha((bundle/'index.json').read_bytes()),verified=[],installed=[],upgrades=[],probes=[],ok=False)
    if manager:report['manager']=dict(sha256=p.sha(manager.read_bytes()),path=str(manager),bundleUnmodified=True)
    # 即使中途失败，也保留此前实跑双流和状态。
    def save():a.output.write_bytes(p.encoded(report))
    environment=os.environ.copy()
    environment.pop('LD_LIBRARY_PATH',None);environment.pop('LD_PRELOAD',None)
    poison=a.work/'path-poison';poison.mkdir()
    marker=a.work/'unexpected-path-execution'
    for tool in {x['tool'] for x in index['artifacts']}|{'git','dotnet'}:
        name=tool+('.cmd' if os.name=='nt' else '')
        text='@echo unexpected > "'+str(marker)+'"\r\n@exit /b 91\r\n' if os.name=='nt' else '#!/bin/sh\necho unexpected > "'+str(marker)+'"\nexit 91\n'
        path=poison/name;path.write_text(text);path.chmod(0o755)
    environment['PATH']=str(poison)
    environment.update(PYTHONUTF8='1',PYTHONDONTWRITEBYTECODE='1')
    cwd=a.work/'cwd';cwd.mkdir()
    handles=[]
    if os.name=='nt':
        import ctypes
        ctypes.windll.kernel32.SetErrorMode(0x0001|0x8000)
    def probe(exe,args,env=None,timeout=20):
        command=[str(exe),*args]
        r=subprocess.run(command,input=b'',capture_output=True,cwd=cwd,env=env or environment,timeout=timeout)
        row=dict(command=command,exitCode=r.returncode,stdout=r.stdout.decode('utf-8-sig',errors='replace'),stderr=r.stderr.decode('utf-8-sig',errors='replace'))
        report['probes'].append(row);save();return row
    def managed(action,root,tool):
        args=['-B',str(manager),action,'--root',str(root),'--tool',tool]
        if action=='setup':args+=['--bundle',str(bundle)]
        result=probe(sys.executable,args,timeout=120)
        if result['exitCode']!=0 or result['stderr']:raise ValueError('管理入口失败：'+action+'/'+tool)
        return json.loads(result['stdout'])
    def identity(root,entry):
        state=managed('status',root,entry['tool']) if manager else p.current(root,entry['tool'])
        exe=Path(state['executable'])
        if p.sha(exe.read_bytes())!=entry['artifactSha256']:raise ValueError('安装实物hash不符')
        version=probe(exe,['--version']);help=probe(exe,['--help']);machine=probe(exe,SAFE.get(entry['tool'],['--json','--f11-invalid-option']))
        model=json.loads(machine['stdout'])
        if (version['exitCode']!=0 or version['stdout'].strip()!=entry['tool']+' '+entry['version'] or
                help['exitCode']!=0 or not help['stdout'].strip() or
                model['tool']!=entry['tool'] or model['version']!=entry['version']):raise ValueError('本平台实物身份不符')
        return dict(tool=entry['tool'],version=entry['version'],artifactSha256=entry['artifactSha256'],executable=str(exe),ok=True)
    def snapshot(root):return {x.relative_to(root).as_posix():p.sha(x.read_bytes()) for x in root.rglob('*') if x.is_file()}
    try:
        for entry in index['artifacts']:
            path=bundle/entry['package']
            p.read_package(path,expected_tool=entry['tool'],expected_version=entry['version'],expected_platform=entry['platform'],expected_hash=entry['sha256'])
            report['verified'].append(dict(package=entry['package'],sha256=entry['sha256'],ok=True));save()
        native=[x for x in index['artifacts'] if x['platform']==p.SYSTEM and not x['historical']]
        if len(native)!=30:raise ValueError('本平台必须30工具')
        delta_pairs=[]
        if 'delta-upgrades.json' in index['companions']:
            delta=p.loads((bundle/'delta-upgrades.json').read_bytes())
            if delta.get('format')!=1 or not isinstance(delta.get('upgrades'),list):raise ValueError('差量索引无效')
            seen=set()
            for pair in delta['upgrades']:
                key=(pair['tool'],pair['platform'])
                if key in seen:raise ValueError('差量升级身份重复')
                seen.add(key)
                old=pair['previous']
                if old['tool']!=pair['tool'] or old['platform']!=pair['platform'] or old['package'] not in index['companions']:
                    raise ValueError('差量旧包未被可信索引覆盖')
                p.read_package(bundle/old['package'],expected_tool=old['tool'],expected_version=old['version'],
                               expected_platform=old['platform'],expected_hash=old['sha256'])
                new=next(x for x in index['artifacts'] if not x['historical'] and x['package']==pair['current'])
                if new['tool']!=pair['tool'] or new['platform']!=pair['platform']:raise ValueError('差量新包身份不符')
                report['verified'].append(dict(package=old['package'],sha256=old['sha256'],kind='差量旧包',ok=True))
                if pair['platform']==p.SYSTEM:delta_pairs.append((old,new))
            for old in delta.get('retainedPrevious',[]):
                # verify_bundle 已逐件核对这些包的完整身份与来源；报告仍明确覆盖全部继承包。
                report['verified'].append(dict(package=old['package'],sha256=old['sha256'],kind='继承前版包',ok=True))
        root=a.work/'install'
        if not manager:p.initialize(root)
        for entry in native:
            path=bundle/entry['package']
            if manager:
                selected=managed('setup',root,entry['tool'])
                if selected['version']!=entry['version'] or selected['current']!=entry['sha256'] or selected['platform']!=p.SYSTEM:
                    raise ValueError('setup未选中唯一current')
            else:p.install(path,root,tool=entry['tool'],version=entry['version'],package_hash=entry['sha256'])
            if not (root/'用户文件.txt').exists():(root/'用户文件.txt').write_text('原用户内容',encoding='utf-8')
            report['installed'].append(identity(root,entry));save()
            before=snapshot(root)
            # 全30工具验证幂等安装和不合理跨版请求拒绝，不冒称这是30个真实旧版升级。
            if manager:managed('setup',root,entry['tool'])
            else:p.install(path,root,tool=entry['tool'],version=entry['version'],package_hash=entry['sha256'])
            try:p.install(path,root,tool=entry['tool'],version='99.0.0',package_hash=entry['sha256'])
            except ValueError:pass
            else:raise ValueError('错版本未拒绝')
            if before!=snapshot(root):raise ValueError('拒绝后安装发生变化')
        representative=[]
        for tool in ('whichx','retryx','proctree'):
            old=next(x for x in index['artifacts'] if x['tool']==tool and x['platform']==p.SYSTEM and x['historical'])
            representative.append((old,next(x for x in native if x['tool']==tool)))
        for plan in upgrade_plan(a.work,representative,delta_pairs):
            old,new=plan['old'],plan['new']
            tool=new['tool']
            if old['artifactSha256']==new['artifactSha256'] or old['version']==new['version']:raise ValueError('不是真实跨版')
            private=plan['private'];p.initialize(private)
            user=private/'用户文件.txt';user.write_text('升级保留',encoding='utf-8')
            p.install(bundle/old['package'],private,tool=tool,version=old['version'],package_hash=old['sha256']);identity(private,old)
            if os.name=='nt':
                create=ctypes.windll.kernel32.CreateFileW;create.restype=ctypes.c_void_p
                handle=create(p.current(private,tool)['executable'],0x80000000,1,None,3,0,None)
                if handle==ctypes.c_void_p(-1).value:raise OSError('不能获取旧EXE拒绝写删共享句柄')
                handles.append(handle)
            before=snapshot(private)
            def fail(point):
                if point=='extracted':raise OSError('注入解压后故障')
            try:p.install(bundle/new['package'],private,tool=tool,version=new['version'],package_hash=new['sha256'],fault=fail)
            except OSError:pass
            else:raise ValueError('故障未发生')
            if before!=snapshot(private):raise ValueError('失败改变旧安装')
            identity(private,old)
            if manager:managed('setup',private,tool)
            else:p.install(bundle/new['package'],private,tool=tool,version=new['version'],package_hash=new['sha256'])
            identity(private,new)
            if manager:managed('rollback',private,tool)
            else:p.rollback(private,tool)
            identity(private,old)
            if user.read_text(encoding='utf-8')!='升级保留':raise ValueError('用户文件丢失')
            report['upgrades'].append(dict(tool=tool,group=plan['kind'],oldVersion=old['version'],newVersion=new['version'],
                    oldHash=old['artifactSha256'],newHash=new['artifactSha256'],failedInstallUnchanged=True,rollback=True,userFilePreserved=True,
                    windowsOldExeWriteDeleteLocked=os.name=='nt'));save()
        if marker.exists():raise ValueError('意外执行污染PATH中的命令')
        if (root/'用户文件.txt').read_text(encoding='utf-8')!='原用户内容':raise ValueError('用户文件改变')
        if os.name=='nt':
            failures = []
            for tool in ('watchfile', 'encx', 'hashx'):
                source = Path(p.current(root, tool)['executable']).parent
                libraries = sorted(file.name for file in source.glob('*.dll'))
                if tool == 'watchfile' and 'libcrypto-3-x64.dll' not in libraries:
                    raise ValueError('Watchfile 缺少必要的 OpenSSL DLL')
                for name in libraries:
                    missing = a.work / ('missing-' + tool + '-' + name)
                    shutil.copytree(source, missing)
                    (missing / name).unlink()
                    negative = probe(missing / (tool + '.exe'), ['--version'])
                    if negative['exitCode'] == 0:
                        raise ValueError('私有副本移除必需 DLL 后仍成功：' + name)
                    failures.append(dict(tool=tool, file=name, exitCode=negative['exitCode']))
            report['dependencyFailure'] = dict(kind='私有副本分别移除各原 DLL，原安装不变',
                                               exitCode=failures[0]['exitCode'], probes=failures)
        else:
            poisonlib=a.work/'invalid-system-library';poisonlib.mkdir()
            (poisonlib/'libstdc++.so.6').write_bytes(b'not an ELF library')
            env=dict(environment,LD_LIBRARY_PATH=str(poisonlib))
            negative=probe(Path(p.current(root,'ownx')['executable']),['--version'],env)
            if negative['exitCode']==0:raise ValueError('无效系统依赖未失败')
            report['dependencyFailure']=dict(kind='显式私有LD_LIBRARY_PATH注入无效libstdc++，不移除系统文件；原安装不变',exitCode=negative['exitCode'])
        report.update(ok=True,currentPackages=60,historicalPackages=6,nativeTools=30,
                      deltaUpgradeTools=[new['tool'] for old,new in delta_pairs],
                      transactionalApplicability='30工具同一无产品分支安装器；三栈历史代表与差量每工具真实旧包升级回退分别列出，不宣称全部30工具各自跨版',pathPoisonNotExecuted=True)
        save()
    except Exception as error:
        report['error']=repr(error);save();raise
    finally:
        if os.name=='nt':
            for handle in handles:ctypes.windll.kernel32.CloseHandle(ctypes.c_void_p(handle))
    print(json.dumps({k:report[k] for k in ('ok','platform','currentPackages','historicalPackages','nativeTools')},ensure_ascii=False))


if __name__=='__main__':main()
