"""将原 C++ 许可/链接证据与 Encx LGPL 重链材料纳入本轮包输入。"""
import argparse
import importlib.util
import json
from pathlib import Path
import re
import subprocess
import sys
import zipfile

sys.dont_write_bytecode=True
spec=importlib.util.spec_from_file_location('package',Path(__file__).with_name('release-package.py'))
p=importlib.util.module_from_spec(spec);spec.loader.exec_module(p)


def read(path):return json.loads(Path(path).read_text(encoding='utf-8-sig'))


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--run',type=Path,required=True)
    parser.add_argument('--materials',type=Path,required=True)
    parser.add_argument('--repo',type=Path,required=True)
    parser.add_argument('--vcpkg',type=Path,required=True,help='包含原builtin-baseline Git对象的官方vcpkg缓存，仅读')
    a=parser.parse_args();inputs=read(a.materials/'inputs.json')
    extracts=read(a.run/'parent/cpp-license-audit/index.json')
    original=next(t for t in extracts if t['key']=='encx-windows')['selected']
    versions={'cli11':'2.6.1','nlohmann-json':'3.12.0#2','openssl':'3.6.1#2',
              'blake3':'1.8.3','sqlite3':'3.51.2','libiconv':'1.18#3'}
    components={}
    for name,version in versions.items():
        selected=next(x for x in original if x['member'].endswith('x64-windows-static/share/'+name+'/copyright'))
        data=Path(selected['path']).read_bytes()
        if p.sha(data)!=selected['sha256']:raise ValueError('原许可hash变化')
        filename='licenses/'+name+'-'+version.replace('#','-port')+'.txt'
        (a.materials/filename).write_bytes(data)
        spdx=next(x for x in original if x['member'].endswith('x64-windows-static/share/'+name+'/vcpkg.spdx.json'))
        document=read(spdx['path'])
        url=next((x.get('downloadLocation') for x in document['packages']
                  if x.get('downloadLocation','').startswith('https://')),'https://github.com/microsoft/vcpkg')
        item=dict(component=name,version=version,file=filename,sha256=p.sha(data),source=url,
                  basis='实际历史vcpkg安装包copyright；同版本原configure/status/SPDX及实际源码链接目标交叉核对')
        inputs['sources'].append(item);components[name]=item
    link_source=a.run/'parent/encx-relink-source'
    relink=a.materials/'relink';relink.mkdir(exist_ok=True)
    link_files=('main.obj','run.obj','utf8.obj','execute.obj','encx_core.lib','encx_output.lib',
                'CLI11.lib','iconv.lib','charset-debug.lib')
    for name in link_files:(relink/name).write_bytes((link_source/name).read_bytes())
    (relink/'relink.py').write_bytes(Path(__file__).with_name('encx-relink.py').read_bytes())
    source=(link_source/'libiconv-1.18.tar.gz').read_bytes()
    import hashlib
    if hashlib.sha512(source).hexdigest()!='a55eb3b7b785a78ab8918db8af541c9e11deb5ff4f89d54483287711ed797d87848ce0eafffa7ce26d9a7adb4b5a9891cb484f94bd4f51d3ce97a6a47b4c719a':
        raise ValueError('历史libiconv1.18源归档不符')
    (relink/'libiconv-source.tar.gz').write_bytes(source)
    encx=next(x for x in inputs['artifacts'] if x['tool']=='encx' and x['platform']=='win-x64')
    raw=subprocess.check_output(['git','-C',str(a.repo),'-c','core.autocrlf=false','archive','--format=tar.gz',encx['sourceCommit'],'xutils-cpp'])
    (relink/'project-source.tar.gz').write_bytes(raw)
    with zipfile.ZipFile(relink/'port-recipe.zip','w',compression=zipfile.ZIP_DEFLATED) as archive:
        for name in ('portfile.cmake','vcpkg.json','usage','vcpkg-cmake-wrapper.cmake',
                     '0002-Config-for-MSVC.patch','0003-Add-export.patch','0004-ModuleFileName.patch'):
            archive.writestr(name,(link_source/name).read_bytes())
    guide='''# Encx Windows 重链接材料

本工具的 GNU libiconv 1.18 按 LGPL 2.1 分发；应用本体按包内 MIT。允许修改该库并重链接本应用，允许为调试该库修改而对本应用进行逆向工程。随包含库的完整原始源码、实际三补丁和历史 vcpkg 配方，以及应用实际构建提交的完整 C++ 源码、原机器对象和所需原静态库。

在有合法 Microsoft Visual Studio C++ x64 工具链的 x64 Native Tools 终端中运行 `python relink.py --link <link.exe绝对路径> --iconv <新iconv.lib绝对路径> --charset <新charset.lib绝对路径> --output <新encx.exe绝对路径>`。输出必须不存在。原版重链可用本目录 iconv.lib，--charset可省略以使用原charset-debug.lib；修改libcharset时用该参数替换。要替换库，请先解开 libiconv-source.tar.gz，并按 port-recipe.zip 的原配方应用三个补丁，以相同 MSVC 静态 CRT/x64 配置构建 Release iconv.lib，再传给该命令。portfile 的构建依赖为 vcpkg-cmake（2024-04-23）/vcpkg-cmake-config（2024-05-23），其官方构建脚本可由 vcpkg 按项目清单基线恢复；不需要此工具链即可使用原对象直接替换兼容库重链。

原链接命令使用 debug charset.lib，随包保留该原件，未替换为另一份 Release 库。原对象/库保留编译器嵌入工程路径，仅用于重链，不含原始本机日志。未附带 VS 编译器或系统 SDK。应用源码可自行修改重建；CMake项目需恢复 CLI11/nlohmann-json/libiconv 等清单依赖，仅构建 encx 目标。
'''
    (relink/'README.zh-CN.md').write_text(guide,encoding='utf-8')
    cpp_tools={'encx','hashx','headx','ownx','pidofx','proctree','watchfile'}
    evidence=[]
    roots=a.run.parent
    for dirname in ('20261124-hashx-ux','20261124-headx-ux','20261124-proctree-ux','20261123-pidofx-r5','20261121-watchfile-e1a8eb23','20261120-ownx-v010-c83e21','20261124-encx-ux'):
        for path in (roots/dirname).rglob('*'):
            if path.is_file() and path.suffix in ('.log','.stdout','.txt') and path.stat().st_size<5000000:
                text=path.read_text(encoding='utf-8',errors='replace')
                found=sorted(set(re.findall(r'(?:cli11|nlohmann-json|openssl|blake3|sqlite3):[a-z0-9-]+@[0-9.#]+',text)))
                if found:evidence.append(dict(task=dirname,path=str(path),sha256=p.sha(path.read_bytes()),packages=found))
    matrix=[]
    for row in inputs['artifacts']:
        if row['tool'] not in cpp_tools:continue
        names=['cli11','nlohmann-json']
        if row['tool']=='hashx':names+=['openssl','blake3','sqlite3']
        if row['tool']=='watchfile':names+=['openssl']
        if row['tool']=='encx' and row['platform']=='win-x64':names+=['libiconv']
        row['thirdParty']=[components[n] for n in names]
        row['dependencies']['components']=[dict(name=n,version=versions[n]) for n in names]
        manifest_raw=subprocess.check_output(['git','-C',str(a.repo),'show',row['sourceCommit']+':xutils-cpp/vcpkg.json'])
        manifest=json.loads(manifest_raw)
        baseline=manifest['builtin-baseline']
        registry_raw=subprocess.check_output(['git','-C',str(a.vcpkg),'show',baseline+':versions/baseline.json'])
        registry=json.loads(registry_raw)['default']
        resolved={n:registry[n]['baseline']+('#'+str(registry[n]['port-version']) if registry[n]['port-version'] else '') for n in names}
        if resolved!={n:versions[n] for n in names}:raise ValueError('实际源码基线依赖版本与包声明不符')
        cmake=subprocess.check_output(['git','-C',str(a.repo),'show',row['sourceCommit']+':xutils-cpp/apps/'+row['tool']+'/CMakeLists.txt'])
        task={'encx':'20261124-encx-ux','hashx':'20261124-hashx-ux','headx':'20261124-headx-ux',
              'proctree':'20261124-proctree-ux','pidofx':'20261123-pidofx-r5',
              'watchfile':'20261121-watchfile-e1a8eb23','ownx':'20261120-ownx-v010-c83e21'}[row['tool']]
        matching=[x for x in evidence if x['task']==task and any(('x64-linux' if row['platform']=='linux-x64' else 'x64-windows') in z for z in x['packages'])]
        if row['tool']=='ownx':
            audit_path=a.run/('ownx-'+row['platform']+'-dependency-cache.json')
            audit=read(audit_path)
            if {x['component']:x['version'] for x in audit['headers']}!={'cli11':'2.6.1','nlohmann-json':'3.12.0'}:
                raise ValueError('Ownx原构建缓存头版本不符')
            matching.append(dict(path=str(audit_path),sha256=p.sha(audit_path.read_bytes()),
                basis='原构建日志实际引用路径与该缓存版本头，结合源码原builtin-baseline锁；仅读原共享缓存'))
        if not matching:raise ValueError('当前工具/平台缺原始已安装版本日志：'+str((row['tool'],row['platform'])))
        basis=dict(tool=row['tool'],platform=row['platform'],actualBuildSha=row['sourceCommit'],artifactSha256=row['artifactSha256'],
                   vcpkgManifestSha256=p.sha(manifest_raw),builtinBaseline=baseline,
                   registryBaselineSha256=p.sha(registry_raw),resolved=resolved,cmakeTargetSha256=p.sha(cmake),
                   installedVersionEvidence=matching)
        matrix.append(basis)
        row['dependencies']['versionBasis']={k:v for k,v in basis.items() if k!='installedVersionEvidence'}
        row['dependencies']['systemLibraryLicenses']='未随包复制系统库；libc/libstdc++/Windows系统API/UCRT/VC运行库由目标系统提供，遵守其各自许可'
        if row['tool']=='encx' and row['platform']=='win-x64':
            row['extraFiles']={'relink/'+x.name:str(x) for x in relink.iterdir()}
            row['dependencies']['libiconvCompliance']='LGPL2.1：原库完整源码、实际补丁、应用源码与原对象及可替换库重链入口随包；未将独立GPL iconv程序作为可执行文件分发'
        if row['tool']=='encx' and row['platform']=='linux-x64':
            row['dependencies']['iconv']='原CMake Iconv_IS_BUILT_IN Success：系统libc内置，不静态链接GNU libiconv'
        if row['tool']=='watchfile' and row['platform']=='win-x64':
            dll=roots/'20261121-watchfile-e1a8eb23/artifacts/windows-release/libcrypto-3-x64.dll'
            if p.sha(dll.read_bytes())!='1bb6b77aaa628370781b6f2300a8886ef686186ef1db2351f99251cdbab2c18f':raise ValueError('原OpenSSL DLL变化')
            row['extraFiles']={'libcrypto-3-x64.dll':str(dll)}
            row['dependencies']['bundledRuntime']=[dict(file=dll.name,sha256=p.sha(dll.read_bytes()),version='OpenSSL3.6.1',source='原发布归档与原结构化工件hash绑定')]
    (a.materials/'inputs-complete.json').write_bytes(p.encoded(inputs))
    (a.run/'cpp-dependency-license-evidence.json').write_bytes(p.encoded(dict(matrix=matrix,logs=evidence,components=components)))
    print(json.dumps(dict(cppArtifacts=14,relinkFiles=len(list(relink.iterdir())),sourceLicenses=len(inputs['sources']))))


if __name__=='__main__':main()
