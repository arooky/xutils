"""F10路由、只读默认权限、候选来源与包/索引篡改的正负回归。"""
import importlib.util
import copy
import contextlib
import io
import http.client
import json
import os
import re
from pathlib import Path
import shutil
import subprocess
import time
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET
from unittest.mock import patch

sys.dont_write_bytecode = True
ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location('ci', ROOT/'scripts/ci.py')
ci = importlib.util.module_from_spec(spec)
spec.loader.exec_module(ci)
spec = importlib.util.spec_from_file_location('package_tests', ROOT/'scripts/tests/release-package.Tests.py')
fixtures = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fixtures)
spec = importlib.util.spec_from_file_location('release_gate', ROOT/'scripts/release-gate.py')
gate = importlib.util.module_from_spec(spec)
spec.loader.exec_module(gate)


@contextlib.contextmanager
def changed_environment(**values):
    # 只恢复本例触及的键；不清空 Windows 原生环境中的空 Git 配置项。
    saved = {key: os.environ.get(key) for key in values}
    try:
        for key, value in values.items():
            if value is None:
                os.environ.pop(key, None)
            else:
                os.environ[key] = value
        yield
    finally:
        for key, value in saved.items():
            if value is None:
                os.environ.pop(key, None)
            else:
                os.environ[key] = value


