"""实际 Git 提交的版本来源、附注标签与安装分类回归。"""
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.dont_write_bytecode = True

ROOT = Path(__file__).resolve().parents[2]


def load(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


vi = load('vi', ROOT / 'scripts/version-index.py')
ins = load('ins', ROOT / 'scripts/installed-status.py')


class VersionTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix='xutils-versions-')
        self.repo = Path(self.temp.name)
        self.git('init', '-b', 'master', '--template=')
        self.git('config', 'core.hooksPath', '.git/empty-hooks')
        self.git('config', 'user.name', '版本回归')
        self.git('config', 'user.email', 'versions@example.invalid')
        self.git('config', 'commit.gpgSign', 'false')
        self.git('config', 'tag.gpgSign', 'false')
        self.write('distribution.toml', '[tools.versions]\nhashx="Hashx"\ntimex="Timex"\n')
        self.write('docs/tools/hashx.md', '# hashx\n\n> 状态：v0.13.0 本地验收\n\n## 历史\n版本：0.1.0\n')
        self.write('xutils-cpp/apps/hashx/CMakeLists.txt', 'set(HASHX_VERSION_VALUE "0.13.0")\ntarget_compile_definitions(hashx PRIVATE HASHX_VERSION="${HASHX_VERSION_VALUE}")\n')
        self.write('docs/tools/timex.md', '# timex\n\n> 版本：v0.6.0 · 技术栈：C#\n')
        self.write('xutils-dotnet/src/Timex/Timex.csproj', '<Project><PropertyGroup><Version>0.6.0</Version></PropertyGroup></Project>')
        self.write('xutils-dotnet/src/Timex/Output/JsonOut.cs', 'const string ToolVersion = "0.6.0";')
        self.commit()
        for t in ('hashx-v0.13.0', 'timex-v0.6.0'):
            self.git('tag', '-a', t, '-m', '回归标签')

    def tearDown(self):
        self.temp.cleanup()

    def git(self, *args):
        r = subprocess.run(['git', '-C', str(self.repo), *args], capture_output=True, timeout=30)
        self.assertEqual(r.returncode, 0, r.stderr.decode('utf-8', errors='replace'))
        return r.stdout.decode('utf-8').strip()

    def write(self, name, text):
        p = self.repo / name
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(text, encoding='utf-8')

    def commit(self):
        self.git('add', '.')
        self.git('commit', '-m', '测试版本声明')


    def scoped_audit(self, scope='full', ref='HEAD'):
        return vi.audit(self.repo, ref, scope)

    def test_catalog_belongs_to_requested_commit(self):
        self.write('distribution.toml', '[tools.versions]\nhashx="Hashx"\ntimex="Timex"\nnewtool="New"\n')
        self.assertTrue(self.scoped_audit('source')['ok'])
        self.commit()
        self.assertIn('newtool', str(self.scoped_audit('source')['issues']))
        self.write('docs/tools/newtool.md', '> 版本：v1.2.3\n')
        self.write('xutils-go/cmd/newtool/main.go', 'package main\n')
        self.write('xutils-go/internal/newtool/core/report.go', 'const Version = "1.2.3"\n')
        self.commit()
        self.assertTrue(self.scoped_audit('source')['ok'])
        before = self.scoped_audit('source', 'HEAD~2')
        self.assertTrue(before['ok'])
        self.assertEqual({r['tool'] for r in before['tools']}, {'timex', 'hashx'})

    def test_source_tree_without_catalog(self):
        self.write('distribution.toml', 'license="MIT"\n')
        self.commit()
        self.assertTrue(self.scoped_audit('source')['ok'])
        self.write('xutils-go/cmd/newtool/main.go', 'package main\n')
        self.commit()
        self.assertIn('newtool', str(self.scoped_audit('source')['issues']))

    def inspect(self, ref='HEAD'):
        return {row['tool']: row for row in self.scoped_audit(ref=ref)['tools']}

    def test_readme_and_historical_table_are_not_inputs(self):
        self.assertTrue(self.scoped_audit()['ok'])
        self.write('README.md', '## 示例\n\n| hashx | 示例 | v0.0.1 |\n')
        self.write('CHANGELOG.md', '历史记录')
        self.commit()
        for scope in ('source', 'full'):
            report = self.scoped_audit(scope)
            self.assertTrue(report['ok'], report['issues'])

    def test_design_version_uses_current_fields_not_historical_prose(self):
        files = {'xutils-go/internal/hashx/core/report.go': 'const (\n Version = "0.13.0"\n)\n'}
        for header in (
            '> 版本：v0.13.0\n> 历史版本：v0.12.0\n',
            '> 状态：设计中 · 技术栈：Go · 版本目标：0.13.0\n',
            '> 状态：v0.13.0 新能力 · 当前版本目标：0.13.0\n> 历史状态：v0.12.0\n',
        ):
            with self.subTest(header=header):
                row = vi.inspect_source('hashx', dict(files, **{'docs/tools/hashx.md': header}), [])
                self.assertEqual(row['designVersion'], '0.13.0')
                self.assertEqual(row['sourceIssues'], [])
        for header in (
            '> 历史版本：v0.13.0\n',
            '> 版本：v0.13.0 · 版本目标：0.12.0\n',
            '> 状态：v0.13.0 · 版本目标：错误值\n',
        ):
            with self.subTest(header=header):
                row = vi.inspect_source('hashx', dict(files, **{'docs/tools/hashx.md': header}), [])
                self.assertIsNone(row['designVersion'])
                self.assertTrue(row['sourceIssues'])

    def test_source_needs_no_master_or_tags(self):
        self.git('branch', '-m', 'topic')
        self.git('tag', '-d', 'hashx-v0.13.0', 'timex-v0.6.0')
        source = self.scoped_audit('source')
        self.assertTrue(source['ok'], source['issues'])
        self.assertIsNone(source['masterCommit'])
        self.assertFalse(source['fullIndexCertified'])
        self.assertFalse(source['productDeliveryCertified'])
        self.assertFalse(source['checks']['localTagsAndMaster'])
        self.assertTrue(all('tagCommit' not in row for row in source['tools']))
        with self.assertRaises(RuntimeError):
            self.scoped_audit()

    def test_untracked_edits_and_git_refs_do_not_mix(self):
        self.write('xutils-dotnet/src/Timex/Timex.csproj',
                   '<Project><PropertyGroup><Version>0.7.0</Version></PropertyGroup></Project>')
        self.assertEqual(vi.source_version('timex', self.repo), '0.7.0')
        self.assertEqual(self.inspect()['timex']['effectiveVersion'], '0.6.0')
        self.commit()
        self.assertIn('构建版本与设计版本不一致', self.inspect()['timex']['sourceIssues'])
        self.assertEqual(self.inspect('HEAD~1')['timex']['effectiveVersion'], '0.6.0')
        with self.assertRaises(RuntimeError):
            self.scoped_audit(ref='--help')

    def test_tool_set_and_unique_source(self):
        self.write('docs/tools/extra.md', '> 状态：v1.2.3\n')
        self.write('xutils-go/internal/hashx/core/report.go', 'Version = "0.13.0"')
        self.commit()
        report = self.scoped_audit('source')
        self.assertFalse(report['ok'])
        self.assertTrue(any('工具集合不一致' in issue for issue in report['issues']))
        self.assertTrue(any('hashx' in issue and '仅有一个' in issue for issue in report['issues']))
        with self.assertRaises(ValueError):
            vi.source_version('hashx', self.repo)

    def test_go_primary_and_duplicate_declarations(self):
        for name in ('sizex', 'waitx'):
            self.write(f'docs/tools/{name}.md', '> 版本：v0.2.0\n')
            folder = '' if name == 'sizex' else name + '/'
            self.write(f'xutils-go/internal/{folder}core/report.go',
                       'const (\n Version = "0.2.0"\n)\n// Version = "0.1.1"\n')
            self.assertEqual(vi.source_version(name, self.repo), '0.2.0')
        self.commit()
        for name in ('sizex', 'waitx'):
            self.assertFalse(self.inspect()[name]['sourceIssues'])
        path = 'xutils-go/internal/waitx/core/report.go'
        for value in ('Version = "0.2.0"\nVersion = "0.2.1"\n', 'Version = "0.2"\n'):
            self.write(path, value)
            self.commit()
            self.assertTrue(self.inspect()['waitx']['sourceIssues'])
            with self.assertRaises(ValueError):
                vi.source_version('waitx', self.repo)

    def test_go_constant_forms_preserve_uniqueness_and_ignore_comments(self):
        for declaration in ('const Version = "0.4.2"', 'const Version string = "0.4.2"',
                            'const (\n Version = "0.4.2"\n)', 'const (\n Version string = "0.4.2"\n)'):
            with self.subTest(declaration=declaration):
                issues = []
                source = '// const Version = "9.9.9"\n' + declaration
                self.assertEqual(vi.extract('retryx', 'go', source, issues), '0.4.2')
                self.assertEqual(issues, [])
                issues = []
                vi.extract('retryx', 'go', source + '\nconst Version = "0.4.2"\n', issues)
                self.assertIn('版本声明重复', issues)
        for expression in ('computedVersion', '"0.4.2" + "-preview"'):
            with self.subTest(expression=expression):
                issues = []
                source = 'const Version = ' + expression
                self.assertIsNone(vi.extract('retryx', 'go', source, issues))
                self.assertTrue(issues)
                issues = []
                vi.extract('retryx', 'go', 'const Version = "0.4.2"\n' + source, issues)
                self.assertIn('版本声明重复', issues)

    def test_cpp_injection_and_fallback(self):
        cases = [
            ('validcpp', '"0.1.0"', True, True, None),
            ('driftcpp', '"0.0.9"', True, True, '版本来源不一致'),
            ('nofallback', None, True, True, None),
            ('badfallback', 'UNKNOWN_TOKEN', True, True, '版本来源无法提取'),
            ('noinject', None, False, True, '实际注入关系'),
            ('novalue', None, True, False, '无法确定构建版本'),
        ]
        for name, fallback, inject, value, _ in cases:
            self.write(f'docs/tools/{name}.md', '> 版本目标：0.1.0\n')
            macro = name.upper() + '_VERSION'
            cmake = f'set({macro}_VALUE "0.1.0")\n' if value else ''
            cmake += ('' if inject else '# ') + f'target_compile_definitions(app PRIVATE {macro}="${{{macro}_VALUE}}")\n'
            self.write(f'xutils-cpp/apps/{name}/CMakeLists.txt', cmake)
            guard = f'#define {macro} {fallback}' if fallback else (
                f'#error 缺少版本注入\n// #define {macro} "0.0.1"\n/*\n#define {macro} "0.0.2"\n*/')
            self.write(f'xutils-cpp/apps/{name}/src/version.hpp', f'#ifndef {macro}\n{guard}\n#endif\n')
        self.commit()
        rows = self.inspect()
        for name, fallback, inject, value, problem in cases:
            with self.subTest(name=name):
                row = rows[name]
                self.assertEqual(row['effectiveVersion'], '0.1.0' if inject and value else None)
                definitions = [s['version'] for s in row['versionSources'] if s['role'] == 'fallback']
                self.assertEqual(definitions, [] if not fallback else [None if name == 'badfallback' else fallback.strip('"')])
                if problem:
                    self.assertEqual(sum(problem in issue for issue in row['sourceIssues']), 1)
                else:
                    self.assertFalse(row['sourceIssues'])

    def test_cli_utf8_output_and_no_overwrite(self):
        self.write('distribution.toml', '[tools.versions]\nhashx="Hashx"\ntimex="Timex"\nextra="Extra"\n')
        self.commit()
        command = [sys.executable, '-B', ROOT/'scripts/version-index.py', '--repo', self.repo, '--scope', 'source']
        env = dict(os.environ, PYTHONIOENCODING='cp936:strict', PYTHONUTF8='0')
        result = subprocess.run(command, capture_output=True, env=env, timeout=30)
        # 登记的 extra 没有构建入口或设计文档。
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertIn('工具集合不一致', json.loads(result.stdout.decode('utf-8'))['issues'][0])
        output = self.repo/'已有报告.json'
        output.write_bytes(b'existing')
        result = subprocess.run([*command, '--output', output], capture_output=True, timeout=30)
        self.assertEqual(result.returncode, 1)
        self.assertEqual(output.read_bytes(), b'existing')

    def test_bad_inventory_stops_before_probing(self):
        inventory = self.repo / 'inventory.json'
        output = self.repo / 'installed.json'
        for data in [dict(ok=False), dict(ok=True, scope='source', issues=[], tools=[])]:
            inventory.write_text(json.dumps(data), encoding='utf-8')
            result = subprocess.run([sys.executable, '-B', ROOT/'scripts/installed-status.py',
                                     '--inventory', inventory, '--output', output], capture_output=True, timeout=15)
            self.assertEqual(result.returncode, 2, result.stderr)
            self.assertFalse(output.exists())

    def test_source_object_ancestor_and_version_are_separate(self):
        commit = self.git('rev-parse', 'HEAD')
        inventory = {'tools': [{'tool': 'hashx', 'tagCommit': commit, 'stack': 'cpp', 'effectiveSource': 'xutils-cpp/apps/hashx/CMakeLists.txt'}]}
        entry = {'tool': 'hashx', 'sourceCommit': commit, 'version': '0.14.0'}
        status = ins.source_git_status(entry, inventory, self.repo / '.git')
        self.assertTrue(status['objectExists'])
        self.assertTrue(status['ancestor'])
        self.assertEqual(status['sourceVersion'], '0.13.0')
        self.assertFalse(status['versionMatches'])
        self.assertFalse(status['ok'])
        entry['sourceCommit'] = 'e' * 40
        self.assertFalse(ins.source_git_status(entry, inventory, self.repo / '.git')['objectExists'])

    def test_current_headers_and_historical_version(self):
        rows = self.inspect()
        self.assertEqual(rows['hashx']['designVersion'], '0.13.0')
        self.assertEqual(rows['timex']['designVersion'], '0.6.0')
        self.assertFalse(rows['hashx']['issues'])
        self.assertFalse(rows['timex']['issues'])

    def test_source_requires_commit_object_not_annotated_tag(self):
        commit = self.git('rev-parse', 'HEAD')
        inventory = {'tools': [{'tool': 'hashx', 'tagCommit': commit, 'stack': 'cpp',
                                'effectiveSource': 'xutils-cpp/apps/hashx/CMakeLists.txt'}]}
        entry = {'tool': 'hashx', 'sourceCommit': commit, 'version': '0.13.0'}
        status = ins.source_git_status(entry, inventory, self.repo / '.git')
        self.assertTrue(status['ok'], status)
        self.assertEqual(status['objectType'], 'commit')
        entry['sourceCommit'] = self.git('rev-parse', 'hashx-v0.13.0')
        status = ins.source_git_status(entry, inventory, self.repo / '.git')
        self.assertTrue(status['objectExists'])
        self.assertEqual(status['objectType'], 'tag')
        self.assertIsNone(status['ancestor'])
        self.assertFalse(status['ok'])

    def test_archive_requires_successful_nonblank_help_even_with_source_binding(self):
        artifact = self.repo / 'hashx'
        artifact.write_bytes(b'synthetic artifact, never executed')
        commit = self.git('rev-parse', 'HEAD')
        evidence = self.repo / 'build.json'
        evidence.write_text(json.dumps(dict(buildSha=commit, path=artifact.name, sha256=ins.sha256(artifact))))
        entry = dict(tool='hashx', platform=ins.PLATFORM, version='0.13.0', path=str(artifact),
                     sha256=ins.sha256(artifact), sourceCommit=commit, evidencePaths=[str(evidence)])
        inventory = dict(tools=[dict(tool='hashx', tagCommit=commit, stack='cpp',
                                     effectiveSource='xutils-cpp/apps/hashx/CMakeLists.txt')])
        model = dict(tool='hashx', version='0.13.0', ok=False, error=dict(code='invalid_option', message='无效选项'))
        for help_probe, accepted in [
            (dict(exitCode=0, stdout=' \t用法\r\n'), True),
            (dict(exitCode=0, stdout=''), False),
            (dict(exitCode=0, stdout=' \t\r\n\u3000', stderr='用法'), False),
            (dict(exitCode=1, stdout='用法'), False),
            (dict(exitCode=124, timedOut=True), False),
        ]:
            with self.subTest(help_probe=help_probe):
                responses = dict(versionProbe=dict(exitCode=0, stdout='hashx 0.13.0\n'), helpProbe=help_probe,
                                 jsonProbe=dict(exitCode=2, stdout=json.dumps(model)))
                with patch.object(ins, 'native', return_value=True), \
                        patch.object(ins, 'identity_probes', return_value=responses):
                    row = ins.archive_audit([entry], inventory, self.repo / '.git')[0]
                self.assertTrue(row['sourceBound'] and row['sameBinary'])
                self.assertEqual(row['identityOk'], accepted)
                self.assertEqual(row['verified'], accepted)
                self.assertEqual(row['status'], 'identity-verified' if accepted else 'identity-check-failed')
                self.assertEqual(row['helpProbe'], help_probe)

    def test_source_ignores_historical_comment_but_rejects_duplicate_declaration(self):
        source = 'xutils-cpp/apps/hashx/CMakeLists.txt'
        declaration = ('set(HASHX_VERSION_VALUE "0.13.0")\n'
                       'target_compile_definitions(hashx PRIVATE HASHX_VERSION="${HASHX_VERSION_VALUE}")\n')
        for prefix, expected in [('# set(HASHX_VERSION_VALUE "9.9.9")\n', True),
                                 ('set(HASHX_VERSION_VALUE "9.9.9")\n', False)]:
            with self.subTest(prefix=prefix):
                self.write(source, prefix + declaration)
                self.commit()
                commit = self.git('rev-parse', 'HEAD')
                inventory = {'tools': [{'tool': 'hashx', 'tagCommit': commit, 'stack': 'cpp',
                                        'effectiveSource': source}]}
                entry = {'tool': 'hashx', 'sourceCommit': commit, 'version': '0.13.0'}
                status = ins.source_git_status(entry, inventory, self.repo / '.git')
                self.assertEqual(status['ok'], expected, status)
                self.assertEqual(status['versionMatches'], expected, status)
                if expected:
                    self.assertEqual(status['sourceVersion'], '0.13.0')

    def test_header_conflict_and_parse_failure(self):
        self.write('docs/tools/hashx.md', '# hashx\n\n> 状态：v0.12.0 · 版本目标：0.13.0\n')
        self.write('docs/tools/timex.md', '# timex\n\n## 历史\n版本：0.6.0\n')
        self.commit()
        rows = self.inspect()
        self.assertIn('设计头部状态与版本目标不一致', rows['hashx']['issues'])
        self.assertIn('无法提取设计版本', rows['timex']['issues'])

    def test_missing_and_lightweight_tags(self):
        self.git('tag', '-d', 'hashx-v0.13.0', 'timex-v0.6.0')
        self.git('tag', 'timex-v0.6.0')
        rows = self.inspect()
        self.assertIn('本地目标标签不存在或无法读取', rows['hashx']['issues'])
        self.assertIn('本地目标标签不是附注标签', rows['timex']['issues'])

    def test_unmerged_tag(self):
        self.git('switch', '-c', 'unmerged')
        self.write('orphan.txt', '仅分支存在')
        self.commit()
        self.git('tag', '-d', 'hashx-v0.13.0')
        self.git('tag', '-a', 'hashx-v0.13.0', '-m', '未合入')
        self.git('switch', 'master')
        self.assertIn('本地目标标签未合入 master', self.inspect()['hashx']['issues'])

    def test_tag_on_wrong_version_commit(self):
        old = self.git('rev-parse', 'HEAD')
        self.write('xutils-cpp/apps/hashx/CMakeLists.txt', 'set(HASHX_VERSION_VALUE "0.14.0")\ntarget_compile_definitions(hashx PRIVATE HASHX_VERSION="${HASHX_VERSION_VALUE}")\n')
        self.commit()
        self.git('tag', '-a', 'hashx-v0.14.0', old, '-m', '故意错挂已合入提交')
        self.assertIn('目标标签中的构建版本不一致', self.inspect()['hashx']['issues'])

    def test_json_source_drift_and_parse_failure(self):
        self.write('xutils-dotnet/src/Timex/Output/JsonOut.cs', 'const string ToolVersion = "0.5.0";')
        self.write('xutils-cpp/apps/hashx/CMakeLists.txt', 'set(HASHX_VERSION_VALUE invalid)')
        self.commit()
        rows = self.inspect()
        self.assertTrue(any('版本来源不一致' in s for s in rows['timex']['issues']))
        self.assertIn('无法确定构建版本', rows['hashx']['issues'])

    def generated_dotnet(self):
        self.write('xutils-dotnet/src/Timex/Timex.csproj', '<Project><PropertyGroup><Version>0.6.0</Version><XutilsGenerateToolVersion>true</XutilsGenerateToolVersion></PropertyGroup></Project>')
        self.write('xutils-dotnet/src/Timex/Output/JsonOut.cs', 'const string ToolVersion = global::XUtils.Build.ToolVersion.Value;')
        self.write('xutils-dotnet/Directory.Build.targets', (ROOT / 'xutils-dotnet/Directory.Build.targets').read_text(encoding='utf-8'))

    def test_generated_version_and_historical_literal_are_both_understood(self):
        historical = self.git('rev-parse', 'HEAD')
        self.generated_dotnet()
        self.commit()
        row = self.inspect()['timex']
        self.assertFalse(row['issues'], row['issues'])
        source = next(source for source in row['versionSources'] if source['role'] == 'json')
        self.assertEqual(source['version'], '0.6.0')
        self.assertEqual(source['derivation'], 'build-constant')
        self.assertTrue(source['verified'])
        old = self.inspect(historical)['timex']
        self.assertFalse(old['issues'], old['issues'])
        self.assertTrue(all('derivation' not in source for source in old['versionSources']))
        for scope in ('source', 'full'):
            report = self.scoped_audit(scope)
            self.assertTrue(report['ok'], report['issues'])
            self.assertEqual(len(report['buildConstantSources']), 1)
            self.assertTrue(report['buildConstantSources'][0]['verified'])

    def test_generated_version_requires_opt_in_and_generator(self):
        self.generated_dotnet()
        (self.repo / 'xutils-dotnet/Directory.Build.targets').unlink()
        self.commit()
        self.assertTrue(any('实际生成关系' in issue for issue in self.inspect()['timex']['sourceIssues']))
        self.generated_dotnet()
        path = self.repo / 'xutils-dotnet/src/Timex/Timex.csproj'
        path.write_text(path.read_text().replace('<XutilsGenerateToolVersion>true</XutilsGenerateToolVersion>', ''), encoding='utf-8')
        self.commit()
        self.assertTrue(any('实际生成关系' in issue for issue in self.inspect()['timex']['sourceIssues']))

    def test_generated_version_rejects_wrong_template_and_missing_compile_link(self):
        self.generated_dotnet()
        path = self.repo / 'xutils-dotnet/Directory.Build.targets'
        original = path.read_text(encoding='utf-8')
        for replacement in (original.replace('&quot;$(Version)&quot;', '&quot;0.5.0&quot;'),
                            original.replace('<Compile Include="$(_XutilsToolVersionFile)" />', '')):
            path.write_text(replacement, encoding='utf-8')
            self.commit()
            self.assertTrue(any('实际生成关系' in issue for issue in self.inspect()['timex']['sourceIssues']))

    def test_generated_version_rejects_duplicate_project_version_and_old_literal(self):
        self.generated_dotnet()
        path = self.repo / 'xutils-dotnet/src/Timex/Timex.csproj'
        original = path.read_text(encoding='utf-8')
        path.write_text(original.replace('</Version>', '</Version><Version>0.5.0</Version>', 1), encoding='utf-8')
        self.commit()
        self.assertTrue(any('实际生成关系' in issue for issue in self.inspect()['timex']['sourceIssues']))
        path.write_text(original, encoding='utf-8')
        self.write('xutils-dotnet/src/Timex/Output/JsonOut.cs', 'const string ToolVersion = "0.5.0";')
        self.commit()
        issues = self.inspect()['timex']['sourceIssues']
        self.assertTrue(any('独立版本字面量' in issue for issue in issues))
        self.assertTrue(any('版本来源不一致' in issue for issue in issues))

    def test_wrong_fallback_fails_both_scopes(self):
        self.write('xutils-cpp/apps/hashx/src/version.hpp', '#ifndef HASHX_VERSION\n#define HASHX_VERSION "0.12.0"\n#endif\n')
        self.commit()
        for scope in ('full', 'source'):
            with self.subTest(scope=scope):
                report = self.scoped_audit(scope)
                self.assertFalse(report['ok'])
                self.assertTrue(any('fallback=0.12.0' in issue and '版本来源不一致' in issue for issue in report['issues']))


