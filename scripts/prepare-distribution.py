"""从已证明实物收集本轮包输入；许可证来自原包/缓存和明确源码提交。"""
import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import urllib.request

sys.dont_write_bytecode = True


def module(name):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name(name+'.py'))
    m = importlib.util.module_from_spec(spec);spec.loader.exec_module(m)
    return m


package = module('release-package')
deps = module('binary-dependencies')
DOTNET = {'diffline','envx','gitrecent','gitwhy','jsoncheck','kvx','linex','newerx','pathx','runx','timex','whichx'}
CPP = {'encx','hashx','headx','ownx','pidofx','proctree','watchfile'}


def read(path):
    return json.loads(Path(path).read_text(encoding='utf-8-sig'))


def public_proof(entry, manifest_hash):
    binding=entry['binding']
    documents=[]
    def collect(value):
        if isinstance(value,dict):
            if 'path' in value and 'sha256' in value:
                documents.append(dict(id=Path(str(value['path']).replace('\\','/')).name,sha256=value['sha256']))
            for child in value.values():collect(child)
        elif isinstance(value,list):
            for child in value:collect(child)
    collect(binding)
    return dict(artifactManifestSha256=manifest_hash,bindingKind=binding['kind'],
                originalEvidenceFingerprints=documents,sourceVersionFile=entry['sourceVersionFile'],
                sourceEquivalence=entry.get('equivalence'),
                note='这里只附必要公开来源字段及原证据hash；完整本机原记录不随包，校验和不提供签名认证')


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--manifest',type=Path,required=True)
    p.add_argument('--run',type=Path,required=True)
    p.add_argument('--nuget',type=Path,required=True)
    p.add_argument('--linux-runtime-pack',type=Path,required=True,help='实际Linux NativeAOT runtime10.0.15包目录或其逐字节保全副本')
    p.add_argument('--gomodcache',type=Path,required=True)
    p.add_argument('--output',type=Path,required=True)
    a = p.parse_args()
    a.output.mkdir(exist_ok=False)
    licenses = a.output/'licenses';licenses.mkdir()
    sources = []

    def license_file(component, version, data, source, basis):
        name = re.sub('[^a-zA-Z0-9._-]','_',component+'-'+version)+'.txt'
        path = licenses/name
        if path.exists() and path.read_bytes()!=data: raise ValueError('许可名冲突')
        path.write_bytes(data)
        item = dict(component=component,version=version,file='licenses/'+name,
                    sha256=package.sha(data),source=source,basis=basis)
        if item not in sources:sources.append(item)
        return item

    def downloaded(component, version, url, basis):
        with urllib.request.urlopen(url) as response:data=response.read()
        return license_file(component,version,data,url,basis)

    runtime = a.nuget/'microsoft.netcore.app.runtime.win-x64/10.0.15'
    net_licenses = [license_file('dotnet-runtime','10.0.15',(runtime/'LICENSE.TXT').read_bytes(),
                    'https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.win-x64/10.0.15',
                    '实际实物内嵌10.0.15与runtime commit；原runtime pack许可'),
                    license_file('dotnet-runtime-third-party','10.0.15',(runtime/'THIRD-PARTY-NOTICES.TXT').read_bytes(),
                    'https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.win-x64/10.0.15',
                    'NativeAOT静态runtime实际包第三方声明')]
    net_licenses.append(downloaded('System.CommandLine','2.0.10',
        'https://raw.githubusercontent.com/dotnet/dotnet/f7d90799ce4ef09a0bb257852a57248d2a8fb8dd/LICENSE.TXT',
        '原NuGet nuspec repository commit与无net8依赖分支；项目net10.0'))
    linux_net_licenses=[license_file('dotnet-runtime-linux','10.0.15',(a.linux_runtime_pack/'LICENSE.TXT').read_bytes(),
            'https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.linux-x64/10.0.15','实际Linux runtime pack原始许可'),
        license_file('dotnet-runtime-third-party-linux','10.0.15',(a.linux_runtime_pack/'THIRD-PARTY-NOTICES.TXT').read_bytes(),
            'https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.linux-x64/10.0.15','实际Linux runtime pack原始第三方声明'),net_licenses[-1]]
    yaml = downloaded('YamlDotNet','18.1.0',
        'https://raw.githubusercontent.com/aaubry/YamlDotNet/748334a8fa7c227740018b284b71ad95cc6b7fc7/LICENSE.txt',
        '原NuGet nuspec repository commit；net10.0依赖组为空')
    linux = {r['tool']:r for r in read(a.run/'parent/linux-abi-independent.json')}
    rows = []
    for entry in read(a.manifest)['artifacts']:
        path = Path(entry['path']);data=path.read_bytes()
        if package.sha(data)!=entry['sha256']:raise ValueError('原实物hash变化')
        row = dict(tool=entry['tool'],platform='win-x64' if entry['platform']=='windows' else 'linux-x64',
                   version=entry['version'],sourceCommit=entry['sourceCommit'],tag=entry['tag'],tagCommit=entry['tagCommit'],
                   artifactSha256=entry['sha256'],binary=str(path),thirdParty=[])
        row['sourceProof']=public_proof(entry,package.sha(a.manifest.read_bytes()))
        if entry['platform']=='windows':
            dependency=deps.pe(path)
            dependency['systemRequirements'] = ['x64 Windows，系统提供所有列出的Windows API/UCRT导入；最低旧版系统未认证']
            if any(i['library'].lower() in ('msvcp140.dll','vcruntime140.dll','vcruntime140_1.dll') for i in dependency['imports']):
                dependency['systemRequirements'].append('预先安装Microsoft Visual C++ 2015-2022及后续v14 x64 Redistributable，满足所列导入符号；不从开发机复制系统DLL')
                dependency['redistributableSource']='https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist'
            dependency['validatedSystem']='Windows 11 x64 10.0.26300；本轮在此系统实跑，未认证旧Windows'
        else:
            abi=linux[entry['tool']]
            if abi['sha256']!=entry['sha256']:raise ValueError('Linux ABI实物hash不符')
            dependency=dict(format='ELF64',machine='x86_64',needed=abi['needed'],symbolRequirements=abi['symbolRequirements'],
                static=not abi['needed'],systemRequirements=['x64 Linux内核与ELF加载器，系统满足所列NEEDED库及所有版本符号；ABI下限不是旧发行版实测'],
                validatedSystem='Ubuntu 26.04 / WSL2 x86_64，glibc 2.43；完整宿主版本保留本机验收记录')
        tool=entry['tool']
        if tool in DOTNET:
            if not re.search(rb'10\.0\.15\+8e0f8ed2312954727f8919d7d1c2f78b483b4ee7',data):
                raise ValueError('NativeAOT runtime实际版本未证明')
            dependency.update(stack='dotnet-nativeaot',runtime='10.0.15',runtimeCommit='8e0f8ed2312954727f8919d7d1c2f78b483b4ee7',
                              managedRuntimeRequired=False,invariantGlobalization=True)
            row['thirdParty']=[*(net_licenses if entry['platform']=='windows' else linux_net_licenses)]+([yaml] if tool=='kvx' else [])
        elif tool in CPP:
            dependency['stack']='cpp'
        else:
            text=subprocess.check_output(['go','version','-m',str(path)],text=True)
            version=re.search(r': (go[0-9.]+)',text)[1]
            dependency.update(stack='go',toolchain=version,
                buildSettings=dict(re.findall(r'^\s*build\s+(\S+?)=(.*)$',text,re.M)),
                modules=[dict(module=m,version=v,sum=s) for m,v,s in re.findall(r'^\s*dep\s+(\S+)\s+(\S+)\s+(\S+)',text,re.M)])
            row['thirdParty'].append(downloaded('go',version,
                'https://raw.githubusercontent.com/golang/go/'+version+'/LICENSE', '实物go version -m原工具链'))
            for m in dependency['modules']:
                local=a.gomodcache/(m['module']+'@'+m['version'])/'LICENSE'
                row['thirdParty'].append(license_file(m['module'],m['version'],local.read_bytes(),
                    'https://proxy.golang.org/'+m['module']+'/@v/'+m['version']+'.zip',
                    '实物go version -m模块路径/版本/hash及已恢复模块缓存LICENSE'))
        embedded=re.findall(rb'(?:[A-Za-z]:[\\/](?:Projects|Users|Program Files)[ -~]{1,240}|/home/[ -~]{1,240})',data)
        row['embeddedBuildPaths']=dict(count=len(embedded),classification='编译器PDB/工程/依赖源码诊断路径；保留原实物，不承诺二进制无构建路径')
        row['dependencies']=dependency
        rows.append(row)
    (a.output/'inputs.json').write_bytes(package.encoded(dict(artifacts=rows,sources=sources)))
    print(json.dumps(dict(artifacts=len(rows),licenseFiles=len(sources)),ensure_ascii=False))


if __name__=='__main__':main()