class Contract(unittest.TestCase):
    def test_reject_private_paths_in_standalone_packages(self):
        for name in ('runx.exe', 'a.DLL', 'relink/a.lib', 'relink/a.obj'):
            payload = {'runx.exe': b'clean', name: br'C:\Users\tester\build\a.pdb'}
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, '开发路径'):
                ci.check_native_payload(payload, 'runx.exe')
        ci.check_native_payload({'runx': b'clean', 'README.md': b'/home/user/example'}, 'runx')

    def test_relink_source_reuses_verified_vcpkg_download(self):
        data = b'fixed source fixture'
        digest = ci.hashlib.sha512(data).hexdigest()
        with tempfile.TemporaryDirectory() as temp, patch.object(ci, 'LIBICONV_SHA512', digest):
            root = Path(temp)
            port = root/'ports/libiconv'; port.mkdir(parents=True)
            (port/'portfile.cmake').write_text('SHA512 '+digest, encoding='utf-8')
            downloads = root/'private-downloads'; downloads.mkdir()
            source = downloads/'libiconv-1.18.tar.gz'
            with changed_environment(VCPKG_DOWNLOADS=str(downloads)), patch.object(ci.urllib.request, 'urlopen') as network:
                source.write_bytes(data)
                self.assertEqual(ci.libiconv_source(root), data)
                network.assert_not_called()
                source.write_bytes(data+b'corrupt')
                with self.assertRaisesRegex(ValueError, '源码与实际端口不符'):
                    ci.libiconv_source(root)
                network.assert_not_called()
                source.unlink()
                network.return_value = io.BytesIO(data)
                self.assertEqual(ci.libiconv_source(root), data)
                network.assert_called_once_with('https://ftp.gnu.org/gnu/libiconv/libiconv-1.18.tar.gz', timeout=120)
                network.reset_mock(); network.return_value = io.BytesIO(b'wrong download')
                with self.assertRaisesRegex(ValueError, '源码与实际端口不符'):
                    ci.libiconv_source(root)
                (port/'portfile.cmake').write_text('SHA512 wrong', encoding='utf-8')
                network.reset_mock()
                with self.assertRaisesRegex(ValueError, '实际端口未声明'):
                    ci.libiconv_source(root)
                network.assert_not_called()

    def test_local_and_actions_execution_origin(self):
        with changed_environment(GITHUB_SERVER_URL=None, GITHUB_REPOSITORY=None, GITHUB_RUN_ID=None):
            self.assertEqual(ci.execution_origin(), dict(execution='local-native', runUrl=None))
        with changed_environment(GITHUB_SERVER_URL='https://github.com', GITHUB_REPOSITORY='owner/repo', GITHUB_RUN_ID='123'):
            self.assertEqual(ci.execution_origin(), dict(execution='github-actions', runUrl='https://github.com/owner/repo/actions/runs/123'))

    def test_linux_release_symbol_limits(self):
        ci.d.check_ubuntu_2404('headx', ['GLIBCXX_3.4.9', 'GLIBCXX_3.4.33', 'GLIBC_2.39',
                                         'CXXABI_1.3.15', 'GCC_14.0.0'])
        for symbol in ('GLIBCXX_3.4.34', 'GLIBC_2.40', 'CXXABI_1.3.16', 'GCC_15.0.0'):
            with self.subTest(symbol=symbol), self.assertRaisesRegex(ValueError, 'other.*'+symbol+'.*24.04'):
                ci.d.check_ubuntu_2404('other', ['GLIBC_2.3', symbol])

    def test_readelf_preserves_real_headx_requirement(self):
        outputs = ['Machine: Advanced Micro Devices X86-64', '(NEEDED) Shared library: [libstdc++.so.6]',
                   '  0x00a0:   Name: GLIBCXX_3.4.34  Flags: none  Version: 14', '']
        with patch.object(ci.d.subprocess, 'run', side_effect=[
                subprocess.CompletedProcess([], 0, out, '') for out in outputs]):
            dep = ci.d.elf('headx')
        self.assertEqual(dep['needed'], ['libstdc++.so.6'])
        with self.assertRaisesRegex(ValueError, 'headx.*GLIBCXX_3.4.34'):
            ci.d.check_ubuntu_2404('headx', dep['symbolVersions'])

    def test_workflow_routing_and_release_barrier(self):
        daily = (ROOT/'.github/workflows/ci.yml').read_text(encoding='utf-8')
        manual = (ROOT/'.github/workflows/candidate.yml').read_text(encoding='utf-8')
        setup = (ROOT/'.github/actions/toolchain/action.yml').read_text(encoding='utf-8')
        for compiler in ('CC=gcc-13', 'CXX=g++-13'):
            self.assertIn("'"+compiler.split('=')[1]+"'", setup)
            self.assertLess(setup.index('"'+compiler+'" >> $env:GITHUB_ENV'), setup.index('ci.py cache-plan'))
        workflows = ROOT/'.github/workflows'
        self.assertEqual({p.name for p in workflows.iterdir() if p.suffix in ('.yml', '.yaml')},
                         {'ci.yml', 'candidate.yml'})
        self.assertEqual(daily.split('\non:\n', 1)[1].split('\npermissions:', 1)[0].strip(),
                         'pull_request:\n    branches: [master]')
        self.assertEqual(manual.split('\non:\n', 1)[1].split('\npermissions:', 1)[0].strip(),
                         'workflow_dispatch:')
        self.assertIn('group: xutils-pr-${{ github.ref }}', daily)
        self.assertIn('cancel-in-progress: true', daily)
        self.assertNotIn('artifact@', daily)
        self.assertIn("if: steps.route.outputs.scope == 'affected'", daily)
        self.assertIn('TARGETS: ${{ steps.route.outputs.targets }}', daily)
        self.assertIn('python scripts/ci.py affected', daily)
        self.assertIn('on:\n  workflow_dispatch:', manual)
        self.assertNotIn('  push:', manual)
        self.assertNotIn('  pull_request:', manual)
        self.assertIn('needs: [contract, build, packages, consumer]', manual)
        self.assertIn('python scripts/ci.py gate', manual)
        self.assertIn('python scripts/ci.py usage', manual)
        for workflow in (daily, manual):
            self.assertIn('run-name:', workflow)
            self.assertIn('contents: read', workflow)
            self.assertIn('python scripts/ci.py route --check', workflow)
            self.assertIn('uses: ./.github/actions/toolchain', workflow)
            self.assertEqual(workflow.count('actions/checkout@'), workflow.count('persist-credentials: false'))
            for forbidden in ('contents: write', 'tags:', 'resume_tag', 'failure_control', 'gh release',
                              '--clobber', 'secrets.', 'XUTILS_APT_', 'publish.py'):
                self.assertNotIn(forbidden, workflow)
        self.assertNotIn('continue-on-error:', daily)
        # 只有用量诊断可不阻断候选；按执行命令定位，不固定步骤的显示名称。
        optional = [step for step in manual.split('      - ') if 'continue-on-error:' in step]
        self.assertEqual(len(optional), 1)
        self.assertIn('        run: python scripts/ci.py usage\n', optional[0])
        self.assertEqual(re.findall(r'(?m)^(\s*)continue-on-error: *(.*)$', manual), [('        ', 'true')])
        self.assertLess(setup.index("foreach ($key in 'TMP', 'TEMP', 'TMPDIR')"), setup.index('bootstrap-vcpkg.bat'))
        self.assertIn("Join-Path $env:RUNNER_TEMP 'xutils-tmp'", setup)
        self.assertIn("go-version: '"+ci.read(ROOT/'scripts/go-quality.json')['goVersion'][2:]+"'", setup)

    def test_only_required_payloads_cross_jobs(self):
        manual = (ROOT/'.github/workflows/candidate.yml').read_text(encoding='utf-8')
        steps = [s for s in manual.split('      - ') if 'uses: actions/upload-artifact@' in s]
        self.assertEqual(len(steps), 3)
        for step in steps:
            self.assertIn('retention-days: 1', step)
            self.assertIn('if-no-files-found: error', step)
            self.assertNotIn('evidence/', step)
        consumer = manual.split('  consumer:', 1)[1].split('  required:', 1)[0]
        for forbidden in ('actions/checkout@', 'setup-go@', 'setup-dotnet@', 'actions/cache@', 'pattern:'):
            self.assertNotIn(forbidden, consumer)
        self.assertIn('name: native-${{ matrix.rid }}', consumer)
        self.assertIn('name: portable-${{ matrix.rid }}', consumer)
        self.assertEqual(consumer.count('actions/download-artifact@'), 2)
        self.assertLess(consumer.index('sha(manifest)'), consumer.index('check-portable.py'))

    def test_known_history_is_distinct_and_three_stacks(self):
        self.assertEqual(set(ci.HISTORY), {'whichx', 'retryx', 'proctree'})
        for tool, (version, sha) in ci.HISTORY.items():
            self.assertRegex(sha, r'^[0-9a-f]{40}$')
            subprocess.run(['git', 'cat-file', '-e', sha+'^{commit}'], cwd=ROOT, check=True)
        self.assertEqual(len(ci.DOTNET)+len(ci.GO)+len(ci.CPP), 30)

    def test_tags_never_enter_ci_even_when_well_formed(self):
        for ref in ('refs/tags/xutils-v2026.12.12', 'refs/tags/pathx-v0.1.0', 'refs/tags/win-x64-a',
                    'refs/tags/unknown-v1', 'refs/tags/pathx-v01.2.3'):
            for event in ('push', 'workflow_dispatch'):
                with self.subTest(event=event, ref=ref), self.assertRaises(ValueError):
                    ci.pipeline_plan(event, ref, 'owner/xutils')

    def test_portable_is_built_and_consumed_on_both_platforms(self):
        text = (ROOT/'.github/workflows/candidate.yml').read_text(encoding='utf-8')
        packages = text.split('  packages:', 1)[1].split('  consumer:', 1)[0]
        self.assertLess(packages.index('ci.py tamper-check'), packages.index('portable-release.py'))
        self.assertLess(packages.index('check-portable.py'), packages.index('upload-artifact@'))
        self.assertIn('--output tamper-evidence --bundle bundle', packages)
        for rid in ci.p.PLATFORMS:
            self.assertIn(f'portable/xutils-portable-{rid}.zip', packages)
        self.assertIn('portable/SHA256SUMS', packages)
        self.assertNotIn('distribution-index', text)
        consumer = text.split('  consumer:', 1)[1].split('  required:', 1)[0]
        for marker in ('check-portable.py', '--smoke', '--index-sha256', '--sums-sha256', 'consume-distribution.py'):
            self.assertIn(marker, consumer)
        self.assertEqual(consumer.count('--native-only'), 2)
        self.assertEqual(text.count('fromJSON(needs.contract.outputs.platforms)'), 2)

    @unittest.skipUnless(shutil.which('pwsh'), '需要 PowerShell 7')
    def test_smoke_refuses_existing_report_before_probing(self):
        with tempfile.TemporaryDirectory() as folder:
            report = Path(folder) / '上次报告.json'
            report.write_bytes(b'previous')
            result = subprocess.run(['pwsh', '-NoProfile', '-File', ROOT/'scripts/smoke.ps1',
                                     '-Json', '-ReportPath', report, '-Tool', 'logx', '-BinariesRoot', folder],
                                    cwd=folder, capture_output=True, timeout=30)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn('-ReportPath 需要已有目录中的新文件', result.stderr.decode('utf-8', 'replace'))
            self.assertEqual(report.read_bytes(), b'previous')

    def test_smoke_requires_pass_per_product(self):
        cases = [dict(command=x+' -V', status='PASS') for x in set(ci.DOTNET)|ci.GO|ci.CPP]
        report = dict(cases=cases, summary=dict(total=len(cases), passed=len(cases), failed=0, skipped=0))
        ci.check_smoke(report)
        cases[-1]['status'] = 'SKIP'
        with self.assertRaisesRegex(ValueError, '缺少通过用例'):
            ci.check_smoke(report)
        cases.append(dict(command=cases[-1]['command'].split()[0]+' --help', status='PASS'))
        report['summary'].update(total=len(cases), skipped=1)
        with self.assertRaisesRegex(ValueError, '缺少通过用例'):
            ci.check_smoke(report)
        cases[-2]['status'] = 'PASS'
        cases[-1].update(command='pathx resolve link', status='SKIP', name='符号链接', note='环境受限')
        with contextlib.redirect_stderr(io.StringIO()) as err:
            ci.check_smoke(report)
        self.assertIn('环境受限', err.getvalue())
        with self.assertRaisesRegex(ValueError, '汇总'), contextlib.redirect_stderr(io.StringIO()):
            ci.check_smoke(dict(report, summary=dict(report['summary'], skipped=0)))
        cases[-1]['status'] = 'FAIL'
        with self.assertRaisesRegex(ValueError, '未通过'):
            ci.check_smoke(report)

    def test_all_thirty_source_versions_parse(self):
        for tool in set(ci.DOTNET)|ci.GO|ci.CPP:
            with self.subTest(tool=tool):
                self.assertRegex(ci.source_version(tool), r'^\d+\.\d+\.\d+$')

    def test_direct_process_timing_preserves_raw_streams(self):
        with tempfile.TemporaryDirectory() as temp:
            build = ci.Build.__new__(ci.Build)
            build.logs = Path(temp)
            build.commands = []
            raw_out, raw_err = b'raw\r\n', '中文\n'.encode('utf-8')
            command = [sys.executable, '-c', f'import os; os.write(1, {raw_out!r}); os.write(2, {raw_err!r})']
            self.assertEqual(build.run(command, process_only=True), raw_out.decode('utf-8'))
            self.assertEqual((build.logs/'000.stdout').read_bytes(), raw_out)
            self.assertEqual((build.logs/'000.stderr').read_bytes(), raw_err)
            self.assertEqual(build.commands[0]['stdoutSha256'], ci.p.sha(raw_out))
            self.assertGreater(build.last_seconds, 0)
            self.assertIn('wait返回立即止', build.commands[0]['timingMethod'])
            record = ci.read(build.logs/'000.startup.json')
            self.assertEqual(record, build.commands[0])
            timing = record['startupTiming']
            self.assertEqual(timing['errors'], [])
            self.assertEqual(timing['totalSeconds'], record['seconds'])
            self.assertAlmostEqual(timing['popenSeconds']+timing['waitSeconds'], record['seconds'], places=12)
            clocks = timing['monotonicSeconds']
            self.assertLessEqual(clocks['beforePopen'], clocks['afterPopen'])
            self.assertLessEqual(clocks['afterPopen'], clocks['afterWait'])
            self.assertGreaterEqual(timing['parentCpuSeconds'], 0)
            if ci.WIN:
                # 真短子进程、真Win32查询，不用mock替代Windows句柄有效性验证。
                values = timing['windowsProcessTimes']
                created, exited = int(values['creationFiletime100ns']), int(values['exitFiletime100ns'])
                self.assertGreater(created, 0)
                self.assertGreaterEqual(exited, created)
                self.assertEqual(values['lifetimeSeconds'], (exited-created)/10_000_000)
                self.assertGreaterEqual(values['kernelCpuSeconds'], 0)
                self.assertGreaterEqual(values['userCpuSeconds'], 0)
            else:
                self.assertNotIn('windowsProcessTimes', timing)

    def test_nativeaot_build_dependencies_are_explicit(self):
        yaml_version = ET.parse(ci.DOTNET['kvx']).find('.//PackageReference[@Include="YamlDotNet"]').attrib['Version']
        for rid in ('win-x64', 'linux-x64'):
            for tool in ('whichx', 'kvx'):
                names = {'System.CommandLine/2.0.10', 'Microsoft.DotNet.ILCompiler/10.0.15',
                         f'runtime.{rid}.Microsoft.DotNet.ILCompiler/10.0.15', 'Microsoft.NET.ILLink.Tasks/10.0.15'}
                if tool == 'kvx':
                    names.add('YamlDotNet/'+yaml_version)
                actual = {name:dict(sha512='合成包hash') for name in names}
                details = ci.net_package_roles(actual, tool, rid)
                if tool == 'kvx':
                    stale = dict(actual)
                    stale['YamlDotNet/18.1.0'] = stale.pop('YamlDotNet/'+yaml_version)
                    with self.assertRaises(ValueError):
                        ci.net_package_roles(stale, tool, rid)
                self.assertEqual(len(details['buildOnlyPackages']), 3)
                self.assertEqual(len(details['distributedManagedPackages']), 2 if tool == 'kvx' else 1)
                with self.assertRaises(ValueError):
                    ci.net_package_roles({**actual, 'Unknown.Package/1.0.0':dict(sha512='未知')}, tool, rid)
                bad = dict(actual); bad.pop('Microsoft.DotNet.ILCompiler/10.0.15'); bad['Microsoft.DotNet.ILCompiler/10.0.14'] = dict(sha512='错误版本')
                with self.assertRaises(ValueError):
                    ci.net_package_roles(bad, tool, rid)

    def test_vcpkg_status_versions_and_install_state(self):
        for key in ('Version', 'Version-Semver', 'Version-String', 'Version-Date'):
            text = f'Package: example\n{key}: 1.2.3\nPort-Version: 2\nArchitecture: x64-windows-static\nAbi: fixture-abi\nStatus: install ok installed\n'
            self.assertEqual(ci.installed_package(text, 'example', 'x64-windows-static')['version'], '1.2.3#2')
            with self.assertRaises(ValueError):
                ci.installed_package(text.replace('install ok installed', 'purge ok not-installed'), 'example', 'x64-windows-static')
            with self.assertRaises(ValueError):
                ci.installed_package(text, 'example', 'x64-linux')

    def test_exact_collection_source_and_path_guards(self):
        sha = 'a'*40
        rows = []
        for rid in ('win-x64', 'linux-x64'):
            for tool in set(ci.DOTNET)|ci.GO|ci.CPP:
                version = ci.source_version(tool)
                rows.append(dict(tool=tool, platform=rid, version=version, sourceCommit=sha,
                                 historical=False, package=f'packages/{tool}-{version}-{rid}.zip'))
            for tool, (version, source) in ci.HISTORY.items():
                rows.append(dict(tool=tool, platform=rid, version=version, sourceCommit=source,
                                 historical=True, package=f'historical-upgrade-fixtures/{tool}-{version}-{rid}.zip'))
        ci.validate_collection(rows, sha)
        mutations = [(0, 'tool', 'unknownx'), (0, 'sourceCommit', 'b'*40),
                     (0, 'package', '../outside.zip'), (30, 'sourceCommit', 'c'*40),
                     (30, 'version', '9.9.9'), (30, 'historical', 'true')]
        for i, key, value in mutations:
            bad = copy.deepcopy(rows); bad[i][key] = value
            with self.subTest(key=key, value=value), self.assertRaises(ValueError):
                ci.validate_collection(bad, sha)
        # 同步改包路径仍不能把其他版本包冒充当前源码版本。
        bad = copy.deepcopy(rows)
        bad[0]['version'] = '99.0.0'
        bad[0]['package'] = f'packages/{bad[0]["tool"]}-99.0.0-{bad[0]["platform"]}.zip'
        with self.assertRaisesRegex(ValueError, '源码声明'):
            ci.validate_collection(bad, sha)

    def test_real_pr_diff_rename_and_unreachable_base(self):
        with tempfile.TemporaryDirectory() as temp, patch.object(ci, 'ROOT', Path(temp)):
            root = Path(temp)
            def git(*args):
                return subprocess.check_output(['git', '-c', 'user.name=CI Test', '-c', 'user.email=ci@example.invalid',
                                                '-c', 'commit.gpgsign=false', *args], cwd=root, text=True).strip()
            git('init', '-qb', 'master')
            old = 'xutils-go/cmd/retryx/旧文件.go'
            new = 'xutils-go/cmd/urlx/新文件.go'
            (root/old).parent.mkdir(parents=True)
            (root/old).write_bytes(b'package main\n')
            git('add', '.'); git('commit', '-qm', '变更前')
            base = git('rev-parse', 'HEAD')
            (root/new).parent.mkdir(parents=True)
            (root/old).rename(root/new)
            git('add', '-A'); git('commit', '-qm', 'refactor(urlx): 移入独立命令目录')
            head = git('rev-parse', 'HEAD')
            def diff(before, sha):
                pr = dict(base=dict(ref='master', sha=before), head=dict(sha=head))
                return ci.changed_paths(dict(pull_request=pr), sha)
            paths = diff(base, head)
            self.assertEqual(set(paths), {old, new})
            self.assertEqual(ci.affected_tools(paths), {'urlx', 'retryx'})
            # PR 平台生成的临时合并结果用于选测，只有源分支自身的合并需要提示。
            git('checkout', '-qb', 'preview', base)
            git('merge', '--no-ff', '-qm', 'test(ci): 核对路径变更', head)
            merged = git('rev-parse', 'HEAD')
            with contextlib.redirect_stderr(io.StringIO()) as messages:
                self.assertEqual(set(diff(base, merged)), {old, new})
                self.assertEqual(messages.getvalue(), '')
                ci.check_commits(base, merged)
                self.assertIn(git('rev-parse', '--short', merged), messages.getvalue())
            git('checkout', '-q', 'master')
            with self.assertRaisesRegex(ValueError, '基线'):
                diff('b'*40, head)
            with self.assertRaisesRegex(ValueError, 'master'):
                ci.changed_paths(dict(pull_request=dict(base=dict(ref='topic'))), head)
            ci.check_commits(base, head)
            for subject in ('跨产品重命名', 'merge(x): 集成任务', 'docs: 记录验收结果',
                            'fix: incorrect format', 'feat(envx): 集成任务 123'):
                git('commit', '--allow-empty', '-qm', subject)
                with self.subTest(subject=subject), self.assertRaisesRegex(ValueError, 'Conventional Commits'):
                    ci.check_commits('HEAD^')
            git('commit', '--allow-empty', '-qm', 'feat(envx)!: 拒绝空变量名')
            ci.check_commits('HEAD^')
            with self.assertRaisesRegex(ValueError, 'Conventional Commits'):
                ci.check_commits(base)
            for before, sha in [('--output=wrong', head), (base, base), (base, '--help')]:
                with self.assertRaises(ValueError):
                    diff(before, sha)

    def test_router_rejects_push_before_diff_or_build(self):
        for ref in ('refs/heads/master', 'refs/heads/topic', 'refs/tags/whichx-v0.7.3'):
            with (self.subTest(ref=ref),
                  changed_environment(GITHUB_EVENT_NAME='push', GITHUB_REF=ref,
                                      GITHUB_EVENT_PATH=None, GITHUB_OUTPUT=None),
                  patch.object(ci, 'changed_paths') as changes, patch.object(ci, 'contract_checks') as checks):
                with self.assertRaisesRegex(ValueError, '只允许 PR'):
                    ci.main(['route', '--check'])
                changes.assert_not_called()
                checks.assert_not_called()

    def test_pre_push_allows_branches_but_rejects_tags_and_mixed_updates(self):
        with tempfile.TemporaryDirectory() as temp:
            repo = Path(temp)
            target = repo/'sink.git'
            env = dict(os.environ, GIT_ALLOW_PROTOCOL='file', GIT_TERMINAL_PROMPT='0')

            def git(*args, reject=False):
                result = subprocess.run(
                    ['git', '-c', 'user.name=CI Test', '-c', 'user.email=ci@example.invalid',
                     '-c', 'commit.gpgsign=false', '-c', 'tag.gpgSign=false',
                     '-c', 'core.hooksPath=' + (ROOT/'scripts/git-hooks').as_posix(), *args],
                    cwd=repo, env=env, capture_output=True, timeout=30)
                if reject:
                    self.assertNotEqual(result.returncode, 0)
                    self.assertIn('拒绝推送'.encode(), result.stderr)
                else:
                    self.assertEqual(result.returncode, 0, result.stderr)
                return result.stdout

            git('init', '-q', '-b', 'master')
            git('init', '--bare', '-q', str(target))
            git('commit', '--allow-empty', '-qm', 'test(ci): 建立本地推送夹具')
            git('tag', '-a', 'demo-v0.1.0', '-m', '开发预览')
            git('push', '--follow-tags', str(target), 'master', reject=True)
            self.assertEqual(git('ls-remote', '--refs', str(target)), b'')
            git('push', '--no-follow-tags', str(target), 'master')
            git('push', '--tags', str(target), reject=True)
            git('push', str(target), 'HEAD:refs/tags/test', reject=True)
            self.assertEqual(git('ls-remote', '--refs', str(target)).split(),
                             [git('rev-parse', 'HEAD').strip(), b'refs/heads/master'])

    def test_candidate_absent_tag_not_forged(self):
        obj = fixtures.PackageTests()
        obj.setUp()
        try:
            meta, payload, _ = ci.p.read_package(obj.one)
            meta.update(releaseKind='candidate', tagCommit=None)
            proof = ci.p.loads(payload['provenance.json']); proof['tagCommit'] = None
            payload['provenance.json'] = ci.p.encoded(proof)
            payload.pop('manifest.json'); payload.pop('.package.zip')
            out = obj.base/'candidate.zip'
            ci.p.build(meta, payload, out)
            accepted, _, _ = ci.p.read_package(out)
            self.assertIsNone(accepted['tagCommit'])
            invalid = dict(accepted); invalid.pop('releaseKind')
            with self.assertRaises(ValueError):
                ci.p.metadata(invalid)
        finally:
            obj.doCleanups()


