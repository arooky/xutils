"""冻结5daddce7七产品双平台有限证据；派生摘要与安全原字节分别标注。"""
import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys
import zipfile

SNAPSHOT = '5daddce7db3d64a4a856c6e28dabf3e55e9a76ec'
# sourceDir、testDir、contractDir均是原RUNS中的相对索引，不能改用最新版本。
PRODUCTS = {
    'urlx': ('0.9.3', 'urlx-reviewed', 'urlx-reviewed'),
    'emptyx': ('0.4.3', 'emptyx-reviewed', 'emptyx-reviewed'),
    'exitx': ('0.4.2', 'exitx-accepted', 'exitx-reviewed'),
    'recentx': ('0.5.2', 'recentx-accepted', 'recentx-reviewed'),
    'logx': ('0.11.2', 'logx-accepted', 'logx-reviewed'),
    'pidofx': ('0.6.3', 'windows-accepted', 'linux-accepted'),
    'ownx': ('0.10.1', 'windows-parent-impact', 'linux-parent-impact'),
}


def sha(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def write(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--repo', required=True)
    parser.add_argument('--run', required=True)
    args = parser.parse_args()
    repo, run = Path(args.repo).resolve(), Path(args.run).resolve()
    run.mkdir(parents=True, exist_ok=True)
    def git(*a):
        return subprocess.check_output(['git', '-C', str(repo), *a], encoding='utf-8').strip()
    common = Path(git('rev-parse', '--path-format=absolute', '--git-common-dir'))
    runs = common / 'xutils-workflow/runs'
    assert run.is_relative_to(runs)
    origins = {}
    def origin(path, commit):
        path = Path(path)
        relative = path.relative_to(runs).as_posix()
        value = {'source': relative, 'sha256': sha(path), 'sourceCommit': commit}
        origins[relative] = value
        return value
    def load(path):
        return json.loads(Path(path).read_text(encoding='utf-8-sig'))
    original_status = runs / '20261129-parent-output/final-status.json'
    frozen = load(original_status)
    assert frozen['master'] == SNAPSHOT and frozen['allF01F15Complete'] is False
    tags = {x['tag']: x['target'] for x in frozen['tags']}
    rows, selections = [], []
    def select(path, name, commit, platform, description):
        selections.append({'source': Path(path).relative_to(runs).as_posix(), 'name': name, 'sourceCommit': commit, 'platform': platform, 'finding': 'F15', 'description': description})
    for tool, (version, win_dir, linux_dir) in PRODUCTS.items():
        cpp = tool in ['pidofx', 'ownx']
        home = runs / ('20261129-cpp-output/' + tool if cpp else '20261129-go-output')
        closure_path = home / ('closure.json' if cpp else tool + '-closure.json')
        closure = load(closure_path)
        accepted = closure['acceptedSha']
        merge = closure['mergeSha']
        tag = tool + '-v' + version
        assert git('cat-file', '-t', tag) == 'tag' and git('rev-parse', tag + '^{}') == tags[tag] == merge
        assert subprocess.run(['git', '-C', str(repo), 'merge-base', '--is-ancestor', merge, SNAPSHOT]).returncode == 0
        assert accepted in git('show', '-s', '--format=%P', merge).split()
        original_closure = origin(closure_path, accepted)
        select(closure_path, 'F15/' + tool + '/原始收尾.json', accepted, 'platform-independent', '原始收尾记录原字节；只说明冻结版本本地合入与清理，不代表全部门禁')
        parent_path = home / ('parent-review.json' if cpp else tool + '-parent-review.json')
        parent = load(parent_path)
        assert parent['passed']
        parent_source = origin(parent_path, accepted)
        if cpp:
            handoff_path = home / 'worker-validating.json'
        else:
            handoff_path = home / (tool + '-handoff.json')
        handoff = load(handoff_path)
        for platform, folder in [('win-x64', win_dir), ('linux-x64', linux_dir)]:
            evidence = home / folder if cpp else home / ('win' if platform == 'win-x64' else 'linux') / folder
            sources = [original_closure, parent_source]
            commands, smoke, pipe, skip = [], {}, [], {}
            early_pipe = []
            supplemental = None
            if cpp:
                ctest_path = evidence / 'ctest.json'
                ctest = load(ctest_path)
                tested = ctest['sha']
                sources.extend([origin(handoff_path, handoff['acceptedSha']), origin(ctest_path, tested), origin(evidence / 'ctest.stdout.log', tested)])
                ctest_text = (evidence / 'ctest.stdout.log').read_text(encoding='utf-8-sig')
                count = re.search(r'100% tests passed[^\n]*out of (\d+)', ctest_text)
                assert count and ctest['exitCode'] == 0
                ctest_count = int(count[1])
                contract_name = ('windows-accepted-contract-2' if platform == 'win-x64' else 'linux-accepted-contract-3') if tool == 'pidofx' else ('windows-parent-contract' if platform == 'win-x64' else 'linux-parent-contract')
                contract = home / contract_name
                contract_path = contract / 'output-contract.json'
                contract_meta = load(contract_path)
                assert contract_meta['exitCode'] == 0 and contract_meta['sha'] == tested
                output_path = contract / 'os-output/summary.json'
                output = load(output_path)
                pipe = [{k: row.get(k) for k in ['name', 'exitCode', 'expected', 'passed']} for row in output['rows']]
                assert pipe and all(x['passed'] for x in pipe)
                artifact = next(x for x in handoff['artifacts'] if x['platform'] == platform)
                artifact_path = Path(artifact['path'])
                artifact_hash = artifact['sha256']
                assert output['sha256'] == artifact_hash == sha(artifact_path)
                smoke_path = contract / 'smoke-report.json'
                smoke = load(smoke_path)['summary']
                sources += [origin(contract_path, tested), origin(output_path, tested), origin(smoke_path, tested)]
                commands = [{'name': '完整CTest', 'sha': tested, 'exitCode': ctest['exitCode'], 'passedTests': ctest_count}, {'name': '真实OS输出矩阵', 'sha': tested, 'exitCode': contract_meta['exitCode']}]
                version_path = contract / 'os-output/healthy-version.stdout'
                skip = {'productUnitTests': {'passed': 51 if tool == 'pidofx' else 99, 'failed': 0, 'skipped': 1}, 'basis': '原worker-validating结果声明；既有全局权限失败占位skip，不冒称实际OS权限通过', 'ctestPassedEntries': ctest_count, 'ctestFailedEntries': 0}
                red = home / 'windows-os-red/summary.json'
                red_sources = [origin(red, load(red)['sha'])] if red.exists() else []
                red_disclosure = {**{k: load(red).get(k) for k in ['passed', 'failed']}, 'originalPlatform': 'win-x64', 'scope': 'Windows红例，不冒称Linux红例'} if red.exists() else {'status': '未选入本平台独立原始红例'}
                build_path = evidence / 'build.json'
                build = load(build_path)
                assert build['exitCode'] == 0
                sources.append(origin(build_path, build['sha']))
                build_sha = build['sha']
                production = ['xutils-cpp/apps/' + tool, 'xutils-cpp/libs', 'xutils-cpp/CMakeLists.txt', 'xutils-cpp/vcpkg.json', 'xutils-cpp/vcpkg-configuration.json', 'xutils-cpp/cmake']
            else:
                summary_path = evidence / 'summary.json'
                summary = load(summary_path)
                tested = summary['sha']
                assert summary['tool'] == tool and summary['passed']
                artifact_path = evidence / 'bin' / (tool + '.exe' if platform == 'win-x64' else tool)
                artifact_hash = summary['sha256']
                assert sha(artifact_path) == artifact_hash
                smoke = summary['smoke']
                metadata_path = evidence / 'commands.json'
                metadata = load(metadata_path)
                commands = [{k: x[k] for k in ['name', 'sha', 'exitCode']} for x in metadata]
                assert all(x['exitCode'] == 0 and x['sha'] == tested for x in commands)
                build_sha = next(x['sha'] for x in commands if x['name'] == 'nativeRelease')
                output_path = evidence / 'broken-pipes/summary.json'
                output = load(output_path)
                pipe = [{k: row.get(k) for k in ['name', 'exitCode', 'expected', 'passed', 'signal']} for row in output]
                sources += [origin(handoff_path, handoff['acceptedSha']), origin(summary_path, tested), origin(metadata_path, tested), origin(output_path, tested)]
                if tool == 'emptyx' and platform == 'win-x64':
                    early_pipe = pipe
                    replacement = evidence / 'broken-pipes-empty-fixture/summary.json'
                    newer = load(replacement)
                    assert all(x['sha'] == tested for x in newer)
                    pipe = [{k: row.get(k) for k in ['name', 'exitCode', 'expected', 'passed', 'signal']} for row in newer]
                    supplemental = {'source': origin(replacement, tested), 'method': '原目录提供空项夹具后的7项独立补充报告；早期human返回0/期望1保留为失败，不覆盖原件'}
                    sources.append(supplemental['source'])
                assert pipe and all(x['passed'] for x in pipe)
                version_path = evidence / 'version-first.stdout'
                skip = {'moduleTestFailedExit': 0, 'moduleIndividualSkipCount': None, 'basis': '原go test未启用-v，逐用例skip数不可从成功退出推导为0；原摘要声明有需专属产物另验的有意skip，适用的Urlx/Exitx release-artifact单列命令，其余工具该字段null不冒称额外实跑', 'releaseArtifactCommand': next((x for x in commands if x['name'] == 'release-artifact'), None)}
                red = home / (tool + '-same-toolchain-baseline-red.log')
                red_sources = [origin(red, load(home / 'red-baseline/manifest.json')['baseSha'])]
                red_text = red.read_text(encoding='utf-8-sig')
                red_disclosure = {'failedAssertionTitles': len(re.findall(r'--- FAIL:', red_text)), 'hasFailureMarker': 'FAIL' in red_text, 'originalPlatform': None, 'platformBoundary': '原日志自身未记录平台字段，不将其冒称本行平台红例', 'method': '统计原红例失败标题，非独立测试总数；Go基线注入新增回归断言'}
                assert red_disclosure['hasFailureMarker']
                production = ['xutils-go/cmd/' + tool, 'xutils-go/internal/' + tool, 'xutils-go/internal/cliio', 'xutils-go/go.mod', 'xutils-go/go.sum']
            assert smoke['failed'] == 0 and smoke['skipped'] == 0
            version_data = version_path.read_bytes()
            assert version_data.decode('utf-8-sig').strip() == tool + ' ' + version
            version_source = origin(version_path, tested)
            sources.append(version_source)
            select(version_path, 'F15/' + tool + '/' + platform + '/原始版本.txt', tested, platform, '原始版本stdout原字节；对应本摘要实际实跑SHA，不是当前源码版本')
            equivalent = []
            for left, right in [(build_sha, tested), (tested, accepted), (accepted, merge), (merge, SNAPSHOT)]:
                changed = git('diff', '--name-only', left, right, '--', *production)
                assert not changed, (tool, platform, left, right, changed)
                equivalent.append({'from': left, 'to': right, 'productionPaths': production, 'changed': []})
            parent_probe_path = runs / '20261129-parent-output' / tool / 'summary.json'
            parent_probe = load(parent_probe_path)
            sources.append(origin(parent_probe_path, parent_probe['sha']))
            impact = None
            if not cpp:
                key = ('windowsImpact' if platform == 'win-x64' else 'linuxImpact') if tool == 'emptyx' else ('impactWindows' if platform == 'win-x64' else 'impactLinux')
                if key in handoff:
                    impact_dir = Path(handoff[key])
                    impact_summary = load(impact_dir / 'summary.json')
                    impact_commands = load(impact_dir / 'commands.json')
                    assert impact_summary['smoke']['failed'] == impact_summary['smoke']['skipped'] == 0
                    assert all(x['exitCode'] == 0 for x in impact_commands)
                    impact_sha = impact_summary['acceptedSha']
                    impact = {k: impact_summary[k] for k in ['acceptedSha', 'affectedTools', 'artifactSha256', 'smoke']}
                    impact['commands'] = [{k: x[k] for k in ['name', 'sha', 'exitCode']} for x in impact_commands]
                    impact['sourceCommitBoundary'] = '影响复验保留原SHA，不冒称整个module在最终accepted重新实跑'
                    sources += [origin(impact_dir / 'summary.json', impact_sha), origin(impact_dir / 'commands.json', impact_sha)]
            logx_follow = None
            if tool == 'logx':
                follow_path = runs / '20261129-parent-output/logx/follow-open-stdin.json'
                follow = load(follow_path)
                assert follow['passed']
                logx_follow = {'platform': 'win-x64', 'actualTestedSha': follow['actualTestedSha'], 'artifactSha256': follow['sha256'], 'rows': [{k: x[k] for k in ['exitCode', 'elapsedSeconds', 'stdinStillOpenAtExit', 'businessTimeoutAbsent', 'passed']} for x in follow['rows']]}
                sources.append(origin(follow_path, follow['actualTestedSha']))
            # 只选择明确列出的安全字段；命令argv、机器路径、作者身份不进入公开摘要。
            row = {'recordKind': '显式派生摘要，非原始日志', 'tool': tool, 'version': version, 'platform': platform, 'frozenSnapshot': SNAPSHOT, 'actualBuildSha': build_sha, 'actualTestedSha': tested, 'acceptedSha': accepted, 'mergeSha': merge, 'annotatedTag': tag, 'tagTarget': merge, 'artifactSha256': artifact_hash, 'artifactBytes': artifact_path.stat().st_size, 'commands': commands, 'strictSmoke': smoke, 'impactRevalidation': impact, 'parentLogxFollowOpenStdin': logx_follow, 'trueOutputCases': pipe, 'earlyOutputCases': early_pipe, 'supplementalOutputEvidence': supplemental, 'failSkipDisclosure': skip, 'historicalRedEvidence': red_sources, 'historicalRedResults': red_disclosure, 'redMethod': 'Go基线加回归断言实跑，实际基线取原manifest；C++原实物红例SHA取原summary；不冒称纯原版完整门禁', 'productionEquivalence': equivalent, 'parentWindowsAdditionalCases': {'platform': 'win-x64', 'sha': parent_probe['sha'], 'passed': parent_probe['passed'], 'count': len(parent_probe['cases'])}, 'originalSources': sources, 'derivationMethod': '只读原JSON白名单字段和原日志结果统计；相对索引与SHA256逐文件保留；Git对象核对限定生产输入，原日志SHA不改标', 'omittedBoundaries': ['原绝对路径、argv、执行身份及私有状态省略；原件不改写不改名绕过', '本摘要只保留指定门禁与失败/skip边界，未搬迁所有历史失败尝试或完整原stdout/stderr', '二进制只核hash和大小不入包，哈希不证明签发身份', '本轮不重跑产品；平台字段是原实跑平台，验包本机Windows不推导Linux重跑', '未验macOS或ARM；不刷新分发包和安装；不调查Whichx历史134根因']}
            derived = run / 'derived' / tool / (platform + '.json')
            write(derived, row)
            select(derived, 'F15/' + tool + '/' + platform + '/派生验收摘要.json', tested, platform, '新建派生摘要；含原相对索引/hash、实际build与test SHA、接受/合入/tag、限定生产等同性和fail/skip边界')
            rows.append(row)
    assert len(rows) == 14
    for value in origins.values():
        assert sha(runs / value['source']) == value['sha256'], '原证据发生变化'
    select(original_status, 'F15/原始冻结收尾快照.json', SNAPSHOT, 'platform-independent', '原始5daddce7七版本本地收尾快照原字节；remaining与allF01F15Complete=false保留')
    selection = {'scope': 'F15冻结5daddce7七产品Windows/Linux有限验收证据包；原字节与显式派生摘要分开', 'boundaries': ['不是全部历史迁移；原私有路径/身份日志未入包，派生摘要明确省略边界', '不含二进制、Git库或凭据；hash只证明一致性，不证明身份', '保留原实跑SHA，不把摘要生成或验包称产品重跑', 'Whichx历史Linux134根因保持未知；F10/Runx停止事项不在本包范围'], 'files': selections}
    selection_path = run / 'selection.json'
    write(selection_path, selection)
    write(run / 'provenance.json', {'passed': True, 'implementationSha': git('rev-parse', 'HEAD'), 'frozenSnapshot': SNAPSHOT, 'products': 7, 'platformRecords': 14, 'files': len(selections), 'originalFilesRead': len(origins), 'originalUnchanged': True, 'originals': list(origins.values()), 'rows': rows})
    exporter = repo / 'scripts/export-evidence.py'
    archive = run / 'seven-output-evidence.zip'
    def command(argv, stem, cwd=repo, expected=0):
        result = subprocess.run(argv, cwd=cwd, capture_output=True)
        (run / (stem + '.stdout')).write_bytes(result.stdout)
        (run / (stem + '.stderr')).write_bytes(result.stderr)
        assert result.returncode == expected, (stem, result.returncode)
        return {'name': stem, 'exitCode': result.returncode}
    commands_run = [command([sys.executable, '-B', str(exporter), 'export', '--root', str(runs), '--selection', str(selection_path), '--output', str(archive), '--secret-state', str(common / 'xutils-workflow/state.json')], 'export')]
    # 离源消费者只持包和可信脚本；argv/cwd无原仓库或RUNS路径，环境不提供额外模块。
    consumer = run / 'independent-consumer'
    consumer.mkdir(exist_ok=False)
    shutil.copy2(exporter, consumer / 'export-evidence.py')
    shutil.copy2(archive, consumer / 'evidence.zip')
    commands_run.append(command([sys.executable, '-I', '-B', 'export-evidence.py', 'verify', 'evidence.zip'], 'independent-verify', consumer))
    with zipfile.ZipFile(archive) as src:
        indexed = json.loads(src.read('证据索引.json'))
        assert len(indexed['files']) == len(selections)
        for item in indexed['files']:
            assert src.read(item['name']) == (runs / item['source']).read_bytes()
        payloads = [(n, src.read(n)) for n in src.namelist()]
    target = selections[0]['name']
    for mode in ['tamper', 'missing']:
        negative = consumer / (mode + '.zip')
        with zipfile.ZipFile(negative, 'w', zipfile.ZIP_DEFLATED) as dst:
            for name, data in payloads:
                if name == target:
                    if mode == 'missing':
                        continue
                    data += b'changed\n'
                dst.writestr(name, data)
        commands_run.append(command([sys.executable, '-I', '-B', 'export-evidence.py', 'verify', negative.name], 'negative-' + mode, consumer, 1))
    write(run / 'archive-acceptance.json', {'passed': True, 'implementationSha': git('rev-parse', 'HEAD'), 'frozenSnapshot': SNAPSHOT, 'zipSha256': sha(archive), 'exporterSha256': sha(exporter), 'files': len(selections), 'byteIdentical': True, 'independent': True, 'consumerInputs': ['export-evidence.py', 'evidence.zip'], 'verification': commands_run, 'boundaries': selection['boundaries']})
    print(json.dumps({'passed': True, 'products': 7, 'platformRecords': 14, 'files': len(selections), 'zipSha256': sha(archive), 'negativeTamperExit': 1, 'negativeMissingExit': 1}))


if __name__ == '__main__':
    main()
