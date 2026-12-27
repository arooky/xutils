"""按构建提交准备离线差量材料。新增 C++ 和 .NET 工具提供 thirdParty，.NET 另提供 dependencies。"""
import argparse
import copy
import importlib.util
import json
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


def project_path(tool, paths):
    """以实物对应的构建提交判定技术栈，拒绝不存在或跨栈重名的工具。"""
    candidates = [path for path in paths if path in (
        f'xutils-cpp/apps/{tool}/CMakeLists.txt', f'xutils-go/cmd/{tool}/main.go')
        or (path.startswith('xutils-dotnet/src/') and path.lower().endswith('/' + tool + '.csproj'))]
    if len(candidates) != 1:
        raise ValueError(f'{tool} 的实际构建项目不唯一')
    return candidates[0]


def dotnet_binding(data, original, platform, project_raw, props_raw):
    """新实物与实际构建项目绑定；仅复用同平台、同runtime/commit和同包版本许可。"""
    markers = set(re.findall(rb'(10\.\d+\.\d+)\+([0-9a-f]{40})', data))
    if len(markers) != 1:
        raise ValueError('新NativeAOT runtime标记缺失或有歧义')
    version, commit = (x.decode() for x in next(iter(markers)))
    old = original.get('dependencies', {})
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
    licenses = copy.deepcopy(original.get('thirdParty', []))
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


def cpp_licenses(original, entry, manifest, output):
    """按产品和平台绑定 vcpkg 原文。允许明确提供的换行差异，实际字节分别保全。"""
    licenses = copy.deepcopy(original.get('thirdParty', []))
    platform = entry['platform']
    scoped = 'cppLicenseSources' in entry
    supplied = entry.get('cppLicenseSources', manifest.get('licenseSources', []))
    if scoped and (len(supplied) != len(licenses) or any(x.get('platform') != platform for x in supplied)):
        raise ValueError('C++ 依赖许可数量或平台不符')
    for item in licenses:
        matches = [x for x in supplied if x['component'] == item['component'] and x['version'] == item['version']]
        if len(matches) != 1:
            raise ValueError('C++ 依赖必须绑定本次同版本唯一许可原文')
        raw = Path(matches[0]['path']).read_bytes()
        if p.sha(raw) != matches[0]['sha256']:
            raise ValueError('C++ 许可原件 hash 变化')
        name = p.safe_name(item['file'])
        if not re.fullmatch(r'licenses/[a-zA-Z0-9._-]+\.txt', name):
            raise ValueError('无效的 C++ 许可路径')
        if p.sha(raw) == item['sha256']:
            item['basis'] = '本次同版本依赖许可与原文 SHA-256 一致，实际平台链接及版本依据见 versionBasis'
        else:
            old = (output / name).read_bytes()
            if (not scoped or p.sha(old) != item['sha256']
                    or raw.replace(b'\r\n', b'\n') != old.replace(b'\r\n', b'\n')):
                raise ValueError('同版本 C++ 许可内容冲突')
            name = p.safe_name('licenses/' + Path(name).stem + '-' + platform + '.txt')
            item.update(file=name, sha256=p.sha(raw), platform=platform,
                        basis='原平台 vcpkg 许可与同版原文仅 CRLF/LF 不同，按实际字节保留各自指纹')
        target = output / name
        if not target.exists():
            target.write_bytes(raw)
        elif target.read_bytes() != raw:
            raise ValueError('同一平台 C++ 许可内容冲突')
    return licenses


def cpp_runtime(row, dependency, entry):
    """从真实 x64 PE 导入确定随包库。相同版本的 DLL 也须绑定本工具原始字节。"""
    tool = row['tool']
    allowed = p.CPP_DLL.get(tool, {})
    imports = {x['library'].lower() for x in dependency['imports']}
    if tool in ('watchfile', 'encx') and not set(allowed) <= imports:
        raise ValueError('本轮 Windows 构建缺少预期的第三方 DLL 导入')
    payload = {}
    records = []
    for item in entry.get('bundledRuntime', []):
        name = item['file']
        if name not in allowed or name not in imports or name in payload:
            raise ValueError('无关、重复或未导入的 DLL 材料')
        dll = Path(item['path'])
        data = dll.read_bytes()
        if p.sha(data) != item['sha256']:
            raise ValueError('随包 DLL 原件 hash 变化')
        inspected = deps.pe(dll)
        payload[name] = data
        row.setdefault('extraFiles', {})[name] = str(dll)
        records.append(dict(file=name, sha256=item['sha256'], version=item['version'],
                            source=item['source'], imports=inspected['imports'],
                            caveat='原生构建导入的第三方 DLL，系统 VC/UCRT 由目标机提供'))
    if records:
        dependency['bundledRuntime'] = records
    p.runtime_bindings(tool, dependency, row['thirdParty'], payload)