class InstallTests(unittest.TestCase):
    def test_archive_identity_checks_json_outcome_without_certifying_source(self):
        with tempfile.TemporaryDirectory(prefix='xutils-json-identity-') as d:
            artifact = Path(d) / 'pathx.exe'
            artifact.write_bytes('身份测试夹具，不执行'.encode('utf-8'))
            entry = dict(tool='pathx', platform=ins.PLATFORM, version='0.8.6',
                         path=str(artifact), sha256=ins.sha256(artifact))
            responses = dict(versionProbe=dict(exitCode=0, stdout='pathx 0.8.6\n'),
                             helpProbe=dict(exitCode=0, stdout='用法与帮助'))
            for code, ok, error, accepted in [(0, True, None, True),
                                               (1, False, dict(code='failed', message='查询失败'), False)]:
                with self.subTest(exitCode=code):
                    responses['jsonProbe'] = dict(exitCode=code, stdout=json.dumps(
                        dict(tool='pathx', version='0.8.6', ok=ok, error=error)))
                    with patch.object(ins, 'native', return_value=True), \
                            patch.object(ins, 'identity_probes', return_value=responses):
                        row = ins.archive_audit([entry])[0]
                    self.assertEqual(row['identityOk'], accepted)
                    self.assertFalse(row['verified'])
                    self.assertFalse(row['sourceBound'])
                    self.assertEqual(row['jsonProbe']['exitCode'], code)
                    self.assertEqual(row['status'], 'identity-verified-source-unproven' if accepted
                                     else 'identity-check-failed')

    def test_probe_requires_a_complete_successful_inventory(self):
        items = [dict(tool=t, effectiveVersion='0.1.2') for t in sorted(ins.TOOLS)]
        data = dict(ok=True, commit='a'*40, scope='source', issues=[], tools=items)
        self.assertTrue(ins.valid_inventory(data))
        for change in (dict(ok=False), dict(commit=None), dict(commit='a'*7), dict(issues=['冲突'])):
            self.assertFalse(ins.valid_inventory(data | change))
        for change in (dict(tool=[]), dict(tool=items[1]['tool']), dict(effectiveVersion=1),
                       dict(effectiveVersion='1.2'), dict(effectiveVersion={})):
            self.assertFalse(ins.valid_inventory(data | dict(tools=[items[0] | change, *items[1:]])))

    def test_same_version_is_not_provenance(self):
        self.assertEqual(ins.provenance('a' * 64, 'hashx', []), ('insufficient-evidence', []))
        row = {'tool': 'hashx', 'platform': ins.PLATFORM, 'verified': True, 'sha256': 'b' * 64, 'path': '/archive/hashx'}
        self.assertEqual(ins.provenance('a' * 64, 'hashx', [row])[0], 'archive-mismatch')
        self.assertEqual(ins.provenance('b' * 64, 'hashx', [row])[0], 'archive-match')
        row['verified'] = False
        self.assertEqual(ins.provenance('b' * 64, 'hashx', [row])[0], 'insufficient-evidence')

    def test_unrecognized_inventory_never_executes(self):
        with patch.object(ins, 'probe') as probe:
            with self.assertRaises(ValueError):
                ins.installed_audit({'tools': [{'tool': 'powershell', 'effectiveVersion': '0.1.0'}]}, [])
            probe.assert_not_called()

    def test_missing_path_and_invalid_version(self):
        inventory = {'tools': [{'tool': 'hashx', 'effectiveVersion': '0.13.0'}]}
        with patch.object(ins, 'locate_external', return_value=None), patch.object(ins, 'probe') as probe:
            self.assertEqual(ins.installed_audit(inventory, [])[0]['status'], 'not-on-external-path')
            probe.assert_not_called()
        self.assertIsNone(ins.version({'stdout': 'hashx 0.13.0', 'exitCode': 1}, 'hashx'))
        self.assertIsNone(ins.version({'stdout': 'unknown 0.13.0', 'exitCode': 0}, 'hashx'))

    def test_empty_relative_path_is_not_cwd(self):
        with tempfile.TemporaryDirectory(prefix='xutils-f09-path-') as d:
            name = 'hashx.exe' if os.name == 'nt' else 'hashx'
            p = Path(d) / name
            p.write_bytes(b'never execute')
            p.chmod(0o700)
            before = Path.cwd()
            try:
                os.chdir(d)
                self.assertIsNone(ins.locate_external('hashx', os.pathsep + '.' + os.pathsep + 'relative'))
                self.assertEqual(ins.locate_external('hashx', d), str(p))
            finally:
                os.chdir(before)

    def test_unrelated_evidence_is_not_source_binding(self):
        entry = {'sha256': 'a' * 64, 'sourceCommit': 'b' * 40, 'path': '/archive/hashx'}
        unrelated = {'buildSha': 'c' * 40, 'artifacts': [{'path': '/archive/hashx', 'sha256': 'a' * 64}], 'other': {'buildSha': 'b' * 40}}
        self.assertFalse(ins.binding_record(unrelated, entry))
        self.assertFalse(ins.binding_record({'buildSha': 'b' * 40, 'artifacts': [{'path': '/other/ownx', 'sha256': 'a' * 64}]}, entry))
        self.assertTrue(ins.binding_record({'buildSha': 'b' * 40, 'artifacts': [{'path': '/archive/hashx', 'sha256': 'a' * 64}]}, entry))

    def test_archive_hash_mismatch_never_executes(self):
        with tempfile.TemporaryDirectory(prefix='xutils-f09-artifact-') as d:
            p = Path(d) / 'hashx.exe'
            p.write_bytes(b'F09 fixture, never execute')
            with patch.object(ins, 'probe') as probe:
                rows = ins.archive_audit([{'tool': 'hashx', 'platform': ins.PLATFORM, 'path': str(p), 'sha256': 'a' * 64}])
                self.assertEqual(rows[0]['status'], 'artifact-hash-mismatch')
                probe.assert_not_called()


if __name__ == '__main__':
    unittest.main(verbosity=2)
