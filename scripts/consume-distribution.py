"""从已复制离仓的完整分发目录验证66包、本平台30工具及三栈真实跨版事务。"""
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


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bundle',type=Path,required=True)
    parser.add_argument('--work',type=Path,required=True)
    parser.add_argument('--output',type=Path,required=True)
    a=parser.parse_args();a.work.mkdir(exist_ok=False)
    bundle=a.work/'distribution';shutil.copytree(a.bundle,bundle)
    spec=importlib.util.spec_from_file_location('package',bundle/'release-package.py')
    p=importlib.util.module_from_spec(spec);spec.loader.exec_module(p)
    index=p.loads((bundle/'index.json').read_bytes())
    if p.sha((bundle/'release-package.py').read_bytes())!=index['verifierSha256']:raise ValueError('随包校验器hash不符')
    report=dict(system=platform.platform(),machine=platform.machine(),platform=p.SYSTEM,sourceBundle=str(a.bundle),
                privateWork=str(a.work),indexSha256=p.sha((bundle/'index.json').read_bytes()),verified=[],installed=[],upgrades=[],probes=[],ok=False)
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
    cwd=a.work/'cwd';cwd.mkdir()
    handles=[]
    if os.name=='nt':
        import ctypes
        ctypes.windll.kernel32.SetErrorMode(0x0001|0x8000)
    def probe(exe,args,env=None):
        command=[str(exe),*args]
        r=subprocess.run(command,input=b'',capture_output=True,cwd=cwd,env=env or environment,timeout=20)
        row=dict(command=command,exitCode=r.returncode,stdout=r.stdout.decode('utf-8-sig',errors='replace'),stderr=r.stderr.decode('utf-8-sig',errors='replace'))
        report['probes'].append(row);save();return row
    def identity(root,entry):
        state=p.current(root,entry['tool']);exe=Path(state['executable'])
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
        root=a.work/'install';p.initialize(root)
        (root/'用户文件.txt').write_text('原用户内容',encoding='utf-8')
        for entry in native:
            path=bundle/entry['package']
            p.install(path,root,tool=entry['tool'],version=entry['version'],package_hash=entry['sha256'])
            report['installed'].append(identity(root,entry));save()
            before=snapshot(root)
            # 全30工具验证幂等安装和不合理跨版请求拒绝，不冒称这是30个真实旧版升级。
            p.install(path,root,tool=entry['tool'],version=entry['version'],package_hash=entry['sha256'])
            try:p.install(path,root,tool=entry['tool'],version='99.0.0',package_hash=entry['sha256'])
            except ValueError:pass
            else:raise ValueError('错版本未拒绝')
            if before!=snapshot(root):raise ValueError('拒绝后安装发生变化')
        for tool in ('whichx','retryx','proctree'):
            old=next(x for x in index['artifacts'] if x['tool']==tool and x['platform']==p.SYSTEM and x['historical'])
            new=next(x for x in native if x['tool']==tool)
            if old['artifactSha256']==new['artifactSha256'] or old['version']==new['version']:raise ValueError('不是真实跨版')
            private=a.work/('upgrade-'+tool);p.initialize(private)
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
            p.install(bundle/new['package'],private,tool=tool,version=new['version'],package_hash=new['sha256']);identity(private,new)
            p.rollback(private,tool);identity(private,old)
            if user.read_text(encoding='utf-8')!='升级保留':raise ValueError('用户文件丢失')
            report['upgrades'].append(dict(tool=tool,oldVersion=old['version'],newVersion=new['version'],
                    oldHash=old['artifactSha256'],newHash=new['artifactSha256'],failedInstallUnchanged=True,rollback=True,userFilePreserved=True,
                    windowsOldExeWriteDeleteLocked=os.name=='nt'));save()
        if marker.exists():raise ValueError('意外执行污染PATH中的命令')
        if (root/'用户文件.txt').read_text(encoding='utf-8')!='原用户内容':raise ValueError('用户文件改变')
        if os.name=='nt':
            watch=next(x for x in native if x['tool']=='watchfile')
            source=Path(p.current(root,'watchfile')['executable']).parent
            missing=a.work/'missing-dependency';shutil.copytree(source,missing)
            (missing/'libcrypto-3-x64.dll').unlink()
            negative=probe(missing/'watchfile.exe',['--version'])
            if negative['exitCode']==0:raise ValueError('移除必需DLL仍意外成功')
            report['dependencyFailure']=dict(kind='私有副本移除原OpenSSL DLL；原安装不变',exitCode=negative['exitCode'])
        else:
            poisonlib=a.work/'invalid-system-library';poisonlib.mkdir()
            (poisonlib/'libstdc++.so.6').write_bytes(b'not an ELF library')
            env=dict(environment,LD_LIBRARY_PATH=str(poisonlib))
            negative=probe(Path(p.current(root,'ownx')['executable']),['--version'],env)
            if negative['exitCode']==0:raise ValueError('无效系统依赖未失败')
            report['dependencyFailure']=dict(kind='显式私有LD_LIBRARY_PATH注入无效libstdc++，不移除系统文件；原安装不变',exitCode=negative['exitCode'])
        report.update(ok=True,currentPackages=60,historicalPackages=6,nativeTools=30,
                      transactionalApplicability='30工具同一无产品分支安装器：每工具真实包安装/完整性、幂等与错版本拒绝；三栈代表真实跨版本，不宣称30工具各自跨版',pathPoisonNotExecuted=True)
        save()
    except Exception as error:
        report['error']=repr(error);save();raise
    finally:
        if os.name=='nt':
            for handle in handles:ctypes.windll.kernel32.CloseHandle(ctypes.c_void_p(handle))
    print(json.dumps({k:report[k] for k in ('ok','platform','currentPackages','historicalPackages','nativeTools')},ensure_ascii=False))


if __name__=='__main__':main()
