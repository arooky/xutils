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

    def query(self, *args, expected=0, script=None, env=None):
        command = [os.environ.get('F09_PWSH', 'pwsh'), '-NoProfile', '-File',
                   str(script or ROOT / 'scripts/agent-workflow.ps1'), '-RepoRoot', str(self.repo), '-Ref', 'HEAD', *args]
        result = subprocess.run(command, capture_output=True, timeout=60, env=env,
                                creationflags=subprocess.CREATE_NO_WINDOW if os.name == 'nt' else 0)
        self.assertEqual(result.returncode, expected, result.stderr.decode('utf-8'))
        if expected:
            return result
        try:
            text = result.stdout.decode('utf-8-sig', errors='strict')
            return json.loads(text)
        except (UnicodeDecodeError, json.JSONDecodeError) as error:
            # 失败原bytes与解码阶段必须可复查，不用替换字符将坏JSON伪装成功。
            folder = Path(os.environ.get('T12_FAILURE_BYTES', tempfile.gettempdir()))
            folder.mkdir(parents=True, exist_ok=True)
            (folder / ('t12-' + type(error).__name__ + '.stdout.bin')).write_bytes(result.stdout)
            raise

    def runtime(self, tasks, schema=2):
        path = self.repo / '.git/xutils-workflow/state.json'
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps({'schemaVersion': schema, 'tasks': tasks}, ensure_ascii=False), encoding='utf-8')
        return path

    def task(self, task_id='a', stage='developing'):
        return dict(taskId=task_id, batchId='fixture', tool='fixture', owner='中文 空格 \"反斜杠\\ 非BMP😀',
                    stage=stage, kind='workflow', branch='codex/' + task_id,
                    worktree=str(self.repo / '自有 空格😀'), coordinatorWorktree=str(self.repo / '自有 空格😀'),
                    taskRecord=str(self.repo / '记录.md'), pending=None,
                    token='不可输出SECRET', checks=[dict(id='gate', command='不可输出SECRET', evidencePath=str(self.repo / 'missing.log'))],
                    review={'summary': '不可输出SECRET'}, recoveryHistory=['不可输出SECRET'],
                    authorization='不可输出SECRET', env={'secret': '不可输出SECRET'})

    def test_query_default_full_and_versions_same_parser(self):
        full = self.query()
        self.assertEqual(full, self.query('-InspectScope', 'full'))
        # 同夹具真实旧脚本full结果规范化相等，不只检查字段名。
        legacy = self.repo / 'legacy'
        legacy.mkdir()
        for name in ('agent-workflow.ps1','agent-workflow-closeout.ps1'):
            old = subprocess.check_output(['git','-C',str(ROOT),'show','1c0748cd:scripts/'+name])
            (legacy/name).write_bytes(old)
        self.assertEqual(self.query(script=legacy/'agent-workflow.ps1'), self.query())

        self.assertNotIn('inspectScope', full)
        self.assertEqual(set(full), {'ref','commit','masterCommit','repoRoot','commonDir','worktrees','dirty','remotes','toolchains','tools','runtimeExists','runtimeTasks','runtimeError','portableProofs','localStatus'})
        versions = self.query('-InspectScope', 'versions')
        self.assertEqual(versions['tools'], full['tools'])
        self.assertEqual(set(versions), {'inspectScope','ref','commit','masterCommit','repoRoot','tools'})
        self.assertIsInstance(versions['tools'], list)
        self.assertEqual(versions['tools'][0]['verification'], '未复验')
        self.assertEqual(versions['tools'][0]['remoteRelease'], '未验证')
        # 零/一/多元素必须都是JSON数组，防止PowerShell管道解包改变模型。
        for count in (1, 0):
            self.git('rm', 'docs/tools/timex.md' if count else 'docs/tools/hashx.md')
            self.commit()
            result = self.query('-InspectScope', 'versions')
            self.assertIsInstance(result['tools'], list)
            self.assertEqual(len(result['tools']), count)
            self.assertEqual(result['tools'], self.query()['tools'])

    def test_tasks_missing_corrupt_empty_runtime_are_distinct(self):
        absent = self.query('-InspectScope', 'tasks', '-TaskId', 'unknown')
        self.assertFalse(absent['runtimeExists'])
        self.assertIsNone(absent['selection']['totalRuntimeTasks'])
        self.assertIsNone(absent['selection']['selectedTaskCount'])
        self.assertEqual(absent['selection']['notFoundTaskIds'], [])
        self.assertFalse((self.repo / '.git/xutils-workflow').exists())
        path = self.runtime({})
        empty = self.query('-InspectScope', 'tasks', '-TaskId', 'unknown')
        self.assertEqual(empty['selection']['notFoundTaskIds'], ['unknown'])
        self.assertEqual(empty['selection']['totalRuntimeTasks'], 0)
        self.assertEqual(empty['selection']['selectedTaskCount'], 0)
        path.write_bytes(b'{broken')
        bad = self.query('-InspectScope', 'tasks')
        self.assertEqual(bad['localStatus'], 'runtime-invalid')
        self.assertIsNotNone(bad['runtimeError'])
        self.assertIsNone(bad['selection']['totalRuntimeTasks'])
        self.assertIsNone(bad['selection']['selectedTaskCount'])
        self.assertEqual(path.read_bytes(), b'{broken')

    def test_tasks_filters_whitelist_and_layers_v1_v2(self):
        Path(self.task()['worktree']).mkdir()  # 真实残留目录，不能把不存在路径误断言成未清理。
        for schema in (1, 2):
            with self.subTest(schema=schema):
                active = self.task('a')
                active['closeout'] = dict(stage='claimed', pending={'command': '不可输出SECRET'},
                                         checks=active['checks'], review=active['review'], recoveryHistory=['不可输出SECRET'], cleanupResources=[])
                if schema == 2:
                    active['protocolVersion'] = 2
                released = self.task('b', 'released')
                self.runtime({'b': released, 'a': active}, schema)
                all_tasks = self.query('-InspectScope', 'tasks')
                self.assertEqual([t['taskId'] for t in all_tasks['runtimeTasks']], ['a','b'])
                selected = self.query('-InspectScope', 'tasks', '-TaskId', 'a')
                self.assertEqual(selected['selection']['totalRuntimeTasks'], 2)
                self.assertEqual(selected['selection']['selectedTaskCount'], 1)
                task = selected['runtimeTasks'][0]
                self.assertEqual(task['owner'], active['owner'])
                self.assertIs(task['pending'], False)
                self.assertIs(task['closeout']['pending'], True)
                self.assertEqual(set(task['closeout']), {'stage','pending','deliveryProof','evidenceAvailability'})
                self.assertNotIn('不可输出SECRET', json.dumps(selected, ensure_ascii=False))
                self.assertEqual(task['deliveryProof']['status'], 'not-merged')
                self.assertFalse(task['evidenceAvailability'][0]['originalAvailable'])
                self.assertFalse(task['localCleanup']['verified'])  # b仍复用同路径，不凭筛选结果称可删。
                self.assertEqual([t['taskId'] for t in self.query('-InspectScope','tasks','-ActiveOnly')['runtimeTasks']], ['a'])
                self.assertEqual(len(self.query('-InspectScope','tasks','-ActiveOnly:$false')['runtimeTasks']), 2)
                self.assertEqual(self.query('-InspectScope','tasks','-TaskId','A')['selection']['notFoundTaskIds'], ['A'])
                self.assertNotIn('overall', selected)
                self.assertNotIn('tools', selected)
                self.assertNotIn('portableProofs', selected)

    def test_selected_released_path_reuse_uses_unselected_active_identity(self):
        reused = self.repo / '复用 空格😀'
        self.git('worktree', 'add', '-b', 'codex/b', str(reused))
        try:
            old, current = self.task('a', 'released'), self.task('b')
            for task in (old,current):
                task.update(worktree=str(reused),coordinatorWorktree=str(reused))
            self.runtime({'a':old,'b':current})
            result = self.query('-InspectScope','tasks','-TaskId','a')
            self.assertIsNone(result['runtimeError'])
            cleanup = result['runtimeTasks'][0]['localCleanup']
            self.assertTrue(cleanup['verified'])
            self.assertTrue(cleanup['worktrees'][0]['reusedByOtherTask'])
            self.assertTrue(cleanup['worktrees'][0]['attributedToOtherTask'])
            self.assertEqual(cleanup['worktrees'][0]['classification'], 'reused-by-other-task')
        finally:
            self.git('worktree','remove',str(reused))

    def test_query_invalid_combinations_exit_one(self):
        for args in [('-InspectScope','bogus'), ('-InspectScope',''), ('-TaskId','a'),
                     ('-InspectScope','versions','-ActiveOnly'), ('-InspectScope','tasks','-TaskId',''),
                     ('-InspectScope','tasks','-TaskId',' a'), ('-InspectScope','tasks','-TaskId','a,b'),
                     ('-InspectScope','tasks','-TaskId','a','-ActiveOnly:$false'),
                     ('-Action','Claim','-InspectScope','full'), ('-Action','Update','-ActiveOnly:$false')]:
            with self.subTest(args=args):
                failed = self.query(*args, expected=1)
                self.assertEqual(failed.stdout, b'')
                self.assertTrue(failed.stderr)
        self.assertEqual(self.query('-Action','inspect','-InspectScope','tasks')['inspectScope'], 'tasks')

    def test_query_calls_do_not_collect_unrelated_or_unselected(self):
        # 从真实文件AST载入实际函数，桩只作为禁止调用/选中调用记录，不另写查询实现。
        driver = self.repo / 'scope-probe.ps1'
        driver.write_text(r'''param([string]$RepoRoot,[string]$Ref,[string]$InspectScope,[string]$TaskId)
$ErrorActionPreference='Stop'; Set-StrictMode -Version Latest
$script:Utf8=[Text.UTF8Encoding]::new($false); [Console]::OutputEncoding=$script:Utf8
$source=__SOURCE__
. (Join-Path (Split-Path $source) 'agent-workflow-closeout.ps1')
$tokens=$null;$errors=$null;$ast=[Management.Automation.Language.Parser]::ParseFile($source,[ref]$tokens,[ref]$errors)
foreach($f in $ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst]},$false)){ . ([scriptblock]::Create($f.Extent.Text)) }
$script:Root=$RepoRoot;$script:Common=Join-Path $RepoRoot '.git';$script:Runtime=Join-Path $script:Common 'xutils-workflow';$script:StatePath=Join-Path $script:Runtime 'state.json';$script:ReadOnlyGitCache=@{};$script:MergeIndexMaster=$null;$script:MergeIndex=@{};$ActiveOnly=$false
function Get-PortableProofs { throw '不得扫描portable' }
function Get-Command { throw '不得扫描工具链' }
if($InspectScope -eq 'versions') {
 function Read-State { throw '不得读runtime' }
 function Get-LocalCleanup { throw '不得读清理' }
 function Get-Worktrees { throw '不得读工作树' }
} else {
 function Get-VersionTools { throw '不得读工具版本' }
 function Get-DeliveryState { param($Task) if($Task.taskId -cne 'a'){throw '未选任务证明被执行'}; @{status='selected-a'} }
 function Get-EvidenceAvailability { param($Task) if($Task.taskId -cne 'a'){throw '未选任务原件被执行'}; @() }
 function Get-LocalCleanup { param($Task) if($Task.taskId -cne 'a'){throw '未选任务清理被执行'}; @{total=$script:InspectionTasks.Count} }
}
Get-Inspection | ConvertTo-Json -Depth 30
'''.replace('__SOURCE__', "'" + str(ROOT / 'scripts/agent-workflow.ps1').replace("'", "''") + "'"), encoding='utf-8')
        self.runtime({'a':self.task('a'), 'b':self.task('b')})
        self.assertEqual(len(self.query('-InspectScope','versions',script=driver)['tools']), 2)
        selected = self.query('-InspectScope','tasks','-TaskId','a',script=driver)
        self.assertIsNone(selected['runtimeError'])
        self.assertEqual(selected['runtimeTasks'][0]['deliveryProof']['status'], 'selected-a')
        self.assertEqual(selected['runtimeTasks'][0]['localCleanup']['total'], 2)

    @unittest.skipUnless(os.name == 'nt', 'CP936宿主仅Windows，Linux另跑原生UTF8捕获')
    def test_cp936_host_captures_real_utf8_subprocess_bytes(self):
        # CP936仅限新Python宿主，整个链无console/codepage修改。
        self.runtime({'a':self.task('a')})
        driver = self.repo / 'cp936-host.py'
        driver.write_text("import subprocess,json,sys\n"
                          "r=subprocess.run(sys.argv[1:],capture_output=True,creationflags=subprocess.CREATE_NO_WINDOW,timeout=60)\n"
                          "open('cp936-stdout.bin','wb').write(r.stdout)\n"
                          "assert r.returncode==0,r.stderr\n"
                          "x=json.loads(r.stdout.decode('utf-8',errors='strict'))\n"
                          "assert x['runtimeTasks'][0]['owner']==" + repr(self.task()['owner']) + "\n"
                          "print('UTF8 JSON passed')\n", encoding='utf-8')
        env=dict(os.environ, PYTHONIOENCODING='cp936:strict', PYTHONUTF8='0')
        result=subprocess.run([sys.executable,str(driver),os.environ.get('F09_PWSH','pwsh'),'-NoProfile','-File',str(ROOT/'scripts/agent-workflow.ps1'),'-RepoRoot',str(self.repo),'-InspectScope','tasks'],cwd=self.repo,env=env,capture_output=True,creationflags=subprocess.CREATE_NO_WINDOW,timeout=70)
        self.assertEqual(result.returncode,0,result.stderr.decode('cp936',errors='strict'))
        self.assertEqual(result.stdout.strip(),b'UTF8 JSON passed')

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
        self.assertEqual(source['command'][source['command'].index('-InspectScope')+1], 'versions')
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
