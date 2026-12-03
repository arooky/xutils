"""F09真实Git负例与安装分类回归；不执行PATH中的测试伪目标。"""
import importlib.util
import json
import os
from pathlib import Path
import shutil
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


class InspectTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix='xutils-f09-')
        self.repo = Path(self.temp.name)
        self.git('init', '-b', 'master')
        self.git('config', 'user.name', 'F09回归')
        self.git('config', 'user.email', 'f09@example.invalid')
        self.git('config', 'commit.gpgSign', 'false')
        self.git('config', 'tag.gpgSign', 'false')
        self.write('docs/tools/hashx.md', '# hashx\n\n> 状态：v0.13.0 本地验收\n\n## 历史\n版本：0.1.0\n')
        self.write('xutils-cpp/apps/hashx/CMakeLists.txt', 'set(HASHX_VERSION_VALUE "0.13.0")\ntarget_compile_definitions(hashx PRIVATE HASHX_VERSION="${HASHX_VERSION_VALUE}")\n')
        self.write('docs/tools/timex.md', '# timex\n\n> 版本：v0.6.0 · 技术栈：C#\n')
        self.write('xutils-dotnet/src/Timex/Timex.csproj', '<Project><PropertyGroup><Version>0.6.0</Version></PropertyGroup></Project>')
        self.write('xutils-dotnet/src/Timex/Output/JsonOut.cs', 'const string ToolVersion = "0.6.0";')
        self.write('README.md', '## 工具状态（夹具）\n\n| hashx | 描述 | C++ | — | v0.13.0 当前 |\n| timex | 描述 | C# | Go | v0.6.0 当前 |\n')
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
        self.git('commit', '-m', 'test: F09夹具')

    def inspect(self, ref='HEAD'):
        r = subprocess.run([os.environ.get('F09_PWSH', 'pwsh'), '-NoProfile', '-File', str(ROOT / 'scripts/agent-workflow.ps1'), '-RepoRoot', str(self.repo), '-Ref', ref], capture_output=True, timeout=60)
        self.assertEqual(r.returncode, 0, r.stderr.decode('utf-8', errors='replace'))
        return {r['tool']: r for r in json.loads(r.stdout.decode('utf-8-sig'))['tools']}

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

    def test_readme_drift_and_missing_field(self):
        self.write('README.md', '## 工具状态（夹具）\n\n| hashx | 描述 | C++ | — | v0.12.0 旧版 |\n')
        self.commit()
        rows = self.inspect()
        self.assertIn('构建版本与 README 当前版本不一致', rows['hashx']['issues'])
        self.assertIn('无法提取 README 当前版本', rows['timex']['issues'])

    def test_duplicate_readme_row_is_rejected(self):
        with (self.repo / 'README.md').open('a', encoding='utf-8') as f:
            f.write('| hashx | 描述 | C++ | — | v0.12.0 重复旧版本 |\n')
        self.commit()
        self.assertIn('README 当前工具行重复', self.inspect()['hashx']['issues'])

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
        self.complete_baseline()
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

    def complete_baseline(self):
        self.write('docs/workflow/baseline.md', vi.render_baseline(list(self.inspect().values())))
        self.commit()

    def scoped_audit(self, scope='full'):
        with patch.object(vi, 'TOOLS', frozenset(('hashx', 'timex'))):
            return vi.audit(self.repo, 'HEAD', os.environ.get('F09_PWSH', 'pwsh'), scope)

    def test_source_scope_without_tags_passes_but_default_full_still_fails(self):
        self.complete_baseline()
        self.assertTrue(self.scoped_audit()['ok'])
        self.git('tag', '-d', 'hashx-v0.13.0', 'timex-v0.6.0')
        source = self.scoped_audit('source')
        self.assertTrue(source['ok'], source['issues'])
        self.assertEqual(source['certificationScope'], 'source-consistency-only')
        self.assertFalse(source['fullIndexCertified'])
        self.assertFalse(source['productDeliveryCertified'])
        self.assertFalse(source['checks']['localTagsAndMaster'])
        self.assertFalse(source['checks']['deliveryBaseline'])
        self.assertTrue(any('标签不存在' in issue for row in source['tools'] for issue in row['observedFullIndexIssues']))
        full = self.scoped_audit()
        self.assertFalse(full['ok'])
        self.assertTrue(any('标签不存在' in issue for issue in full['issues']))

    def test_wrong_fallback_fails_both_scopes(self):
        self.complete_baseline()
        self.write('xutils-cpp/apps/hashx/src/version.hpp', '#ifndef HASHX_VERSION\n#define HASHX_VERSION "0.12.0"\n#endif\n')
        self.commit()
        for scope in ('full', 'source'):
            with self.subTest(scope=scope):
                report = self.scoped_audit(scope)
                self.assertFalse(report['ok'])
                self.assertTrue(any('fallback=0.12.0' in issue and '版本来源不一致' in issue for issue in report['issues']))

    def test_source_scope_still_rejects_readme_drift(self):
        self.write('README.md', '## 工具状态（夹具）\n\n| hashx | 描述 | C++ | — | v0.12.0 旧版 |\n| timex | 描述 | C# | Go | v0.6.0 当前 |\n')
        self.commit()
        self.assertFalse(self.scoped_audit('source')['ok'])


class IndexAndInstallTests(unittest.TestCase):
    def test_generated_current_table_keeps_eight_columns_and_history_separate(self):
        row = {'tool': 'hashx', 'stack': 'cpp', 'effectiveVersion': '0.13.0',
               'effectiveSource': 'xutils-cpp/apps/hashx/CMakeLists.txt', 'designVersion': '0.13.0',
               'readmeVersion': '0.13.0', 'tag': 'hashx-v0.13.0', 'tagCommit': 'a' * 40,
               'mergedIntoMaster': True}
        table = vi.render_baseline([row])
        self.assertFalse(vi.baseline_issues(table + '\n### 历史\n0.1.0\n', [row]))
        self.assertEqual(len(table.splitlines()[-1].strip('|').split('|')), 8)
        self.assertNotIn('验收通过', table)

    def test_baseline_missing_and_drift(self):
        row = {'tool': 'hashx', 'effectiveVersion': '0.13.0', 'tag': 'hashx-v0.13.0', 'tagCommit': 'a' * 40, 'mergedIntoMaster': True}
        table = '## 版本与本地集成（当前交付索引）\n\n| hashx | C++ | 0.13.0 | 0.13.0 | 0.13.0 | `hashx-v0.13.0` | `' + 'a' * 40 + '` | 是 |\n\n### 历史\n0.1.0\n'
        self.assertFalse(vi.baseline_issues(table, [row]))
        self.assertTrue(vi.baseline_issues(table.replace('0.13.0', '0.12.0', 1), [row]))
        self.assertTrue(vi.baseline_issues('', [row]))
        self.assertTrue(vi.baseline_issues(table.replace('| 是 |', '| 否 |'), [row]))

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
