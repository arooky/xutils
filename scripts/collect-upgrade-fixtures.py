"""有界收集三栈六份已留存的真实旧版实物，不重建、不使用本机未知安装。"""
import argparse
import copy
import importlib.util
import json
import os
from pathlib import Path
import re
import subprocess
import sys

sys.dont_write_bytecode=True
spec=importlib.util.spec_from_file_location('deps',Path(__file__).with_name('binary-dependencies.py'))
d=importlib.util.module_from_spec(spec);spec.loader.exec_module(d)


def digest(data):
    import hashlib
    return hashlib.sha256(data).hexdigest()


def read(path):return json.loads(Path(path).read_text(encoding='utf-8-sig'))


def wsl(path):
    value=str(path).replace('\\','/')
    return '/mnt/'+value[0].lower()+value[2:]


def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--run',type=Path,required=True)
    p.add_argument('--materials',type=Path,required=True)
    p.add_argument('--repo',type=Path,required=True)
    a=p.parse_args();inputs=read(a.materials/'inputs-complete.json');rows=[];evidence=[]
    roots=a.run.parent
    def git(*args):return subprocess.check_output(['git','-C',str(a.repo),*args]).decode().strip()
    for tool,version,task in [('whichx','0.6.5','20261122-whichx-verify'),
                              ('retryx','0.3.1','20261122-retryx-verify-c42f19'),
                              ('proctree','0.5.2','20261123-proctree-next')]:
        for platform in ('win-x64','linux-x64'):
            win=platform=='win-x64';native='windows' if win else 'linux'
            row=copy.deepcopy(next(x for x in inputs['artifacts'] if x['tool']==tool and x['platform']==platform))
            root=roots/task
            if tool=='whichx':
                directory=root/(native+'-delivery')
                path=directory/('aot-whichx'+('.exe' if win else ''))
                acceptance=read(directory/'aot-acceptance.json');artifact=read(directory/'artifacts.json')[0]
                source=acceptance['sha'];original_hash=artifact['sha256']
                if acceptance['exitCode']!=0:raise ValueError('原AOT验收失败')
                proof_files=[directory/'aot-acceptance.json',directory/'artifacts.json',directory/'aot-report.json']
                project=git('show',source+':xutils-dotnet/src/Whichx/Whichx.csproj')
                refs=re.findall(r'<PackageReference Include="([^"]+)" Version="([^"]+)"',project)
                if refs!=[('System.CommandLine','2.0.10')]:raise ValueError('旧Whichx依赖不同，不能继承当前许可')
                license_equivalence=dict(runtime='10.0.15',packages=dict(refs),projectSourceSha256=digest(project.encode()))
            elif tool=='retryx':
                path=root/native/'artifacts'/('retryx'+('.exe' if win else ''))
                metadata=subprocess.check_output(['go','version','-m',str(path)]).decode()
                settings=dict(re.findall(r'^\s*build\s+(\S+?)=(.*)$',metadata,re.M))
                if settings['vcs.modified']!='false' or settings['GOOS']!=native:raise ValueError('旧Go实物来源不符')
                source=settings['vcs.revision'];original_hash=digest(path.read_bytes())
                row['dependencies']['buildSettings']=settings
                old_go=re.search(r': (go[0-9.]+)',metadata)[1]
                old_modules=[dict(module=m,version=v,sum=s) for m,v,s in re.findall(r'^\s*dep\s+(\S+)\s+(\S+)\s+(\S+)',metadata,re.M)]
                if old_go!=row['dependencies']['toolchain'] or old_modules!=row['dependencies']['modules']:
                    raise ValueError('旧Go工具链/模块hash不同，不能继承当前许可')
                license_equivalence=dict(toolchain=old_go,modules=old_modules,proof='原Go实物内嵌metadata与当前各license模块版本/hash逐项相等')
                proof_files=[root/'evidence-summary.json']
            else:
                directory=root/(native+'-controlled-smoke-final')
                path=directory/'release-artifacts'/('proctree'+('.exe' if win else ''))
                proof=root/(native+'-accepted')/'equivalence.json';document=read(proof)
                source=document['sourceSha'];original_hash=document['artifactSha256']
                proof_files=[proof,root/('accepted-check-'+native+'-release.json')]
                manifest=git('show',source+':xutils-cpp/vcpkg.json')
                original=json.loads(manifest)
                if original['builtin-baseline']!=row['dependencies']['versionBasis']['builtinBaseline']:
                    raise ValueError('旧Proctree依赖基线不同，不能继承当前许可')
                cmake=git('show',source+':xutils-cpp/apps/proctree/CMakeLists.txt')
                if 'CLI11::CLI11' not in cmake or 'nlohmann_json::nlohmann_json' not in cmake:
                    raise ValueError('旧Proctree链接目标需重新核实')
                license_equivalence=dict(builtinBaseline=original['builtin-baseline'],components=row['dependencies']['components'],
                                         originalManifestSha256=digest(manifest.encode()),cmakeTargetSha256=digest(cmake.encode()))
            data=path.read_bytes()
            if digest(data)!=original_hash:raise ValueError('历史实物hash不符')
            tag=tool+'-v'+version;tagcommit=git('rev-parse',tag+'^{commit}')
            ancestry=subprocess.run(['git','-C',str(a.repo),'merge-base','--is-ancestor',source,tagcommit],capture_output=True)
            equivalence=None
            if ancestry.returncode!=0:
                tree='xutils-dotnet' if tool=='whichx' else 'xutils-cpp' if tool=='proctree' else 'xutils-go'
                actual=git('rev-parse',source+':'+tree);at_tag=git('rev-parse',tagcommit+':'+tree)
                if actual!=at_tag:raise ValueError('旧版实际构建源码与产品标签整栈树不等价')
                equivalence=dict(policy='entire-stack-tree',path=tree,gitObject=actual,actualBuildSha=source,tagCommit=tagcommit)
            if win:
                dependency=d.pe(path)
            else:
                command=['wsl','-e','python3',wsl(Path(__file__).with_name('binary-dependencies.py').resolve()),wsl(path)]
                result=subprocess.run(command,capture_output=True,text=True,check=True)
                dependency=json.loads(result.stdout)
                evidence.append(dict(tool=tool,platform=platform,command=command,exitCode=result.returncode,stdout=result.stdout,stderr=result.stderr))
                dependency.pop('commands',None)
            dependency.update({k:v for k,v in row['dependencies'].items() if k not in ('imports','needed','symbolRequirements','symbolVersions','format','machine','peOsVersion','peSubsystemVersion','versionBasis')})
            if win:dependency['imports']=d.pe(path)['imports']
            row.update(version=version,sourceCommit=source,tag=tag,tagCommit=tagcommit,binary=str(path),artifactSha256=original_hash,dependencies=dependency)
            row['sourceProof']=dict(documents=[dict(id=x.name,sha256=digest(x.read_bytes())) for x in proof_files],equivalence=equivalence,
                                    thirdPartyEquivalence=license_equivalence)
            if tool=='whichx' and b'10.0.15+8e0f8ed2312954727f8919d7d1c2f78b483b4ee7' not in data:raise ValueError('旧AOT runtime不同，需收集对应许可')
            rows.append(row)
            evidence.append(dict(tool=tool,platform=platform,version=version,binary=str(path),actualBuildSha=source,tag=tag,
                                 sha256=original_hash,proofs=[dict(path=str(x),sha256=digest(x.read_bytes())) for x in proof_files],equivalence=equivalence))
    inputs['historical']=rows
    (a.materials/'inputs-with-history.json').write_text(json.dumps(inputs,ensure_ascii=False,indent=2),encoding='utf-8')
    (a.run/'historical-provenance.json').write_text(json.dumps(evidence,ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps(dict(historicalArtifacts=len(rows))))


if __name__=='__main__':main()