def encx_relink(row, entry, output, repo):
    """保全动态版实际对象和导入库。应用源码按 build SHA 重新归档。"""
    relink = output / 'relink'
    relink.mkdir()
    required = p.DYNAMIC_RELINK - {'relink/project-source.tar.gz', 'relink/relink.py'}
    provided = entry.get('relink', {})
    if required != provided.keys():
        raise ValueError('Encx 动态重链材料不全或含无关文件')
    for key, item in provided.items():
        data = Path(item['path']).read_bytes()
        if p.sha(data) != item['sha256']:
            raise ValueError('Encx 重链材料原件 hash 变化')
        (output / key).write_bytes(data)
    archive = subprocess.check_output(['git', '-C', str(repo), '-c', 'core.autocrlf=false', 'archive',
                                       '--format=tar.gz', row['sourceCommit'], 'xutils-cpp'])
    (relink / 'project-source.tar.gz').write_bytes(archive)
    shutil.copyfile(Path(__file__).with_name('encx-relink.py'), relink / 'relink.py')
    row['extraFiles'].update({key: str(output / key) for key in sorted(p.DYNAMIC_RELINK)})


def go_identity(text, entry, toolchain, modules, settings):
    """以保全的原平台构建信息校验工具链、源提交、模块和许可身份。"""
    proof = entry.get('goBuild')
    if proof is None:
        return
    path = re.search(r'^\s*path\s+(\S+)$', text, re.M)
    if (not path or path[1] != proof['path'] or not path[1].endswith('/cmd/' + entry['tool'])
            or toolchain != proof['toolchain'] or modules != proof['modules']
            or settings.get('vcs.revision') != entry['sourceCommit']
            or settings.get('vcs.modified') != 'false' or settings.get('CGO_ENABLED') != proof['cgo']):
        raise ValueError('Go 实物与原始构建身份不符')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--repo', type=Path, required=True)
    parser.add_argument('--manifest', type=Path, required=True)
    parser.add_argument('--base-materials', type=Path, required=True)
    parser.add_argument('--vcpkg', type=Path, help='仅 C++ 实物需要的 vcpkg 仓库')
    parser.add_argument('--output', type=Path, required=True)
    a = parser.parse_args()
    def read(path):
        return p.loads(Path(path).read_bytes().decode('utf-8-sig'))
    def git(*args):
        return subprocess.check_output(['git', '-C', str(a.repo), *args], encoding='utf-8').strip()
    manifest = read(a.manifest)
    inputs = read(a.base_materials / 'inputs-with-history.json')
    current = {(x['tool'], x['platform']): x for x in inputs['artifacts']}
    if len(current) != len(inputs['artifacts']):
        raise ValueError('原实物的工具与平台重复')
    pairs = [(x['tool'], x['platform']) for x in manifest['artifacts']]
    combined = current.keys() | set(pairs)
    if len(set(pairs)) != len(pairs) or combined != {(tool, rid) for tool, _ in combined for rid in p.PLATFORMS}:
        raise ValueError('工具与平台重复或缺少平台实物')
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
        if (tag != f"{tool}-v{entry['version']}" or git('cat-file', '-t', tag) != 'tag'
                or git('rev-parse', tag + '^{}') != entry['tagCommit']):
            raise ValueError(f'{tool} 标签与提交或版本不符')
        original = current.get((tool, platform))
        if original and tuple(map(int, original['version'].split('.'))) >= tuple(map(int, entry['version'].split('.'))):
            raise ValueError(f'{tool} 差量必须严格升级版本')
        project = project_path(tool, git('ls-tree', '-r', '--name-only', source, '--',
            'xutils-dotnet/src', 'xutils-cpp/apps/' + tool, 'xutils-go/cmd/' + tool).splitlines())
        path = Path(entry['path'])
        data = path.read_bytes()
        if p.sha(data) != entry['sha256']:
            raise ValueError(f'{tool} 实物 hash 变化')
        paths = entry['productionPaths']
        for left, right in [(source, accepted), (accepted, entry['tagCommit'])]:
            if not paths or git('diff', '--name-only', left, right, '--', *paths):
                raise ValueError(f'{tool} 生产路径缺失或源码不一致')
        fingerprints = []
        for evidence in entry['evidence']:
            raw = Path(evidence['path']).read_bytes()
            if p.sha(raw) != evidence['sha256']:
                raise ValueError(f'{tool} 验收原件 hash 变化')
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
            deps.check_ubuntu_2404(tool, dependency['symbolVersions'])
            def highest(prefix):
                values = [x[len(prefix) + 1:] for x in dependency['symbolVersions'] if x.startswith(prefix + '_')]
                return max(values, key=lambda x: tuple(map(int, x.split('.')))) if values else None
            dependency['symbolRequirements'] = {x: highest(x) for x in ['GLIBC', 'GLIBCXX', 'CXXABI']}
            dependency['systemRequirements'] = ['x64 Linux加载器和所列NEEDED/符号版本；ABI仅必要下限，不是旧发行版验收']
        binding_input = original or entry
        if project.endswith('.csproj'):
            project_raw = subprocess.check_output(['git', '-C', str(a.repo), 'show', source + ':' + project])
            props_raw = subprocess.check_output(['git', '-C', str(a.repo), 'show', source + ':xutils-dotnet/Directory.Build.props'])
            binding, row['thirdParty'] = dotnet_binding(data, binding_input, platform, project_raw, props_raw)
            dependency.update(binding)
        elif project.endswith('CMakeLists.txt'):
            if a.vcpkg is None:
                parser.error('C++ 实物需要 --vcpkg 核对依赖基线')
            dependency['stack'] = 'cpp'
            source_manifest = subprocess.check_output(['git', '-C', str(a.repo), 'show', source + ':xutils-cpp/vcpkg.json'])
            lock = p.loads(source_manifest)
            registry_raw = subprocess.check_output(['git', '-C', str(a.vcpkg), 'show', lock['builtin-baseline'] + ':versions/baseline.json'])
            registry = p.loads(registry_raw)['default']
            cmake_raw = subprocess.check_output(['git', '-C', str(a.repo), 'show', source + ':' + project])
            cmake = cmake_raw.decode('utf-8-sig')
            assert 'CLI11::CLI11' in cmake and 'nlohmann_json::nlohmann_json' in cmake
            if tool in ('watchfile', 'hashx'):assert 'OpenSSL::Crypto' in cmake
            if tool == 'hashx':assert 'BLAKE3::blake3' in cmake and 'unofficial::sqlite3::sqlite3' in cmake
            if tool == 'encx':assert 'Iconv::Iconv' in cmake
            row['thirdParty'] = cpp_licenses(binding_input, entry, manifest, a.output)
            if not {'cli11', 'nlohmann-json'} <= {item['component'] for item in row['thirdParty']}:
                raise ValueError('缺少构建目标的 C++ 依赖许可')
            for item in row['thirdParty']:
                if 'platform' in item and item not in sources:
                    sources.append(copy.deepcopy(item))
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
            if platform == 'win-x64':
                cpp_runtime(row, dependency, entry)
                if tool == 'encx':
                    encx_relink(row, entry, a.output, a.repo)
            elif tool == 'encx':
                dependency['iconv'] = '本次使用系统 glibc 内建 iconv，不随包复制'
        else:
            text = subprocess.check_output(['go', 'version', '-m', str(path)], encoding='utf-8')
            (private / (tool + '-' + platform + '-go-buildinfo.txt')).write_text(text, encoding='utf-8')
            version = re.search(r': (go[0-9.]+)', text)[1]
            settings = dict(re.findall(r'^\s*build\s+(\S+?)=(.*)$', text, re.M))
            modules = [dict(module=m, version=v, sum=s) for m, v, s in re.findall(r'^\s*dep\s+(\S+)\s+(\S+)\s+(\S+)', text, re.M)]
            go_identity(text, entry, version, modules, settings)
            source_sums = git('show', source + ':xutils-go/go.sum')
            assert all(m['module'] + ' ' + m['version'] + ' ' + m['sum'] in source_sums.splitlines() for m in modules)
            assert settings.get('GOARCH') == 'amd64' and settings.get('GOOS') == ('windows' if platform == 'win-x64' else 'linux')
            if 'vcs.revision' in settings:assert settings['vcs.revision'] == source
            dependency.update(stack='go', toolchain=version, buildSettings=settings, modules=modules)
            old_go = next((x for x in sources if x['component'] == 'go' and x['version'] == version), None)
            if old_go is None and 'goBuild' in entry:
                raise ValueError('缺少原构建 Go 工具链的保全许可')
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
            if p.sha((a.output / p.safe_name(item['file'])).read_bytes()) != item['sha256']:
                raise ValueError(f'{tool} 许可原件 hash 变化')
        current[tool, platform] = row
        changed.append({'tool': tool, 'platform': platform, 'oldVersion': original['version'] if original else None, 'newVersion': row['version'], 'artifactSha256': row['artifactSha256']})
    inputs['artifacts'] = list(current.values())
    inputs['sources'] = sources
    (a.output / 'inputs-with-history.json').write_bytes(p.encoded(inputs))
    (a.output / 'delta-preparation.json').write_bytes(p.encoded({'snapshot': manifest['snapshot'], 'implementationSha': git('rev-parse', 'HEAD'), 'generatorSha256': p.sha(Path(__file__).read_bytes()), 'newArtifacts': changed, 'unchangedCurrent': len(inputs['artifacts']) - len(changed), 'manifestSha256': p.sha(a.manifest.read_bytes()), 'originalInputsSha256': p.sha((a.base_materials / 'inputs-with-history.json').read_bytes())}))
    print(json.dumps({'newArtifacts': len(changed), 'unchangedCurrent': len(inputs['artifacts']) - len(changed), 'licenseSources': len(sources)}))


if __name__ == '__main__':
    main()
