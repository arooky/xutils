"""给明确的新实物准备差量许可/依赖材料；旧材料只读，来源SHA不改标。"""
import argparse
import copy
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import urllib.request
import xml.etree.ElementTree as ET

sys.dont_write_bytecode = True

def module(name):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name(name + '.py'))
    value = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(value)
    return value

p = module('release-package')
deps = module('binary-dependencies')



DOTNET = {'diffline', 'envx', 'gitrecent', 'gitwhy', 'jsoncheck', 'kvx', 'linex', 'newerx', 'pathx', 'runx', 'timex', 'whichx'}


def dotnet_binding(data, original, platform, project_raw, props_raw):
    """新实物与实际构建项目绑定；仅复用同平台、同runtime/commit和同包版本许可。"""
    markers = set(re.findall(rb'(10\.\d+\.\d+)\+([0-9a-f]{40})', data))
    if len(markers) != 1:
        raise ValueError('新NativeAOT runtime标记缺失或有歧义')
    version, commit = (x.decode() for x in next(iter(markers)))
    old = original['dependencies']
    if old.get('stack') != 'dotnet-nativeaot' or old.get('runtime') != version or old.get('runtimeCommit') != commit:
        raise ValueError('新NativeAOT runtime与原许可绑定不一致，须提供新平台runtime许可原件')
    project, props = ET.fromstring(project_raw), ET.fromstring(props_raw)
    framework = project.findtext('.//TargetFramework') or props.findtext('.//TargetFramework')
    runtime_setting = props.findtext('.//RuntimeFrameworkVersion')
    if runtime_setting == '$(XutilsRuntimeVersion)':
        runtime_setting = props.findtext('.//XutilsRuntimeVersion')
    if framework != 'net10.0' or runtime_setting != version:
        raise ValueError('实际构建项目框架或runtime固定版本不匹配')
    if props.findtext('.//InvariantGlobalization') != 'true':
        raise ValueError('实际构建未证明InvariantGlobalization')
    packages = {}
    for item in project.findall('.//PackageReference'):
        name, value = item.get('Include'), item.get('Version')
        if not name or not value or name in packages:
            raise ValueError('项目包依赖缺少明确唯一版本')
        packages[name] = value
    expected_runtime = {'dotnet-runtime', 'dotnet-runtime-third-party'} if platform == 'win-x64' else {'dotnet-runtime-linux', 'dotnet-runtime-third-party-linux'}
    licenses = copy.deepcopy(original['thirdParty'])
    runtime_rows = [x for x in licenses if x['component'].startswith('dotnet-runtime')]
    if {x['component'] for x in runtime_rows} != expected_runtime or len(runtime_rows) != 2:
        raise ValueError('原runtime许可平台不匹配')
    for item in runtime_rows:
        if item['version'] != version or ('Microsoft.NETCore.App.Runtime.' + platform + '/' + version) not in item['source']:
            raise ValueError('原runtime许可来源版本或平台不匹配')
    package_rows = [x for x in licenses if not x['component'].startswith('dotnet-runtime')]
    if len(package_rows) != len(packages) or {x['component']: x['version'] for x in package_rows} != packages:
        raise ValueError('实际构建项目依赖与许可版本不一致')
    return dict(stack='dotnet-nativeaot', runtime=version, runtimeCommit=commit,
                managedRuntimeRequired=False, invariantGlobalization=True,
                packageVersionBasis=dict(packages=packages, sourceProjectSha256=p.sha(project_raw), sourceBuildPropsSha256=p.sha(props_raw))), licenses


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--repo', type=Path, required=True)
    parser.add_argument('--manifest', type=Path, required=True)
    parser.add_argument('--base-materials', type=Path, required=True)
    parser.add_argument('--vcpkg', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    a = parser.parse_args()
    def read(path):
        return p.loads(Path(path).read_bytes().decode('utf-8-sig'))
    def git(*args):
        return subprocess.check_output(['git', '-C', str(a.repo), *args], encoding='utf-8').strip()
    manifest = read(a.manifest)
    inputs = copy.deepcopy(read(a.base_materials / 'inputs-with-history.json'))
    a.output.mkdir(exist_ok=False)
    shutil.copytree(a.base_materials / 'licenses', a.output / 'licenses')
    sources = inputs['sources']
    for supplied in manifest.get('licenseSources', []):
        raw = Path(supplied['path']).read_bytes()
        if p.sha(raw) != supplied['sha256']:
            raise ValueError('新增许可原件hash变化')
        name = 'licenses/' + re.sub('[^a-zA-Z0-9._-]', '_', supplied['component'] + '-' + supplied['version']) + '.txt'
        existing = next((x for x in sources if x['component'] == supplied['component'] and x['version'] == supplied['version']), None)
        if existing:
            if existing['sha256'] != supplied['sha256']:
                raise ValueError('同版本许可原件冲突')
            continue
        target = a.output / name
        if target.exists() and target.read_bytes() != raw:
            raise ValueError('许可文件名冲突')
        target.write_bytes(raw)
        sources.append(dict(component=supplied['component'], version=supplied['version'], file=name,
                            sha256=supplied['sha256'], source=supplied['source'], basis=supplied['basis']))
    changed = []
    private = a.output / 'inspection'
    private.mkdir()
    for entry in manifest['artifacts']:
        tool, platform = entry['tool'], entry['platform']
        source, accepted, tag = entry['sourceCommit'], entry['acceptedSha'], entry['tag']
        assert git('cat-file', '-t', tag) == 'tag'
        assert git('rev-parse', tag + '^{}') == entry['tagCommit']
        original = next(x for x in inputs['artifacts'] if x['tool'] == tool and x['platform'] == platform)
        assert tuple(map(int, original['version'].split('.'))) < tuple(map(int, entry['version'].split('.')))
        path = Path(entry['path'])
        data = path.read_bytes()
        assert p.sha(data) == entry['sha256']
        paths = entry['productionPaths']
        for left, right in [(source, accepted), (accepted, entry['tagCommit'])]:
            assert not git('diff', '--name-only', left, right, '--', *paths), (tool, left, right)
        fingerprints = []
        for evidence in entry['evidence']:
            raw = Path(evidence['path']).read_bytes()
            assert p.sha(raw) == evidence['sha256']
            fingerprints.append({'id': Path(evidence['path']).name, 'sha256': evidence['sha256'], 'meaning': evidence['meaning']})
        row = {k: entry[k] for k in ['tool', 'platform', 'version', 'sourceCommit', 'tag', 'tagCommit']}
        row.update(binary=str(path), artifactSha256=p.sha(data), thirdParty=[])
        row['sourceProof'] = {'artifactManifestSha256': p.sha(a.manifest.read_bytes()), 'bindingKind': '新版本原实物与原验收来源逐件核验', 'originalEvidenceFingerprints': fingerprints, 'acceptedSha': accepted, 'sourceEquivalence': {'productionPaths': paths, 'buildToAcceptedChanged': [], 'acceptedToTagChanged': []}, 'note': '公开字段只保留原指纹与限定等同性，详细路径和日志留私有材料；原件未重编译'}
        if platform == 'win-x64':
            dependency = deps.pe(path)
            dependency['systemRequirements'] = ['x64 Windows，系统提供所列Windows API/UCRT；只承诺本轮实际验收Windows11 build26300，未认证旧系统']
            if any(x['library'].lower().startswith(('msvcp140', 'vcruntime140')) for x in dependency['imports']):
                dependency['systemRequirements'].append('预装Microsoft VC v14 x64 Runtime，实测基线14.51.36247.0；不从开发机复制或安装系统DLL')
                dependency['redistributableSource'] = 'https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist'
            dependency['validatedSystem'] = 'Windows 11 x64 10.0.26300'
        else:
            # 实际ELF由现有Linux readelf读取；其命令和原输出仅保全于私有inspection。
            script = subprocess.check_output(['wsl.exe', '--exec', 'wslpath', '-u', str(Path(__file__).with_name('binary-dependencies.py').resolve())], encoding='utf-8').strip()
            binary = subprocess.check_output(['wsl.exe', '--exec', 'wslpath', '-u', str(path.resolve())], encoding='utf-8').strip()
            raw = subprocess.check_output(['wsl.exe', '--exec', 'python3', script, binary])
            inspected = p.loads(raw)
            (private / (tool + '-' + platform + '-readelf.json')).write_bytes(raw)
            dependency = {k: v for k, v in inspected.items() if k != 'commands'}
            def highest(prefix):
                values = [x[len(prefix) + 1:] for x in dependency['symbolVersions'] if x.startswith(prefix + '_')]
                return max(values, key=lambda x: tuple(map(int, x.split('.')))) if values else None
            dependency['symbolRequirements'] = {x: highest(x) for x in ['GLIBC', 'GLIBCXX', 'CXXABI']}
            dependency['systemRequirements'] = ['x64 Linux加载器和所列NEEDED/符号版本；ABI仅必要下限，不是旧发行版验收']
            dependency['validatedSystem'] = 'Ubuntu26.04/WSL2 x86_64，glibc2.43；原完整宿主与本轮消费另存私有证据'
        if tool in DOTNET:
            # 读取实际build提交的项目列表，源码目录名称不从当前工作树猜测。
            entries = git('ls-tree', '-r', '--name-only', source, '--', 'xutils-dotnet/src').splitlines()
            candidates = [x for x in entries if x.lower().endswith('/' + tool + '.csproj')]
            if len(candidates) != 1:
                raise ValueError('实际构建工具项目不唯一')
            project_raw = subprocess.check_output(['git', '-C', str(a.repo), 'show', source + ':' + candidates[0]])
            props_raw = subprocess.check_output(['git', '-C', str(a.repo), 'show', source + ':xutils-dotnet/Directory.Build.props'])
            binding, row['thirdParty'] = dotnet_binding(data, original, platform, project_raw, props_raw)
            dependency.update(binding)
        elif tool in ['pidofx', 'ownx', 'watchfile']:
            dependency['stack'] = 'cpp'
            source_manifest = subprocess.check_output(['git', '-C', str(a.repo), 'show', source + ':xutils-cpp/vcpkg.json'])
            lock = p.loads(source_manifest)
            registry_raw = subprocess.check_output(['git', '-C', str(a.vcpkg), 'show', lock['builtin-baseline'] + ':versions/baseline.json'])
            registry = p.loads(registry_raw)['default']
            cmake_raw = subprocess.check_output(['git', '-C', str(a.repo), 'show', source + ':xutils-cpp/apps/' + tool + '/CMakeLists.txt'])
            cmake = cmake_raw.decode('utf-8-sig')
            assert 'CLI11::CLI11' in cmake and 'nlohmann_json::nlohmann_json' in cmake
            if tool == 'watchfile':assert 'OpenSSL::Crypto' in cmake
            row['thirdParty'] = copy.deepcopy(original['thirdParty'])
            if tool == 'watchfile':
                for item in row['thirdParty']:
                    current_license = next((x for x in manifest.get('licenseSources', []) if
                                            x['component'] == item['component'] and x['version'] == item['version']), None)
                    if current_license is None or current_license['sha256'] != item['sha256']:
                        raise ValueError('Watchfile必须绑定本次保全的同版本许可原文')
                    item['basis'] = '本次锁定同版本依赖；复用版权原文且与本次dependency-source保全原文hash一致，实际平台链接及provider证据另列versionBasis'
            components = []
            for item in row['thirdParty']:
                name = item['component']
                resolved = registry[name]['baseline'] + ('#' + str(registry[name]['port-version']) if registry[name]['port-version'] else '')
                assert resolved == item['version']
                components.append({'name': name, 'version': resolved})
            # 必须另有原configure/cache、同一prefix已保全包status/版本头证据，不能只凭源码清单猜实物。
            assert entry.get('cppDependencyEvidence')
            dependency['components'] = components
            dependency['versionBasis'] = {'actualBuildSha': source, 'artifactSha256': row['artifactSha256'], 'builtinBaseline': lock['builtin-baseline'], 'vcpkgManifestSha256': p.sha(source_manifest), 'registryBaselineSha256': p.sha(registry_raw), 'cmakeTargetSha256': p.sha(cmake_raw), 'actualBuildEvidence': entry['cppDependencyEvidence']}
            dependency['systemLibraryLicenses'] = '系统libc/libstdc++/WindowsAPI/UCRT/VC运行库未随包复制，遵守目标系统各自许可'
            if tool == 'watchfile' and platform == 'win-x64':
                bundled = entry.get('bundledRuntime', [])
                imports = {x['library'].lower() for x in dependency['imports']}
                if len(bundled) != 1 or {x['file'] for x in bundled} != {'libcrypto-3-x64.dll'} or 'libcrypto-3-x64.dll' not in imports:
                    raise ValueError('Watchfile必须逐件绑定实际导入的OpenSSL Crypto DLL')
                row['extraFiles'] = {}
                dependency['bundledRuntime'] = []
                for item in bundled:
                    dll = Path(item['path'])
                    if p.sha(dll.read_bytes()) != item['sha256']:
                        raise ValueError('Watchfile附带DLL原件hash变化')
                    inspected = deps.pe(dll)
                    row['extraFiles'][item['file']] = str(dll)
                    dependency['bundledRuntime'].append(dict(file=item['file'],sha256=item['sha256'],version=item['version'],
                        source=item['source'],imports=inspected['imports'],
                        caveat='本次实际构建依赖闭包的DLL；系统VC/UCRT依赖不随包复制'))
        else:
            text = subprocess.check_output(['go', 'version', '-m', str(path)], encoding='utf-8')
            (private / (tool + '-' + platform + '-go-buildinfo.txt')).write_text(text, encoding='utf-8')
            version = re.search(r': (go[0-9.]+)', text)[1]
            settings = dict(re.findall(r'^\s*build\s+(\S+?)=(.*)$', text, re.M))
            modules = [dict(module=m, version=v, sum=s) for m, v, s in re.findall(r'^\s*dep\s+(\S+)\s+(\S+)\s+(\S+)', text, re.M)]
            source_sums = git('show', source + ':xutils-go/go.sum')
            assert all(m['module'] + ' ' + m['version'] + ' ' + m['sum'] in source_sums.splitlines() for m in modules)
            assert settings.get('GOARCH') == 'amd64' and settings.get('GOOS') == ('windows' if platform == 'win-x64' else 'linux')
            if 'vcs.revision' in settings:assert settings['vcs.revision'] == source
            dependency.update(stack='go', toolchain=version, buildSettings=settings, modules=modules)
            old_go = next((x for x in sources if x['component'] == 'go' and x['version'] == version), None)
            if old_go is None:
                url = 'https://raw.githubusercontent.com/golang/go/' + version + '/LICENSE'
                with urllib.request.urlopen(url, timeout=60) as response:license_data = response.read()
                name = 'licenses/go-' + version + '.txt'
                (a.output / name).write_bytes(license_data)
                old_go = dict(component='go', version=version, file=name, sha256=p.sha(license_data), source=url, basis='实际新实物go version -m工具链；官方对应tag许可原文，TLS下载保全hash')
                sources.append(old_go)
            row['thirdParty'].append(copy.deepcopy(old_go))
            for item in modules:
                match = next(x for x in sources if x['component'] == item['module'] and x['version'] == item['version'])
                row['thirdParty'].append(copy.deepcopy(match))
        row['dependencies'] = dependency
        row['embeddedBuildPaths'] = {'count': len(re.findall(rb'(?:[A-Za-z]:[\\/](?:Projects|Users|Program Files)[ -~]{1,240}|/home/[ -~]{1,240})', data)), 'classification': '原二进制编译器PDB/工程/依赖源码诊断路径，保留原字节，不声称零路径'}
        for item in row['thirdParty']:
            assert p.sha((a.output / item['file']).read_bytes()) == item['sha256']
        inputs['artifacts'][inputs['artifacts'].index(original)] = row
        changed.append({'tool': tool, 'platform': platform, 'oldVersion': original['version'], 'newVersion': row['version'], 'artifactSha256': row['artifactSha256']})
    assert len({(x['tool'], x['platform']) for x in changed}) == len(changed)
    inputs['sources'] = sources
    (a.output / 'inputs-with-history.json').write_bytes(p.encoded(inputs))
    (a.output / 'delta-preparation.json').write_bytes(p.encoded({'snapshot': manifest['snapshot'], 'implementationSha': git('rev-parse', 'HEAD'), 'generatorSha256': p.sha(Path(__file__).read_bytes()), 'newArtifacts': changed, 'unchangedCurrent': len(inputs['artifacts']) - len(changed), 'manifestSha256': p.sha(a.manifest.read_bytes()), 'originalInputsSha256': p.sha((a.base_materials / 'inputs-with-history.json').read_bytes())}))
    print(json.dumps({'newArtifacts': len(changed), 'unchangedCurrent': len(inputs['artifacts']) - len(changed), 'licenseSources': len(sources)}))


if __name__ == '__main__':
    main()
