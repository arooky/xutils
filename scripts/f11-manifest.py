"""F11：将已保全的具体原始证据整理为可逐字段回读的统一清单，不改写历史。"""
from datetime import datetime, timezone
import importlib.util
import json
from pathlib import Path
import re
import subprocess
import sys

sys.dont_write_bytecode = True
spec = importlib.util.spec_from_file_location('delivery', Path(__file__).with_name('delivery-evidence.py'))
d = importlib.util.module_from_spec(spec)
spec.loader.exec_module(d)


def main():
    repo = Path(sys.argv[1]).resolve()
    run = Path(sys.argv[2]).resolve()
    history = run.parent / '20261128-f09' / 'implementation'
    index = json.loads((history / 'artifact-index.json').read_text(encoding='utf-8-sig'))
    original = json.loads((history / 'archives.windows.json').read_text(encoding='utf-8-sig'))
    def doc(relative):
        p = run.parent / relative
        return {'path': str(p), 'sha256': d.digest(p)}
    def proof(relative, build, artifact='', hash='/sha256', path='/path', **more):
        return dict(kind='original-json', document=doc(relative), buildPointer=build,
                    artifactPointer=artifact, hashPointer=hash, pathPointer=path, **more)
    artifacts = []
    for tool in index['tools']:
        name = tool['tool']
        for platform in ('windows', 'linux'):
            old = next((a for a in original if a['tool'] == name and a['platform'] == platform), None)
            entry = dict(tool=name, platform=platform, version=tool['version'], tag=tool['tag'],
                         tagCommit=tool['tagCommit'], origin='保留历史实物；F11补回读原始来源',
                         sourceVersionFile=tool['effectiveSource'])
            if old:
                entry.update(path=str(d.local_path(old['path'])), sha256=old['sha256'], sourceCommit=old.get('sourceCommit'))
            if name in ('emptyx', 'exitx'):
                suffix = '-baseline' if name == 'exitx' else ''
                relative = '20261128-f11/rebuild/' + platform + '-' + name + suffix + '/build-manifest.json'
                build = json.loads(d.local_path(doc(relative)['path']).read_text(encoding='utf-8-sig'))
                entry.update(path=str(d.local_path(build['path'])), sha256=build['sha256'], sourceCommit=build['actualBuildSha'],
                             origin=build['origin'], builtAt=build['builtAt'], toolchain=build['toolchain'],
                             releaseParameters=build['records'][-1]['command'], buildEvidence=build['records'],
                             binding=proof(relative, '/actualBuildSha'))
                entry['binding']['kind'] = 'new-rebuild'
                if name == 'exitx':
                    entry['equivalence'] = dict(kind='go-transitive-inputs-v1', tagCommit=entry['tagCommit'],
                                               actualBuildSha=entry['sourceCommit'], inputs=d.go_inputs(repo, entry['sourceCommit'], name))
            elif name in ('dnsx', 'logx', 'portcheck', 'recentx', 'sizex', 'urlx'):
                raw = subprocess.check_output(['go', 'version', '-m', entry['path']]).decode()
                entry['sourceCommit'] = re.search(r'vcs.revision=([0-9a-f]{40})', raw)[1]
                entry['binding'] = dict(kind='go-embedded')
                entry['toolchain'] = raw.splitlines()[0].split(': ', 1)[-1]
                entry['releaseParameters'] = dict(re.findall(r'^\s*build\s+(\S+?)=(.*)$', raw, re.M))
                entry['historicalEvidence'] = [doc(str(d.local_path(p).relative_to(run.parent))) for p in old.get('evidencePaths', []) if d.local_path(p).is_file()]
                entry['embeddedMetadata'] = raw
                if name == 'portcheck':
                    entry['equivalence'] = dict(kind='go-transitive-inputs-v1', tagCommit=entry['tagCommit'],
                                               actualBuildSha=entry['sourceCommit'], inputs=d.go_inputs(repo, entry['sourceCommit'], name))
            elif name == 'whichx':
                relative = '20261123-whichx-query/help-review-evidence.json'
                entry['sourceCommit'] = 'a29347d8a3b04462b5857f3edd4bcdc5e24403bf'
                entry['binding'] = proof(relative, '/acceptedSha', '/platforms/' + ('win-x64' if platform == 'windows' else 'linux-x64'), path='/artifact')
                entry['toolchain'] = '原始platforms记录SDK 10.0.404/runtime 10.0.15'
                entry['releaseParameters'] = 'dotnet publish -c Release -r ' + ('win-x64' if platform == 'windows' else 'linux-x64')
                entry['buildEvidence'] = [doc('20261123-whichx-query/handoff-manifest.json'), doc('20261123-whichx-query/' + ('linux-help-review.sh' if platform == 'linux' else 'windows-query-help-review.json'))]
            elif name == 'linex':
                relative = '20261125-linex-close/closure.json'
                entry['sourceCommit'] = 'd5a7c8112333768302876f138d3e3dbb5716eab3'
                entry['binding'] = proof(relative, '/acceptedSha', '/artifacts/' + platform)
                publish = '20261125-linex-close/' + ('windows-final2-publish-01.json' if platform == 'windows' else 'linux-final-publish-03.json')
                entry['buildEvidence'] = [doc(publish), doc('20261125-linex-close/final-acceptance.json')]
                p = json.loads(d.local_path(doc(publish)['path']).read_text(encoding='utf-8-sig'))
                entry['releaseParameters'] = p['command']
                entry['toolchain'] = p['command'][0]
            elif name == 'gitrecent':
                relative = '20261124-gitrecent-terminal-ux/acceptance-20261125-qoder-ac031cb3/final-summary.json'
                entry['binding'] = proof(relative, '/' + platform + '/sha', '/' + platform + '/startup', path='/executable')
                entry['releaseParameters'] = 'dotnet publish -c Release -r ' + ('win-x64' if platform == 'windows' else 'linux-x64')
                entry['toolchain'] = '原始docs-final-acceptance平台dotnet-info.log'
                if platform == 'windows':
                    prefix='20261124-gitrecent-terminal-ux/acceptance-20261125-qoder-ac031cb3/docs-final-acceptance/windows/'
                else:
                    prefix='20261124-gitrecent-terminal-ux/acceptance-20261125-qoder-ac031cb3/preservation/linux-docs-final-private/files/evidence/docs-final-acceptance/linux/'
                entry['buildEvidence'] = [doc(prefix + n) for n in ('build-commands.json','publish.log','dotnet-info.log')]
            elif name == 'newerx':
                prefix = '20261124-newerx-terminal-ux/acceptance-20261125/'
                entry['binding'] = proof(prefix + platform + '-artifact-observation.json', '/actualBuildSha',
                                         buildDocument=doc(prefix + 'source-binding.json'), sourceChain=dict(
                                             sourceOutput=doc(prefix + platform + '-delivery-source.txt'),
                                             buildScript=doc(prefix + ('windows.ps1' if platform == 'windows' else 'linux.sh'))))
                entry['releaseParameters'] = '原始windows.ps1/linux.sh中的Native AOT Release发布命令'
                entry['toolchain'] = '原始平台发布日志及私有.NET SDK记录'
                entry['buildEvidence'] = [doc(prefix + n) for n in (('windows.ps1','windows-delivery-source.txt','windows-delivery-publish.log') if platform == 'windows' else ('linux.sh','linux-delivery-source.txt','linux-delivery-publish.log'))]
            elif name == 'ownx':
                relative = '20261120-ownx-v010-c83e21/' + platform + '-artifacts.json'
                entry['sourceCommit'] = 'fa73c1fece2f4c68ed4377501c1b232d07a22a1e'
                entry['equivalence'] = dict(kind='cpp-entire-tree-v1', tagCommit=entry['tagCommit'],
                                           actualBuildSha=entry['sourceCommit'], inputs={'xutils-cpp': d.git(repo, 'rev-parse', entry['sourceCommit'] + ':xutils-cpp').decode().strip()})
                data = json.loads(d.local_path(doc(relative)['path']).read_text(encoding='utf-8-sig'))
                if platform == 'windows':
                    entry['binding'] = proof(relative, '/sha', '/artifacts/0')
                else:
                    key = next(k for k, v in data['artifacts'].items() if v['sha256'] == entry['sha256'])
                    pointer = '/artifacts/' + key.replace('~','~0').replace('/','~1')
                    entry['binding'] = proof(relative, '/sha', pointer, artifactPathKey=key)
                entry['releaseParameters'] = '原始构建门禁使用CMake Release配置'
                entry['toolchain'] = '原始windows/linux-build元数据及handoff-evidence.json'
                prefix='20261120-ownx-v010-c83e21/'
                entry['buildEvidence'] = [doc(prefix + 'handoff-evidence.json')]
                entry['buildEvidence'] += [doc(str(p.relative_to(run.parent))) for p in (run.parent/'20261120-ownx-v010-c83e21').glob(platform + '-build-*.json')]
            elif name == 'pidofx':
                relative='20261123-pidofx-r5/' + ('windows-provenance-final' if platform == 'windows' else 'linux-provenance') + '/provenance.json'
                entry['binding'] = proof(relative, '/sha', '/artifact')
                entry['releaseParameters'] = 'CMake -DCMAKE_BUILD_TYPE=Release; cmake --build build'
                entry['toolchain'] = '原始provenance.json内编译器路径、版本、vcpkg与cache hash'
                entry['buildEvidence'] = [doc('20261123-pidofx-r5/acceptance-summary.json'), doc('20261123-pidofx-r5/' + platform + ('-final/' if platform == 'windows' else '-patch-final/') + platform + '-release-build.json')]
            elif name == 'watchfile':
                relative = '20261121-watchfile-e1a8eb23/contract-' + platform + '-native-json-rename.json'
                entry['sourceCommit'] = 'c1f8ce1f027ddfdb8cfd5c2e274c51624fd600f3'
                entry['binding'] = proof(relative, '/sha', hash='/artifactSha256', path='/executable')
                entry['releaseParameters'] = '原始CMake Release全量构建，见closure与构建元数据'
                entry['toolchain'] = '原始CMakeCache/编译器依赖/vcpkg保全记录'
                entry['buildEvidence'] = [doc('20261121-watchfile-e1a8eb23/closure.json')]
            else:
                entry['binding'] = dict(kind='legacy-f09', documents=[doc(str(d.local_path(p).relative_to(run.parent))) for p in old['evidencePaths']])
                entry['origin'] = 'F09已证实绑定，原记录原实物保留并复验'
                entry['releaseParameters'] = 'F09原始结构化构建证据中的参数'
                entry['toolchain'] = 'F09原始结构化构建证据中的工具链'
            artifacts.append(entry)
    manifest = dict(schemaVersion=1, capturedAt=datetime.now(timezone.utc).isoformat(),
                    sourceBaseline='5bbb9bb0afb3e7b593de26202dd2620b94ac3eb1',
                    historicalGapSnapshot=doc('20261128-f09/implementation/artifact-index.json'), artifacts=artifacts,
                    limitations=['来源证明是本机保留证据及实物回读，不等于可复现构建或远端Release',
                                 'Emptyx/Exitx明确新补建；其余28工具保留原件', '本机安装仅只读审计'])
    (run / 'artifact-manifest.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding='utf-8')
    print('已整理60份实物清单；须运行delivery-evidence.py复核，生成不表示通过')


if __name__ == '__main__':
    main()