class CommandDiagnostics(unittest.TestCase):
    def build(self, directory):
        build = ci.Build.__new__(ci.Build)
        build.logs, build.commands = Path(directory), []
        return build

    def ready_then_wait(self, marker, command):
        original = subprocess.Popen.wait
        def wait(child, timeout=None):
            if child.args == command and timeout == 1:
                deadline = time.monotonic()+15
                while not marker.exists() and time.monotonic() < deadline:
                    time.sleep(.01)
                self.assertTrue(marker.exists(), '私有进程未在准备上限内发出ready')
            return original(child, timeout=timeout)
        return patch.object(subprocess.Popen, 'wait', wait)

    def process_alive(self, pid):
        if ci.WIN:
            import ctypes
            from ctypes import wintypes
            kernel = ctypes.WinDLL('kernel32', use_last_error=True)
            kernel.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
            kernel.OpenProcess.restype = wintypes.HANDLE
            kernel.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
            kernel.CloseHandle.argtypes = [wintypes.HANDLE]
            handle = kernel.OpenProcess(0x00100000, False, pid)
            if handle:
                try:
                    status = kernel.WaitForSingleObject(handle, 0)
                    self.assertIn(status, (0, 258))
                    return status == 258
                finally:
                    kernel.CloseHandle(handle)
            else:
                self.assertEqual(ctypes.get_last_error(), 87)  # PID已消失。
                return False
        else:
            status = Path(f'/proc/{pid}/stat')
            try:
                return status.read_text().rsplit(')', 1)[1].split()[0] != 'Z'
            except (FileNotFoundError, ProcessLookupError):
                return False

    def assert_stopped(self, pid):
        self.assertFalse(self.process_alive(pid), f'私有后代PID {pid}仍在运行')

    def test_exited_parent_inherited_pipes_and_late_writes_cannot_change_snapshot(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            for mode in ('old-capture', 'new-files', 'new-startup-files'):
                with self.subTest(mode=mode):
                    folder = root/mode; folder.mkdir()
                    ready, stop, late, ack = [folder/name for name in ('ready.pid', 'stop', 'late', 'ack')]
                    descendant, parent = folder/'descendant.py', folder/'parent.py'
                    descendant.write_text('import os,time,pathlib\nos.write(1,b"raw\\xff\\n");os.write(2,b"error\\xfe\\n")\n'
                        'pathlib.Path('+repr(str(ready))+').write_text(str(os.getpid()))\n'
                        'while not pathlib.Path('+repr(str(stop))+').exists():\n'
                        ' if pathlib.Path('+repr(str(late))+').exists() and not pathlib.Path('+repr(str(ack))+').exists():\n'
                        '  os.write(1,b"late-out\\n");os.write(2,b"late-err\\n");pathlib.Path('+repr(str(ack))+').write_text("done")\n'
                        ' time.sleep(.01)\n')
                    parent.write_text('import subprocess,sys,time,pathlib\nsubprocess.Popen([sys.executable,'+repr(str(descendant))+'])\n'
                        'deadline=time.monotonic()+15\nwhile not pathlib.Path('+repr(str(ready))+').exists() and time.monotonic()<deadline:time.sleep(.01)\n'
                        'assert pathlib.Path('+repr(str(ready))+').exists()\n')
                    command = [sys.executable, str(parent)]
                    try:
                        if mode == 'old-capture':
                            communicate_original = subprocess.Popen.communicate
                            root_codes = []
                            def communicate(child, input=None, timeout=None):
                                if timeout is not None:
                                    deadline = time.monotonic()+15
                                    while (not ready.exists() or child.poll() is None) and time.monotonic()<deadline:
                                        time.sleep(.01)
                                    self.assertTrue(ready.exists())
                                    self.assertEqual(child.poll(), 0)
                                    root_codes.append(child.returncode)
                                    self.assertTrue(self.process_alive(int(ready.read_text())))
                                    return communicate_original(child, input=input, timeout=timeout)
                                # Windows旧run已触发真实超时，才协作结束私有后代并有界排空。
                                stop.write_text('stop')
                                return communicate_original(child, input=input, timeout=10)
                            with patch.object(subprocess.Popen, 'communicate', communicate), self.assertRaises(subprocess.TimeoutExpired):
                                subprocess.run(command, cwd=ROOT, capture_output=True, timeout=.2)
                            self.assertEqual(root_codes, [0])
                        else:
                            build = self.build(folder)
                            build.run(command, process_only=mode == 'new-startup-files')
                            self.assertEqual(build.commands[0]['exitCode'], 0)
                            self.assertTrue(self.process_alive(int(ready.read_text())))
                            out, err = b'raw\xff\n', b'error\xfe\n'
                            self.assertEqual((folder/'000.stdout').read_bytes(), out)
                            self.assertEqual((folder/'000.stderr').read_bytes(), err)
                            late.write_text('append')
                            deadline = time.monotonic()+15
                            while not ack.exists() and time.monotonic()<deadline:
                                time.sleep(.01)
                            self.assertTrue(ack.exists(), '后代必须真实完成延后写入')
                            self.assertEqual((folder/'000.stdout.capture').read_bytes(), out+b'late-out\n')
                            self.assertEqual((folder/'000.stderr.capture').read_bytes(), err+b'late-err\n')
                            self.assertEqual((folder/'000.stdout').read_bytes(), out)
                            self.assertEqual((folder/'000.stderr').read_bytes(), err)
                            record = ci.read(folder/'commands.json')[0]
                            self.assertEqual(record['stdoutSha256'], ci.p.sha(out))
                            self.assertEqual(record['stderrSha256'], ci.p.sha(err))
                    finally:
                        stop.write_text('stop')
                        if ready.exists():
                            pid = int(ready.read_text()); deadline = time.monotonic()+10
                            while self.process_alive(pid) and time.monotonic()<deadline:
                                time.sleep(.01)
                            self.assert_stopped(pid)

    def test_regular_command_raw_bytes_and_failure(self):
        with tempfile.TemporaryDirectory() as temp:
            build = self.build(temp)
            out, err = b'\xffraw\r\n', b'\xfeerror\r\n'
            command = [sys.executable, '-c', f'import os; os.write(1,{out!r}); os.write(2,{err!r}); raise SystemExit(7)']
            with self.assertRaisesRegex(RuntimeError, '退出 7'):
                build.run(command)
            self.assertEqual((build.logs/'000.stdout').read_bytes(), out)
            self.assertEqual((build.logs/'000.stderr').read_bytes(), err)
            self.assertEqual(ci.read(build.logs/'commands.json')[0]['exitCode'], 7)
            self.assertFalse((build.logs/'000.running.json').exists())
            self.assertEqual(build.run([sys.executable, '-c', "print('ok')"]).strip(), 'ok')

    def test_timeout_preserves_bytes_and_stops_descendant_despite_expected124(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            build = self.build(root)
            marker = root/'descendant.pid'
            descendant = root/'descendant.py'
            descendant.write_text('import os,time,pathlib\nos.write(1,b"raw\\xff\\r\\n"); os.write(2,b"error\\xfe\\r\\n")\n'
                                  'pathlib.Path('+repr(str(marker))+').write_text(str(os.getpid()))\ntime.sleep(60)\n')
            parent = root/'parent.py'
            parent.write_text('import subprocess,sys,time,pathlib\nsubprocess.Popen([sys.executable,'+repr(str(descendant))+'])\n'
                              'time.sleep(60)\n')
            started = time.monotonic()
            command = [sys.executable, str(parent)]
            with patch.object(ci, 'COMMAND_TIMEOUT', 1), self.ready_then_wait(marker, command), self.assertRaises(subprocess.TimeoutExpired) as caught:
                build.run(command, expected=124)
            self.assertLess(time.monotonic()-started, 43)
            self.assertTrue(marker.exists(), '真实子孙已启动，不能以尚未创建进程冒充清理通过')
            self.assert_stopped(int(marker.read_text()))
            self.assertEqual(caught.exception.stdout, b'raw\xff\r\n')
            self.assertEqual(caught.exception.stderr, b'error\xfe\r\n')
            record = ci.read(root/'commands.json')[0]
            self.assertEqual((record['status'], record['timedOut'], record['exitCodeKind']), ('failed', True, 'runner-timeout'))
            self.assertIsNotNone(record['actualReturnCode'])
            self.assertEqual(record['stdoutSha256'], ci.p.sha(caught.exception.stdout))
            self.assertEqual(record['stderrSha256'], ci.p.sha(caught.exception.stderr))
            self.assertEqual(record['cleanup']['errors'], [])
            if ci.WIN:
                self.assertEqual(record['cleanup']['exitCode'], 0)
            self.assertFalse((root/'000.running.json').exists())

    def test_ctest_timeout_keeps_current_test_and_temporary_log(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            build_dir, evidence = root/'build', root/'evidence'
            build_dir.mkdir(); evidence.mkdir()
            script = root/'hang.py'
            marker = root/'ctest.ready'
            script.write_text('import os,time,pathlib\nos.write(1,b"before-hang\\n")\n'
                              'pathlib.Path('+repr(str(marker))+').write_text("ready")\ntime.sleep(60)\n')
            # CTest直接消费最小测试清单；不使用mock代替真实CTest超时与日志。
            (build_dir/'CTestTestfile.cmake').write_text('add_test(diagnostic_hang "'+sys.executable.replace('\\', '/')+'" "'+str(script).replace('\\', '/')+'")\n')
            build = self.build(evidence)
            command = ['ctest', '--test-dir', str(build_dir), '-C', 'Release', '--verbose',
                       '--timeout', '300', '--output-on-failure', '--no-tests=error', '--output-log', str(evidence/'ctest-output.log')]
            with patch.object(ci, 'COMMAND_TIMEOUT', 1), self.ready_then_wait(marker, command), self.assertRaises(subprocess.TimeoutExpired):
                build.ctest(build_dir)
            self.assertIn('diagnostic_hang', (evidence/'000.stdout').read_text())
            self.assertIn('before-hang', (evidence/'000.stdout').read_text())
            self.assertIn('note', ci.read(evidence/'ctest-diagnostics.json'))
            logs = list((evidence/'ctest-temporary').glob('LastTest.log*'))
            self.assertTrue(logs)
            self.assertTrue(ci.read(evidence/'commands.json')[0]['timedOut'])

    def test_unicode_space_paths_and_command_identity(self):
        with tempfile.TemporaryDirectory(prefix='F10 中文 空格 ') as temp:
            root = Path(temp)
            script = root/'中文 命令.py'
            script.write_text('import sys\nprint(sys.argv[1])\n', encoding='utf-8')
            build = self.build(root)
            build.sha = 'a'*40
            command = [sys.executable, str(script), '参数 带空格']
            self.assertEqual(build.run(command, cwd=root).strip(), '参数 带空格')
            record = ci.read(root/'000.command.json')
            self.assertEqual(record['commandSha256'], ci.command_identity(command, root))
            self.assertNotEqual(record['commandSha256'], ci.command_identity(command+['different'], root))
            self.assertEqual(record['sourceCommit'], 'a'*40)
            self.assertEqual(record['actualReturnCode'], 0)
            self.assertEqual(ci.read(root/'commands.json'), [record])

    def ctest_fixture(self, root, code=0):
        build_dir = root/'build'; build_dir.mkdir()
        script = root/'case.py'
        script.write_text('print("[xutils-case-start] case.py:1 actual-case", flush=True)\n'
                          'raise SystemExit('+str(code)+')\n')
        (build_dir/'CTestTestfile.cmake').write_text('add_test(real_case "'+sys.executable.replace('\\', '/')+
            '" "'+str(script).replace('\\', '/')+'")\n')
        return build_dir

    def test_ctest_after_rejected_number_uses_explicit_record_identity(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp); evidence = root/'evidence'; evidence.mkdir()
            build_dir = self.ctest_fixture(root)
            build = self.build(evidence)
            (evidence/'000.stdout').write_text('[xutils-case-start] stale-case')
            with self.assertRaises(FileExistsError):
                build.run([sys.executable, '-c', 'pass'])
            build.ctest(build_dir)
            report = ci.read(evidence/'ctest-diagnostics.json')
            self.assertEqual(report['commandNumber'], 1)
            self.assertIn('actual-case', report['caseEvents'][0]['case'])
            self.assertEqual(report['commandSha256'], ci.read(evidence/'001.command.json')['commandSha256'])
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp); evidence = root/'evidence'; evidence.mkdir()
            build = self.build(evidence)
            build.run([sys.executable, '-c', 'print("prior")'])
            (evidence/'001.stdout').write_text('[xutils-case-start] old-collision')
            with self.assertRaises(FileExistsError):
                build.ctest(self.ctest_fixture(root))
            report = ci.read(evidence/'ctest-diagnostics.json')
            self.assertIsNone(report['commandNumber'])
            self.assertIsNone(report['actualReturnCode'])
            self.assertEqual(report['caseEvents'], [])
            self.assertNotEqual(report['commandSha256'], build.commands[-1]['commandSha256'])

    def test_ctest_trace_read_error_keeps_original_real_ctest_failure(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp); evidence = root/'evidence'; evidence.mkdir()
            build = self.build(evidence)
            build_dir = self.ctest_fixture(root, 7)
            original = Path.read_text
            def read_trace(path, *args, **kwargs):
                if path == evidence/'000.stdout':
                    raise PermissionError('注入trace读取故障；原CTest仍实跑失败')
                return original(path, *args, **kwargs)
            with patch.object(Path, 'read_text', read_trace), self.assertRaisesRegex(RuntimeError, '退出 8'):
                build.ctest(build_dir)
            report = ci.read(evidence/'ctest-diagnostics.json')
            self.assertEqual(report['actualReturnCode'], 8)
            self.assertEqual(report['archiveErrors'][0]['source'], 'stdout-trace')
            self.assertIn(b'actual-case', (evidence/'000.stdout').read_bytes())

    def test_real_snapshot_write_failure_keeps_raw_bytes_and_original_nonzero(self):
        for code in (0, 7):
            with self.subTest(code=code), tempfile.TemporaryDirectory() as temp:
                root = Path(temp)
                # 子进程确已运行后制造目标路径冲突，不用mock替代日志I/O失败。
                script = ('import os,pathlib; os.write(1,b"raw-out\\n"); os.write(2,b"raw-err\\n"); '
                          'pathlib.Path('+repr(str(root/'000.stdout'))+').mkdir(); raise SystemExit('+str(code)+')')
                build = self.build(root)
                with self.assertRaisesRegex(RuntimeError, '证据或清理失败' if code == 0 else '退出 7'):
                    build.run([sys.executable, '-c', script])
                record = ci.read(root/'000.command.json')
                self.assertEqual(record['actualReturnCode'], code)
                self.assertEqual(record['status'], 'failed')
                self.assertEqual(record['evidenceErrors'][0]['source'], 'stdout-snapshot')
                self.assertEqual((root/'000.stdout.capture').read_bytes(), b'raw-out\n')
                self.assertEqual((root/'000.stderr').read_bytes(), b'raw-err\n')
                self.assertEqual(record['stdoutSha256'], ci.p.sha(b'raw-out\n'))
                self.assertTrue((root/'000.evidence-errors.json').is_file())
                self.assertEqual(build.run([sys.executable, '-c', 'print("next")']).strip(), 'next')
                self.assertEqual((root/'000.stdout.capture').read_bytes(), b'raw-out\n')

    def test_real_index_failure_keeps_immutable_command_record(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            (root/'commands.json').mkdir()
            build = self.build(root)
            with self.assertRaisesRegex(RuntimeError, '证据或清理失败'):
                build.run([sys.executable, '-c', 'print("complete")'], process_only=True)
            record = ci.read(root/'000.command.json')
            self.assertEqual(record['actualReturnCode'], 0)
            self.assertEqual((root/'000.stdout').read_bytes(), b'complete\r\n' if ci.WIN else b'complete\n')
            self.assertTrue((root/'000.running.json').is_file())
            self.assertEqual(ci.read(root/'000.evidence-errors.json')['errors'][0]['source'], 'commands-index')

    def test_console_log_failure_keeps_original_process_error_and_raw_files(self):
        class FailedLogReceiver(io.StringIO):
            def write(self, text):
                if 'child-output' in text and not text.startswith('[0]'):
                    raise OSError('外层日志接收端写入故障')
                return super().write(text)
        for code in (0, 7):
            with self.subTest(code=code), tempfile.TemporaryDirectory() as temp:
                root = Path(temp)
                build = self.build(root)
                with contextlib.redirect_stdout(FailedLogReceiver()), self.assertRaisesRegex(
                        RuntimeError, '证据或清理失败' if code == 0 else '退出 7'):
                    build.run([sys.executable, '-c', 'print("child-output"); raise SystemExit('+str(code)+')'])
                record = ci.read(root/'000.command.json')
                self.assertEqual(record['actualReturnCode'], code)
                self.assertIn(b'child-output', (root/'000.stdout').read_bytes())
                self.assertEqual(ci.read(root/'000.evidence-errors.json')['errors'][0]['source'], 'stdout-console')

    def test_startup_timeout_is_failure_even_if_expected124(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            marker = root/'ready'
            command = [sys.executable, '-c', 'import pathlib,time; print("started",flush=True); '
                       'pathlib.Path('+repr(str(marker))+').write_text("ready"); time.sleep(60)']
            build = self.build(root)
            with patch.object(ci, 'COMMAND_TIMEOUT', 1), self.ready_then_wait(marker, command), self.assertRaises(subprocess.TimeoutExpired):
                build.run(command, process_only=True, expected=124)
            record = ci.read(root/'000.startup.json')
            self.assertTrue(record['timedOut'])
            self.assertEqual(record['exitCode'], 124)
            self.assertIsNotNone(record['actualReturnCode'])
            self.assertEqual(record['cleanup']['errors'], [])
            self.assertIn(b'started', (root/'000.stdout').read_bytes())

    def test_existing_evidence_and_spawn_errors_never_overwrite(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            build = self.build(root)
            (root/'000.stdout').write_bytes(b'original-failure')
            with self.assertRaises(FileExistsError):
                build.run([sys.executable, '-c', 'print("replacement")'])
            self.assertEqual((root/'000.stdout').read_bytes(), b'original-failure')
            with self.assertRaises(FileNotFoundError):
                build.run([str(root/'不存在的 程序')])
            record = ci.read(root/'001.command.json')
            self.assertIsNone(record['actualReturnCode'])
            self.assertEqual(record['executionError']['errorType'], 'FileNotFoundError')


class PipelinePlanning(unittest.TestCase):
    def plan(self, **kwargs):
        return ci.pipeline_plan('pull_request', 'refs/pull/12/merge', 'owner/xutils',
                                head_repository='owner/xutils', head_ref='feature', **kwargs)

    def test_only_same_pr_can_replace_its_previous_check(self):
        code = self.plan(paths=['xutils-go/cmd/sizex/main.go'])
        docs = self.plan(paths=['README.md'])
        self.assertEqual(docs['checks'], ['delivery'])
        self.assertEqual((code['targets'], docs['targets']), (['sizex'], []))
        self.assertTrue(code['cancelInProgress'])
        self.assertEqual(code['concurrencyGroup'], 'xutils-pr-refs/pull/12/merge')
        self.assertEqual(code['concurrencyGroup'], docs['concurrencyGroup'])
        fork = ci.pipeline_plan('pull_request', 'refs/pull/13/merge', 'owner/xutils',
                                head_repository='fork/xutils', head_ref='feature')
        self.assertNotEqual(code['concurrencyGroup'], fork['concurrencyGroup'])
        self.assertEqual(fork['scope'], 'contract')
        with self.assertRaisesRegex(ValueError, 'head'):
            ci.pipeline_plan('pull_request', 'refs/pull/13/merge', 'owner/xutils')

    def test_full_routes_cannot_fall_back_or_be_cancelled_by_light_route(self):
        def manual(ref, certification='candidate'):
            return ci.pipeline_plan('workflow_dispatch', ref, 'owner/xutils', certification=certification)
        candidate = manual('refs/heads/master')
        self.assertTrue(candidate['full'])
        self.assertNotEqual(self.plan()['concurrencyGroup'], candidate['concurrencyGroup'])
        with self.assertRaises(ValueError):
            manual('refs/heads/master', 'contract')
        self.assertFalse(candidate['cancelInProgress'])
        self.assertEqual({row['rid'] for row in candidate['platforms']}, {'linux-x64', 'win-x64'})
        self.assertTrue(all(candidate[s] for s in ('go', 'dotnet', 'cpp')))
        for ref in ('refs/heads/dev', 'refs/tags/pathx-v0.1.0'):
            with self.assertRaises(ValueError):
                ci.pipeline_plan('pull_request', ref, 'owner/xutils',
                                 head_repository='owner/xutils', head_ref='feature')
            with self.assertRaises(ValueError):
                manual(ref)
        for invalid in ('release', 'portable', 'candidate'):
            with self.assertRaises(ValueError):
                self.plan(certification=invalid)

    def test_product_filter_and_shared_inputs(self):
        all_tools = set(ci.DOTNET) | ci.GO | ci.CPP
        for path, expected in [
            ('README.md', set()), ('docs/tools/hashx.md', set()), ('xutils-dotnet/shared/XUtils.Cli/README.md', set()),
            ('xutils-dotnet/src/Whichx/App.cs', {'whichx'}),
            ('xutils-dotnet/tests/Gitwhy.ProbeHelper/Program.cs', {'gitwhy'}),
            ('xutils-dotnet/shared/XUtils.Cli/io.cs', set(ci.DOTNET)),
            ('global.json', set(ci.DOTNET)), ('scripts/go-quality.json', ci.GO),
            ('xutils-go/internal/dnsx/core/input.go', {'dnsx'}),
            ('xutils-go/internal/cli/data.go', {'sizex'}),
            ('xutils-go/internal/cliio/error.go', ci.GO), ('xutils-go/go.sum', ci.GO),
            ('xutils-cpp/apps/hashx/main.cpp', {'hashx'}),
            ('xutils-cpp/tests/watchfile/test.cpp', {'watchfile'}),
            ('xutils-cpp/libs/a.cpp', ci.CPP), ('xutils-cpp/vcpkg.json', ci.CPP),
            ('samples/generate.ps1', all_tools), ('scripts/smoke/cases/headx.ps1', {'headx'}),
            ('scripts/smoke/report.ps1', set()),
        ]:
            with self.subTest(path=path):
                plan = self.plan(paths=[path])
                self.assertEqual(set(plan['targets']), expected)
                self.assertEqual(plan['scope'], 'affected' if expected else 'contract')
                self.assertEqual(plan['platforms'], [dict(os='ubuntu-24.04', rid='linux-x64')])
                if path == 'scripts/smoke/report.ps1':
                    self.assertIn('ci-contract', plan['checks'])
        with self.assertRaisesRegex(ValueError, '基线'):
            self.plan(paths=None)

    def test_affected_execution_only_uses_registered_projects(self):
        for targets in ([], ['--help'], ['nonexistent'], {}, 'go', [5]):
            with patch.object(ci.subprocess, 'run') as run, self.assertRaises(ValueError):
                ci.test_affected(targets)
            run.assert_not_called()
        with patch.object(ci.subprocess, 'run') as run:
            ci.test_affected(['retryx', 'sizex', 'whichx', 'hashx', 'headx'])
            commands = [call.args[0] for call in run.call_args_list]
            self.assertEqual([cmd[0] for cmd in commands], ['pwsh', 'dotnet', 'go', 'cmake', 'cmake', 'ctest'])
            self.assertTrue(all(call.kwargs['check'] for call in run.call_args_list))
            self.assertEqual(commands[1][2].name, 'Whichx.Tests.csproj')
            self.assertIn('./internal/core/...', commands[2])
            self.assertIn('./internal/retryx/...', commands[2])
            self.assertNotIn('./...', commands[2])
            self.assertEqual(commands[-1][-2:], ('-R', '^(hashx|headx)_'))
        with patch.object(ci.subprocess, 'run') as run:
            ci.test_affected(sorted(ci.affected_tools(None)))
            commands = [call.args[0] for call in run.call_args_list]
            self.assertEqual(commands[1][2].name, 'XUtils.slnx')
            self.assertEqual(commands[2], ('go', 'test', './...'))
            self.assertNotIn('-R', commands[-1])
        with patch.object(ci.subprocess, 'run', side_effect=subprocess.CalledProcessError(3, 'pwsh')) as run:
            with self.assertRaises(subprocess.CalledProcessError):
                ci.test_affected(['retryx'])
            self.assertEqual(run.call_count, 1)

    def test_required_gate_rejects_all_wrong_and_missing_states(self):
        good = {key: dict(result='success') for key in ('contract', 'build', 'packages', 'consumer')}
        digest = '9' * 64
        self.assertTrue(ci.pipeline_gate(good, digest)['ok'])
        for invalid in ('', 'x' * 64, digest[:-1]):
            with self.assertRaises(ValueError):
                ci.pipeline_gate(good, invalid)
        with self.assertRaises(ValueError):
            ci.pipeline_gate(dict(good, release=dict(result='success')), digest)
        for key in good:
            for state in ('failure', 'cancelled', 'skipped', 'pending', None):
                bad = copy.deepcopy(good)
                bad[key]['result'] = state
                with self.subTest(key=key, state=state), self.assertRaises(ValueError):
                    ci.pipeline_gate(bad, digest)
            bad = copy.deepcopy(good)
            del bad[key]
            with self.assertRaises(ValueError):
                ci.pipeline_gate(bad, digest)

    def test_real_cli_routing_and_gate_propagate_failure(self):
        environment = dict(os.environ, GITHUB_EVENT_NAME='workflow_dispatch', GITHUB_REF='refs/heads/master',
                           GITHUB_REPOSITORY='owner/xutils', CERTIFICATION='candidate', SUMS_SHA='a'*64)
        for key in ('GITHUB_OUTPUT', 'GITHUB_STEP_SUMMARY', 'GITHUB_EVENT_PATH'):
            environment.pop(key, None)
        planned = subprocess.run([sys.executable, str(ROOT/'scripts/ci.py'), 'plan'], env=environment,
                                 capture_output=True, timeout=30)
        self.assertEqual(planned.returncode, 0, planned.stderr)
        self.assertTrue(json.loads(planned.stdout)['full'])
        results = {key:dict(result='success') for key in ('contract', 'build', 'packages', 'consumer')}
        for state, expected in (('success', 0), ('skipped', 1), ('failure', 1), ('cancelled', 1)):
            results['consumer']['result'] = state
            checked = subprocess.run([sys.executable, str(ROOT/'scripts/ci.py'), 'gate'],
                                     env=dict(environment, RESULTS=json.dumps(results)), capture_output=True, timeout=30)
            self.assertEqual(checked.returncode == 0, expected == 0, checked.stderr)
            self.assertEqual(b'a'*64 in checked.stdout, expected == 0)

    def test_document_only_route_and_bad_links(self):
        with tempfile.TemporaryDirectory() as directory, patch.object(ci, 'ROOT', Path(directory)):
            (ci.ROOT/'README.md').write_text('[用法](usage.md "工具说明")\n', encoding='utf-8')
            with self.assertRaisesRegex(ValueError, '链接'):
                ci.check_docs(['README.md'])
            (ci.ROOT/'usage.md').write_text('# 用法', encoding='utf-8')
            self.assertEqual(ci.check_docs(['README.md']), 1)
            with patch.object(ci.subprocess, 'run') as run, patch.object(ci, 'summary'):
                ci.contract_checks(dict(targets=[], checks=[], full=False), ['AGENTS.md'])
                run.assert_not_called()

    def test_only_source_master_can_start_candidate(self):
        import tomllib
        cfg = tomllib.loads((ROOT/'distribution.toml').read_text('utf-8'))
        good = dict(id=cfg['source_id'], owner=dict(id=cfg['owner_id']),
                    full_name=cfg['repo'], private=True, fork=False)
        with (changed_environment(GITHUB_EVENT_NAME='workflow_dispatch', GITHUB_REF='refs/heads/master',
                                  CERTIFICATION='candidate', GITHUB_EVENT_PATH='fixture',
                                  GITHUB_OUTPUT=None, GITHUB_RUN_ATTEMPT='1'),
              patch.object(ci, 'contract_checks') as checks, patch('builtins.print')):
            for changes in ({'id': 1}, {'owner':{'id':1}}, {'fork':True}, {'private':None}, {'full_name':'copy/x'}):
                with patch.object(ci, 'read', return_value={'repository': good | changes}), self.assertRaises(ValueError):
                    ci.main(['route', '--check'])
            with patch.object(ci, 'read', return_value={'repository':good}):
                with changed_environment(GITHUB_RUN_ATTEMPT='2'), self.assertRaises(ValueError):
                    ci.main(['route', '--check'])
                checks.assert_not_called()
                ci.main(['route', '--check'])
                self.assertTrue(checks.call_args.args[0]['full'])
            with patch.object(ci, 'read', return_value={'repository':good | {'private':False}}):
                ci.main(['route', '--check'])
                self.assertEqual(checks.call_count, 2)

    def test_contract_report_missing_or_skipped_check_is_fatal(self):
        with (tempfile.TemporaryDirectory() as directory, patch.object(ci, 'ROOT', Path(directory)),
              patch.object(ci.subprocess, 'run') as run, patch.object(ci, 'summary'), patch('builtins.print')):
            folder = ci.ROOT/'.ci-contract'
            folder.mkdir()
            plan = dict(targets=[], checks=['delivery'], full=False)
            for selected, state in [([], 'passed'), (['delivery'], 'not-run'), (['delivery'], 'missing')]:
                ci.write(folder/'report.json', dict(selected=selected, checks=[dict(id='delivery', status=state)]))
                with self.assertRaises(ValueError):
                    ci.contract_checks(plan, [])
            ci.write(folder/'report.json', dict(selected=['delivery'], checks=[dict(id='delivery', status='passed')]))
            run.return_value = subprocess.CompletedProcess([], 1)
            with self.assertRaises(subprocess.CalledProcessError):
                ci.contract_checks(plan, [])

    def test_usage_is_diagnostic_and_never_a_gate(self):
        jobs = dict(jobs=[dict(name='Linux', started_at='2026-12-19T08:00:00Z',
                               completed_at='2026-12-19T08:03:00Z')])
        artifacts = dict(artifacts=[dict(size_in_bytes=2**28)])
        with (changed_environment(GITHUB_REPOSITORY='owner/xutils', GITHUB_RUN_ID='123', GH_TOKEN='fixture'),
              patch.object(ci.urllib.request, 'urlopen', side_effect=[io.BytesIO(json.dumps(x).encode())
                                                                    for x in (jobs, artifacts)]),
              patch.object(ci, 'summary') as summary):
            ci.usage()
            self.assertIn('180 秒', summary.call_args.args[0])
            self.assertIn('6.00 GiB', summary.call_args.args[0])
        for failure in (OSError('offline'), http.client.IncompleteRead(b'partial', 100)):
            with (self.subTest(error=type(failure).__name__),
                  changed_environment(GITHUB_REPOSITORY='owner/xutils', GITHUB_RUN_ID='123', GH_TOKEN='fixture'),
                  patch.object(ci.urllib.request, 'urlopen', side_effect=failure) as network,
                  patch.object(ci, 'summary') as summary, patch('builtins.print') as output):
                ci.usage()
                network.assert_called_once()
                summary.assert_not_called()
                self.assertIn('::warning::', output.call_args.args[0])

    def test_dotnet_publish_keeps_aot_and_omits_windows_native_pdb_paths(self):
        build = ci.Build.__new__(ci.Build)
        build.net_driver = Path('driver')
        for platform in ('linux-x64', 'win-x64'):
            windows = platform == 'win-x64'
            with (self.subTest(platform=platform), patch.object(ci, 'WIN', windows),
                  patch.object(ci, 'RID', platform), patch.object(build, 'run') as run):
                build.publish_dotnet('project', 'dest')
                args, cwd = run.call_args.args
                self.assertEqual(cwd, build.net_driver)
                self.assertEqual(args[:9], ['dotnet', 'publish', 'project', '-c', 'Release', '-r', platform, '-o', 'dest'])
                self.assertIn('-p:PublishAot=true', args)
                self.assertIn('-p:RuntimeFrameworkVersion=10.0.15', args)
                self.assertIn('-p:TreatWarningsAsErrors=true', args)
                self.assertEqual('-p:NativeDebugSymbols=false' in args, windows)

    def test_cache_exact_hit_miss_and_environment_invalidation(self):
        identity = dict(platform='win-x64', architecture='x64', compiler={'version':'msvc-19'}, sdk='10.0.115',
                        runtime='10.0.15', triplets=['x64-windows-static', 'x64-windows'], baseline='a'*40,
                        manifests={'current':'a'}, nugetInputs={'project':'b'}, configuration='Release')
        original = ci.cache_keys(identity)
        self.assertTrue(original['vcpkgKey'].startswith('xutils-vcpkg-v2-'))
        self.assertTrue(ci.cache_keys(dict(identity, platform='linux-x64'))['vcpkgKey'].startswith('xutils-vcpkg-v1-'))
        cache = {original['nugetKey']:b'dependency', original['vcpkgKey']:b'abi-archive'}
        self.assertEqual(ci.cache_keys(copy.deepcopy(identity)), original)
        for field, value in dict(platform='linux-x64', compiler={'version':'msvc-20'}, sdk='10.0.116', runtime='10.0.16',
                                 triplets=['x64-windows'], baseline='b'*40, manifests={'current':'new'},
                                 nugetInputs={'project':'new'}, configuration='Debug').items():
            changed = copy.deepcopy(identity); changed[field] = value
            with self.subTest(field=field):
                keys = ci.cache_keys(changed)
                self.assertTrue(all(key not in cache for key in keys.values()))
        self.assertTrue(all(key not in {} for key in original.values()))
        workflow = (ROOT/'.github/actions/toolchain/action.yml').read_text(encoding='utf-8')
        self.assertNotIn('restore-keys:', workflow)
        self.assertNotIn('cache-hit', workflow)  # 命中与否从不跳过restore/build/认证。
        self.assertIn('clear;files,', workflow)
        self.assertEqual(workflow.count('uses: actions/cache@v6'), 2)


class StartupDiagnostics(unittest.TestCase):
    def build(self, directory):
        build = ci.Build.__new__(ci.Build)
        build.logs, build.commands = Path(directory), []
        build.performance_mode, build.runner, build.performance_records, build.sha = 'strict', {}, [], 'a'*40
        return build

    def test_diagnostics_outside_window_and_over_budget_evidence_survives(self):
        with tempfile.TemporaryDirectory() as temp:
            build, trace = self.build(temp), []
            times = iter([10.0, 10.002, 10.126])
            def clock():
                trace.append('clock')
                return next(times)
            def cpu():
                trace.append('parent-cpu')
                return 50
            def windows(child):
                self.assertIsNotNone(child.returncode)
                trace.append('GetProcessTimes')
                raise OSError('合成只读API失败')
            with patch.object(ci, 'WIN', True), patch.object(ci.time, 'monotonic', side_effect=clock), \
                 patch.object(ci.time, 'process_time_ns', side_effect=cpu), \
                 patch.object(ci, 'windows_process_times', side_effect=windows):
                build.run([sys.executable, '-c', "import os; os.write(1,b'version\\n'); os.write(2,b'raw-error\\n')"], process_only=True)
            self.assertEqual(trace, ['parent-cpu', 'clock', 'clock', 'clock', 'parent-cpu', 'GetProcessTimes'])
            record = ci.read(build.logs/'000.startup.json')
            self.assertEqual(record['exitCode'], 0)
            self.assertAlmostEqual(record['seconds'], .126)
            self.assertEqual(record['startupTiming']['errors'][0]['source'], 'GetProcessTimes')
            with self.assertRaisesRegex(ValueError, '超100ms预算'):
                ci.check_startup_timing(record['seconds'], record['startupTiming'], native_aot=True)
            self.assertEqual((build.logs/'000.stdout').read_bytes(), b'version\n')
            self.assertEqual((build.logs/'000.stderr').read_bytes(), b'raw-error\n')
            self.assertEqual(ci.read(build.logs/'commands.json')[0], record)

    def test_budget_boundary_and_diagnostic_failure_never_pass(self):
        good, bad = {'errors': []}, {'errors': [{'source': 'GetProcessTimes', 'message': '合成失败'}]}
        ci.check_startup_timing(.099999, good, native_aot=True)
        for seconds in (.1, .1268246):
            for timing in (good, bad):
                with self.subTest(seconds=seconds, timing=timing), self.assertRaisesRegex(ValueError, '超100ms预算'):
                    ci.check_startup_timing(seconds, timing, native_aot=True)
        with self.assertRaisesRegex(RuntimeError, '诊断失败'):
            ci.check_startup_timing(.02, bad, native_aot=True)
        with self.assertRaisesRegex(RuntimeError, '诊断失败'):
            ci.check_startup_timing(.02, bad, native_aot=False)
        # 其他技术栈没有借本诊断新增100ms产品预算。
        ci.check_startup_timing(.2, good, native_aot=False)

    def test_package_keeps_original_budget_failure_before_diagnostic_error(self):
        with tempfile.TemporaryDirectory() as temp:
            build = self.build(temp)
            binary = Path(temp)/'whichx'
            binary.write_bytes('仅测试包身份；不是真实产品'.encode())
            build.last_seconds = .1268246
            build.last_timing = dict(totalSeconds=.1268246, errors=[dict(source='GetProcessTimes', message='合成失败')])
            build.commands.append(dict(seconds=build.last_seconds, startupTiming=build.last_timing,
                                       stdoutSha256=ci.p.sha(b''), stderrSha256=ci.p.sha(b'')))
            with patch.object(build, 'run', return_value='whichx 0.6.5'), \
                 patch.object(build, 'net_licenses', return_value=([], {})), \
                 patch.object(ci.d, 'pe' if ci.WIN else 'elf', return_value={'symbolVersions': []}):
                with self.assertRaisesRegex(ValueError, '超100ms预算'):
                    build.package('whichx', binary, ci.HISTORY['whichx'][1], historic=True)

    def test_original_process_failure_survives_diagnostic_failure(self):
        with tempfile.TemporaryDirectory() as temp:
            build = self.build(temp)
            with patch.object(ci, 'WIN', True), patch.object(ci, 'windows_process_times', side_effect=OSError('合成查询失败')):
                with self.assertRaisesRegex(RuntimeError, '退出 7，期望 0'):
                    build.run([sys.executable, '-c', "import os; os.write(2,b'original\\n'); raise SystemExit(7)"], process_only=True)
            record = ci.read(build.logs/'000.startup.json')
            self.assertEqual(record['exitCode'], 7)
            self.assertEqual(record['startupTiming']['errors'][0]['source'], 'GetProcessTimes')
            self.assertEqual((build.logs/'000.stderr').read_bytes(), b'original\n')

    def test_non_windows_does_not_query_or_fabricate_windows_fields(self):
        with tempfile.TemporaryDirectory() as temp:
            build = self.build(temp)
            with patch.object(ci, 'WIN', False), patch.object(ci, 'windows_process_times') as query:
                build.run([sys.executable, '-c', 'pass'], process_only=True)
            query.assert_not_called()
            self.assertNotIn('windowsProcessTimes', build.last_timing)
            self.assertEqual(build.last_timing['errors'], [])

    def test_parent_cpu_diagnostic_failure_is_explicit(self):
        with tempfile.TemporaryDirectory() as temp:
            build = self.build(temp)
            with patch.object(ci.time, 'process_time_ns', side_effect=OSError('合成CPU采样失败')):
                build.run([sys.executable, '-c', 'pass'], process_only=True)
            self.assertEqual([item['source'] for item in build.last_timing['errors']], ['parent-cpu-before', 'parent-cpu-after'])
            self.assertNotIn('parentCpuSeconds', build.last_timing)
            with self.assertRaisesRegex(RuntimeError, '诊断失败'):
                ci.check_startup_timing(.02, build.last_timing, native_aot=True)


class PerformanceModes(unittest.TestCase):
    def environment(self, summary):
        return dict(GITHUB_ACTIONS='true', RUNNER_ENVIRONMENT='github-hosted', RUNNER_OS='Windows' if ci.WIN else 'Linux',
                    RUNNER_ARCH='X64', RUNNER_NAME='synthetic-runner\n::error::untrusted', GITHUB_RUN_ID='1234',
                    GITHUB_STEP_SUMMARY=str(summary), GITHUB_REF='refs/heads/synthetic-performance-test')

    @contextlib.contextmanager
    def hosted_environment(self, summary, overrides=None):
        # Windows清空/重建整个os.environ会丢原生环境中的空Git配置值；只恢复本例实际改动的键。
        values = {**self.environment(summary), **(overrides or {})}
        saved = {key: os.environ.get(key) for key in values}
        try:
            os.environ.update(values)
            yield
        finally:
            for key, value in saved.items():
                if value is None:
                    os.environ.pop(key, None)
                else:
                    os.environ[key] = value

    def prepare(self, base, mode, seconds, *, errors=None, process_error=False, oversize=False):
        build = ci.Build(base/'build', **({'performance_mode': mode} if mode else {}))
        binary = base/('synthetic'+ci.EXT)
        binary.write_bytes(fixtures.binary(ci.RID))
        if oversize:
            with binary.open('r+b') as stream:
                stream.truncate(15*1024*1024)
        original_run = build.run
        def run(command, **kwargs):
            if '--version' in command:
                if process_error:
                    return original_run([sys.executable, '-c', 'raise SystemExit(7)'], process_only=True)
                number = len(build.commands)
                build.last_seconds = seconds
                build.last_timing = dict(totalSeconds=seconds, popenSeconds=.001, waitSeconds=seconds-.001,
                                         parentCpuSeconds=0, errors=errors or [])
                raw = b'whichx 0.6.5\n'
                build.commands.append(dict(command=[str(binary), '--version'], cwd=str(ROOT), exitCode=0,
                                           seconds=seconds, startupTiming=build.last_timing,
                                           stdoutSha256=ci.p.sha(raw), stderrSha256=ci.p.sha(b'')))
                (build.logs/f'{number:03d}.stdout').write_bytes(raw)
                (build.logs/f'{number:03d}.stderr').write_bytes(b'')
                return raw.decode()
            if '--help' in command:
                return '合成帮助；本例只验证真实打包路径的性能路由'
            return original_run(command, **kwargs)
        build.run = run
        return build, binary

    def package(self, build, binary):
        # 仅模拟外部依赖采集与执行；真实执行Build.package、p.build及包读取，不能绕过性能路由。
        with patch.object(build, 'net_licenses', return_value=([], {})), \
             patch.object(ci.d, 'pe' if ci.WIN else 'elf', return_value={'symbolVersions': []}):
            build.package('whichx', binary, ci.HISTORY['whichx'][1], historic=True)

    @unittest.skipIf(ci.WIN, 'Linux 候选')
    def test_packaging_rejects_incompatible_elf_before_writing_package(self):
        with tempfile.TemporaryDirectory() as tmp:
            build, binary = self.prepare(Path(tmp), None, 0.01)
            with patch.object(ci.d, 'elf', return_value={'symbolVersions': ['GLIBCXX_3.4.34']}), \
                 self.assertRaisesRegex(ValueError, 'whichx.*GLIBCXX_3.4.34'):
                build.package('whichx', binary, ci.HISTORY['whichx'][1], historic=True)
            self.assertFalse(build.rows)

    def test_explicit_cli_mode_defaults_strict_and_workflow_opts_in(self):
        with patch.object(ci, 'Build') as build:
            ci.main(['build', '--output', 'synthetic-output'])
        build.assert_called_once_with(Path('synthetic-output'), performance_mode='strict')
        text = (ROOT/'.github/workflows/candidate.yml').read_text(encoding='utf-8')
        self.assertEqual(text.count('--performance-mode hosted-report'), 1)

    def test_hosted_mode_requires_actual_declared_hosted_environment(self):
        with tempfile.TemporaryDirectory() as temp:
            for key, value in [('GITHUB_ACTIONS', ''), ('RUNNER_ENVIRONMENT', 'self-hosted'),
                               ('RUNNER_ARCH', 'ARM64'), ('RUNNER_OS', 'unknown'), ('RUNNER_NAME', ''),
                               ('GITHUB_RUN_ID', 'not-a-run'), ('GITHUB_STEP_SUMMARY', '')]:
                with self.subTest(key=key), self.hosted_environment(Path(temp)/'summary', {key:value}):
                    with self.assertRaisesRegex(ValueError, '共享托管runner'):
                        ci.Build(Path(temp)/'must-not-exist', performance_mode='hosted-report')
                    self.assertFalse((Path(temp)/'must-not-exist').exists())

    def test_report_exceeded_continues_real_package_with_warning_and_fields(self):
        with tempfile.TemporaryDirectory() as temp:
            base, output = Path(temp), io.StringIO()
            with self.hosted_environment(base/'summary'):
                build, binary = self.prepare(base, 'hosted-report', .1848528)
                with contextlib.redirect_stdout(output):
                    self.package(build, binary)
            self.assertEqual(len(build.rows), 1)
            meta, payload, _ = ci.p.read_package(build.bundle/build.rows[0]['package'])
            performance = ci.p.loads(payload['dependencies.json'])['startupPerformance']
            self.assertEqual(performance['performanceStatus'], 'exceeded')
            self.assertEqual(performance['performanceMode'], 'hosted-report')
            self.assertEqual(performance['versionStartupMilliseconds'], 184.8528)
            report = ci.read(build.logs/'performance.json')['measurements'][0]
            self.assertEqual(report['performance'], performance)
            self.assertEqual(performance['totalWallSeconds'], .1848528)
            self.assertEqual(performance['certificationScope'], 'github-hosted-observation')
            self.assertFalse(performance['fixedEnvironmentCertified'])
            self.assertEqual(report['startupTiming']['totalSeconds'], .1848528)
            self.assertEqual(performance['runner']['RUNNER_ENVIRONMENT'], 'github-hosted')
            self.assertEqual(ci.read(build.logs/report['startupEvidence'])['performance'], performance)
            self.assertEqual((build.logs/report['stdout']).read_bytes(), b'whichx 0.6.5\n')
            self.assertEqual(output.getvalue().count('::warning '), 1)
            self.assertIn('184.8528ms >= 100ms', output.getvalue())
            self.assertNotIn('untrusted', output.getvalue())
            summary = (base/'summary').read_text(encoding='utf-8')
            self.assertIn('| hosted-report | 184.8528 | exceeded |', summary)
            self.assertNotIn('untrusted', summary)

    def test_report_passed_has_summary_without_warning(self):
        with tempfile.TemporaryDirectory() as temp:
            base, output = Path(temp), io.StringIO()
            with self.hosted_environment(base/'summary'):
                build, binary = self.prepare(base, 'hosted-report', .025)
                with contextlib.redirect_stdout(output):
                    self.package(build, binary)
            self.assertEqual(len(build.rows), 1)
            self.assertNotIn('::warning', output.getvalue())
            self.assertIn('| passed |', (base/'summary').read_text(encoding='utf-8'))

    def test_no_explicit_mode_still_rejects_in_hosted_environment(self):
        with tempfile.TemporaryDirectory() as temp:
            base = Path(temp)
            with self.hosted_environment(base/'summary'):
                build, binary = self.prepare(base, None, .1)
                with self.assertRaisesRegex(ValueError, '超100ms预算'):
                    self.package(build, binary)
            self.assertEqual(build.rows, [])
            report = ci.read(build.logs/'performance.json')['measurements'][0]
            self.assertEqual(report['performance']['performanceMode'], 'strict')
            self.assertEqual(report['performance']['performanceStatus'], 'exceeded')
            self.assertFalse((base/'summary').exists())

    def test_hosted_report_keeps_diagnostic_process_and_size_failures(self):
        for failure in ('diagnostic', 'process', 'size'):
            with self.subTest(failure=failure), tempfile.TemporaryDirectory() as temp:
                base, output = Path(temp), io.StringIO()
                errors = [dict(source='GetProcessTimes', message='合成诊断失败')] if failure=='diagnostic' else []
                with self.hosted_environment(base/'summary'):
                    build, binary = self.prepare(base, 'hosted-report', .184,
                                                 errors=errors, process_error=failure=='process', oversize=failure=='size')
                    expected = {'diagnostic': '诊断失败', 'process': '退出 7', 'size': '体积超规范预算'}[failure]
                    with contextlib.redirect_stdout(output), self.assertRaisesRegex((RuntimeError, ValueError), expected):
                        self.package(build, binary)
                self.assertEqual(build.rows, [])
                self.assertFalse(list((build.bundle/'historical-upgrade-fixtures').glob('*.zip')))
                self.assertNotIn('::warning', output.getvalue())


class RemoteReleaseTagTests(unittest.TestCase):
    repo = 'example/xutils'
    tag = 'pathx-v0.1.0'
    commit = 'a'*40
    outer = '1'*40
    inner = '2'*40

    def documents(self):
        return {
            f'repos/{self.repo}/git/ref/tags/{self.tag}': dict(ref='refs/tags/'+self.tag, object=dict(type='tag', sha=self.outer)),
            f'repos/{self.repo}/git/tags/{self.outer}': dict(sha=self.outer, tag=self.tag, object=dict(type='commit', sha=self.commit)),
        }

    def check(self, documents):
        return gate.remote_tag(self.repo, self.tag, self.commit, lambda endpoint:documents[endpoint])

    def test_exact_remote_annotated_commit(self):
        self.assertEqual(self.check(self.documents())['commit'], self.commit)
        documents = self.documents()
        documents[f'repos/{self.repo}/git/tags/{self.outer}']['object'] = dict(type='tag', sha=self.inner)
        documents[f'repos/{self.repo}/git/tags/{self.inner}'] = dict(sha=self.inner, tag='nested', object=dict(type='commit', sha=self.commit))
        self.assertEqual(len(self.check(documents)['chain']), 2)

    def test_moved_remote_tag_blocks_release(self):
        documents = self.documents()
        documents[f'repos/{self.repo}/git/tags/{self.outer}']['object']['sha'] = 'b'*40
        with self.assertRaisesRegex(ValueError, '已移动'):
            self.check(documents)

    def test_lightweight_and_unknown_objects_rejected(self):
        documents = self.documents()
        documents[f'repos/{self.repo}/git/ref/tags/{self.tag}']['object'] = dict(type='commit', sha=self.commit)
        with self.assertRaisesRegex(ValueError, '轻量'):
            self.check(documents)
        documents = self.documents()
        documents[f'repos/{self.repo}/git/tags/{self.outer}']['object']['type'] = 'tree'
        with self.assertRaisesRegex(ValueError, '未知'):
            self.check(documents)

    def test_remote_tag_cycle_rejected(self):
        documents = self.documents()
        documents[f'repos/{self.repo}/git/tags/{self.outer}']['object'] = dict(type='tag', sha=self.inner)
        documents[f'repos/{self.repo}/git/tags/{self.inner}'] = dict(sha=self.inner, tag='nested', object=dict(type='tag', sha=self.outer))
        with self.assertRaisesRegex(ValueError, '循环'):
            self.check(documents)

    def test_suite_binds_every_package_to_this_build_and_tag(self):
        tag = 'xutils-v2026.12.12'
        rows = [dict(tool=t, platform=rid, sourceCommit=self.commit, version='1.0.0',
                     package=t+rid, sha256='c'*64, historical=False)
                for t in set(ci.DOTNET)|ci.GO|ci.CPP for rid in ci.p.PLATFORMS]
        proof = dict(suiteTag=tag, ciSourceSha=self.commit, historicalUpgradeFixture=False)
        def package(*args, **kwargs):
            return dict(releaseKind='candidate'), {'provenance.json':ci.p.encoded(proof)}, 'c'*64
        with tempfile.TemporaryDirectory() as temp, patch.object(gate.p, 'read_package', package):
            folder = Path(temp)
            (folder/'index.json').write_bytes(b'{}')
            check = lambda: gate.verified_suite(folder, dict(artifacts=rows), tag, self.commit)
            self.assertEqual(len(check()['versions']), 30)
            for key, bad in [('suiteTag', None), ('ciSourceSha', 'd'*40), ('historicalUpgradeFixture', True)]:
                with patch.dict(proof, {key:bad}), self.assertRaises(ValueError):
                    check()
            with patch.dict(rows[-1], version='2.0.0'), self.assertRaises(ValueError):
                check()
            rows.pop()
            with self.assertRaises(ValueError):
                check()

    def test_candidate_packages_cannot_be_formal_release(self):
        with tempfile.TemporaryDirectory() as temp:
            bundle = Path(temp)
            (bundle/'index.json').write_text('{}', encoding='utf-8')
            rows = [dict(tool='pathx', version='0.1.0', tag=self.tag, platform=rid, historical=False,
                         sourceCommit=self.commit, tagCommit=self.commit, package=rid+'.zip', sha256='b'*64)
                    for rid in ('win-x64', 'linux-x64')]
            with patch.object(gate.p, 'verify_bundle', return_value=dict(artifacts=rows)), patch.object(gate.p, 'read_package', return_value=(dict(releaseKind='candidate'), {}, 'b'*64)):
                with self.assertRaisesRegex(ValueError, '候选包'):
                    gate.verified_release(bundle, self.tag, self.commit)
            with patch.object(gate.p, 'verify_bundle', return_value=dict(artifacts=rows)), patch.object(gate.p, 'read_package', return_value=(dict(releaseKind='release'), {}, 'b'*64)):
                self.assertEqual(len(gate.verified_release(bundle, self.tag, self.commit)['assets']), 2)

    def test_bundle_hash_identity_and_negative_control(self):
        obj = fixtures.PackageTests(); obj.setUp()
        try:
            bundle = obj.base/'bundle'; bundle.mkdir(); (bundle/'packages').mkdir()
            target = bundle/'packages/testx-0.1.0.zip'; target.write_bytes(obj.one.read_bytes())
            meta, _, _ = ci.p.read_package(target)
            row = {k:meta[k] for k in ('tool', 'version', 'platform', 'sourceCommit', 'tag', 'tagCommit', 'artifactSha256')}
            row.update(package='packages/'+target.name, sha256=ci.p.sha(target.read_bytes()), historical=False)
            ci.finish_bundle(bundle, [row], 1, 0)
            self.assertEqual(ci.p.verify_bundle(bundle, current=1, historical=0)['currentPackages'], 1)
            original = (bundle/'index.json').read_bytes()
            value = ci.p.loads(original); value['artifacts'][0]['sourceCommit'] = 'c'*40
            (bundle/'index.json').write_bytes(ci.p.encoded(value))
            with self.assertRaises(ValueError):
                ci.p.verify_bundle(bundle, current=1, historical=0)
            # 即使同步索引hash，来源与真实包不一致仍拒绝。
            sums = (bundle/'SHA256SUMS').read_text().replace(ci.p.sha(original), ci.p.sha((bundle/'index.json').read_bytes()))
            (bundle/'SHA256SUMS').write_text(sums)
            with self.assertRaises(ValueError):
                ci.p.verify_bundle(bundle, current=1, historical=0)
            (bundle/'index.json').write_bytes(original)
            ci.finish_bundle(bundle, [row], 1, 0)
            target.write_bytes(target.read_bytes()+b'F10 tampered')
            with self.assertRaises(ValueError):
                ci.p.verify_bundle(bundle, current=1, historical=0)
        finally:
            obj.doCleanups()


class PackageTamperControlTests(unittest.TestCase):
    def create_inputs(self, root):
        sha = os.environ.get('GITHUB_SHA') or subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip()
        inputs = root/'inputs'
        for rid in ('win-x64', 'linux-x64'):
            bundle = inputs/rid/'bundle'
            (bundle/'packages').mkdir(parents=True)
            (bundle/'historical-upgrade-fixtures').mkdir()
            rows = []
            items = [(tool, ci.source_version(tool), sha, False) for tool in sorted(set(ci.DOTNET)|ci.GO|ci.CPP)]
            items += [(tool, version, source, True) for tool, (version, source) in ci.HISTORY.items()]
            for tool, version, source, historic in items:
                exe = tool+('.exe' if rid == 'win-x64' else '')
                binary = fixtures.binary(rid)+tool.encode()
                meta = dict(format=2, tool=tool, version=version, platform=rid, sourceCommit=source,
                            tag=tool+'-v'+version, tagCommit=None, releaseKind='candidate',
                            executable=exe, artifactSha256=ci.p.sha(binary))
                proof = {key:meta[key] for key in ('tool', 'version', 'platform', 'sourceCommit', 'tag', 'tagCommit', 'artifactSha256')}
                proof['fixtureOnly'] = True
                payload = {exe:binary, 'LICENSE':b'MIT fixture', 'README.zh-CN.md':'合成单元夹具，不执行'.encode(),
                           'provenance.json':ci.p.encoded(proof), 'dependencies.json':b'{}', 'third-party.json':b'[]'}
                if tool == 'encx' and rid == 'win-x64':
                    payload.update({name:b'fixture' for name in ci.p.RELINK})
                if tool == 'watchfile' and rid == 'win-x64':
                    payload['libcrypto-3-x64.dll'] = b'fixture'
                relative = ('historical-upgrade-fixtures' if historic else 'packages')+f'/{tool}-{version}-{rid}.zip'
                digest = ci.p.build(meta, payload, bundle/relative)
                rows.append(dict(tool=tool, version=version, platform=rid, sourceCommit=source, tag=meta['tag'],
                                 tagCommit=None, artifactSha256=meta['artifactSha256'], package=relative, sha256=digest, historical=historic))
            ci.finish_bundle(bundle, rows, 30, 3)
        return inputs

    def test_real_aggregate_subprocess_hash_rejection_and_clean_recheck(self):
        # 单元夹具验证编排；Actions中本入口必须使用同轮原生构建的真实66包，不能用这些合成头。
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            inputs = self.create_inputs(root)
            evidence = root/'evidence'
            output = root/'bundle'
            ci.main(['tamper-check', '--inputs', str(inputs), '--output', str(evidence), '--bundle', str(output)])
            self.assertEqual(ci.p.verify_bundle(output)['currentPackages'], 60)
            with self.assertRaisesRegex(ValueError, '新目录'):
                ci.tamper_check(inputs, root/'ignored', bundle=output)
            self.check_detached(output, inputs, root)
            report = ci.read(evidence/'report.json')
            self.assertTrue(report['ok'])
            self.assertEqual([row['exitCode'] for row in report['commands']], [0, 1, 0])
            self.assertTrue(report['badPackageResult']['hashMismatch'])
            self.assertTrue(report['badPackageResult']['noPublishableIndex'])
            self.assertTrue(report['originalInputsUnchanged'])
            self.assertEqual(report['cleanIndexSha256Before'], report['cleanIndexSha256After'])
            self.assertNotEqual(report['tamper']['originalPackageSha256'], report['tamper']['badPackageSha256'])

    def check_detached(self, output, inputs, root):
        # 按工作流实际使用的清单校验片段验证篡改和附加脚本在执行前被拒绝。
        import textwrap
        source = (ROOT/'.github/workflows/candidate.yml').read_text(encoding='utf-8')
        code = textwrap.dedent(source.split('shell: python', 1)[1].split('run: |', 1)[1].split('      - name:', 1)[0])
        for rid in ci.p.PLATFORMS:
            folder = root / rid
            native = folder / 'bundle'
            shutil.copytree(inputs/rid/'bundle', native)
            digest = ci.p.sha((native/'SHA256SUMS').read_bytes())
            def verify():
                with changed_environment(NATIVE_SHA=digest, RUNNER_TEMP=str(folder)):
                    exec(code, {})
            verify()
            (native/'extra.py').write_bytes(b'unknown')
            with self.assertRaises(SystemExit):
                verify()
            (native/'extra.py').unlink()
            (native/'check-portable.py').write_bytes(b'changed')
            with self.assertRaises(SystemExit):
                verify()
            (native/'SHA256SUMS').write_bytes(b'changed')
            with self.assertRaises(SystemExit):
                verify()

    def test_bad_acceptance_or_unrelated_failure_never_passes_control(self):
        real_run = subprocess.run
        for code, stderr in ((0, b''), (1, b'unrelated failure')):
            with self.subTest(code=code), tempfile.TemporaryDirectory() as temp:
                root = Path(temp)
                inputs = self.create_inputs(root)
                evidence = root/'evidence'
                def run(command, **kwargs):
                    if '--inputs' in command and 'bad-inputs' in command[command.index('--inputs')+1]:
                        return subprocess.CompletedProcess(command, code, b'', stderr)
                    return real_run(command, **kwargs)
                with patch.object(ci.subprocess, 'run', side_effect=run):
                    with self.assertRaisesRegex(ValueError, '明确hash拒绝'):
                        ci.tamper_check(inputs, evidence, bundle=root/'bundle')
                self.assertFalse((root/'bundle').exists())
                self.assertFalse(ci.read(evidence/'report.json')['ok'])


if __name__ == '__main__':
    unittest.main(verbosity=2)
