""".NET 构建输入回归：默认检查 Git 检出，显式 SDK 模式验证版本生成。"""
from pathlib import Path
import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[2]


class CheckoutTests(unittest.TestCase):
    def test_product_sources_are_lf_and_byte_fixtures_are_unchanged(self):
        with tempfile.TemporaryDirectory(prefix='xutils-dotnet-checkout-') as directory:
            base = Path(directory)
            repo = base / 'source'
            repo.mkdir()

            def git(*args, cwd=repo):
                result = subprocess.run(['git', '-C', str(cwd), *args], capture_output=True, timeout=60)
                self.assertEqual(result.returncode, 0, result.stderr.decode('utf-8', errors='replace'))
                return result.stdout

            git('init', '-b', 'master')
            git('config', 'user.name', '.NET构建回归')
            git('config', 'user.email', 'dotnet-build@example.invalid')
            git('config', 'core.autocrlf', 'false')
            (repo / '.gitattributes').write_bytes((ROOT / '.gitattributes').read_bytes())
            cases = {
                'xutils-dotnet/src/Example/Docs/Text.cs': b'const string Text = """\n  first\n  second\n  """;\n',
                'xutils-dotnet/src/Example/Cli/Commands/Root.cs': b'// source\nclass Root {}\n',
                'xutils-dotnet/tests/Example.Tests/data/crlf.bin': b'\x00first\r\nsecond\r\n\xff',
                'xutils-dotnet/tests/Example.Tests/data/invalid-utf8.bin': b'\xc3\x28\r\n\x00',
            }
            for name, data in cases.items():
                path = repo / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(data)
            git('add', '.')
            git('-c', 'commit.gpgSign=false', 'commit', '-m', 'test: 行尾和字节夹具')
            for mode in ('false', 'true'):
                checkout = base / mode
                git('clone', '--no-local', '--no-checkout', str(repo), str(checkout))
                git('config', 'core.autocrlf', mode, cwd=checkout)
                git('checkout', '-f', 'HEAD', cwd=checkout)
                for name, data in cases.items():
                    self.assertEqual((checkout / name).read_bytes(), data, (mode, name))
            # 错误行尾和非法编码仍被逐字节区分，不经 ReplaceLineEndings 或替换解码。
            source = cases['xutils-dotnet/src/Example/Docs/Text.cs']
            self.assertNotEqual(source, source.replace(b'\n', b'\r\n'))
            with self.assertRaises(UnicodeDecodeError):
                cases['xutils-dotnet/tests/Example.Tests/data/invalid-utf8.bin'].decode('utf-8')


class VersionTests(unittest.TestCase):
    dotnet = None
    cache = None

    def test_project_version_generation_incremental_and_invalid_configuration(self):
        with tempfile.TemporaryDirectory(prefix='xutils-dotnet-version-') as directory, \
                tempfile.TemporaryDirectory(prefix='xutils-dotnet-cache-', dir=self.cache) as cache:
            root = Path(directory)
            cache = Path(cache)
            for name in ('Directory.Build.props', 'Directory.Build.targets', 'nuget.config'):
                shutil.copyfile(ROOT / 'xutils-dotnet' / name, root / name)
            shutil.copyfile(ROOT / 'global.json', root / 'global.json')
            project = root / 'Example.csproj'
            program = root / 'Program.cs'
            runtime_probe = 'System.Console.Error.Write(System.Environment.Version);'
            program.write_text('System.Console.WriteLine(global::XUtils.Build.ToolVersion.Value);' + runtime_probe, encoding='utf-8')
            env = dict(os.environ)
            for name in ('MSBuildSDKsPath', 'DOTNET_MSBUILD_SDK_RESOLVER_SDKS_DIR',
                         'DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR', 'DOTNET_ROLL_FORWARD',
                         'DOTNET_ROLL_FORWARD_TO_PRERELEASE'):
                env.pop(name, None)
            env.update(DOTNET_ROOT=str(self.dotnet.parent), DOTNET_HOST_PATH=str(self.dotnet),
                       PATH=str(self.dotnet.parent) + os.pathsep + env.get('PATH', ''),
                       DOTNET_CLI_HOME=str(cache / 'cli-home'), NUGET_PACKAGES=str(cache / 'packages'),
                       NUGET_HTTP_CACHE_PATH=str(cache / 'http'), NUGET_PLUGINS_CACHE_PATH=str(cache / 'plugins'),
                       TEMP=str(root), TMP=str(root), TMPDIR=str(root),
                       DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false', DOTNET_GENERATE_ASPNET_CERTIFICATE='false',
                       DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',
                       DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='1', DOTNET_CLI_UI_LANGUAGE='en', DOTNET_NOLOGO='1',
                       MSBUILDDISABLENODEREUSE='1', DOTNET_CLI_USE_MSBUILD_SERVER='0', UseSharedCompilation='false',
                       RestoreConfigFile=str(root / 'nuget.config'), NuGetAudit='true', NuGetAuditMode='all', NuGetAuditLevel='low')
            expected_sdk = json.loads((ROOT / 'global.json').read_bytes())['sdk']['version']
            expected_runtime = json.loads((ROOT / 'scripts/dotnet-sdk.json').read_bytes())['runtime']

            def invoke(*args, timeout=180):
                print('执行 .NET：' + ' '.join(args), flush=True)
                result = subprocess.run([str(self.dotnet), *args], cwd=root, env=env, capture_output=True, timeout=timeout)
                sys.stdout.buffer.write(result.stdout)
                sys.stdout.buffer.flush()
                sys.stderr.buffer.write(result.stderr)
                sys.stderr.buffer.flush()
                print(f'.NET 退出码：{result.returncode}', flush=True)
                return result

            sdk = invoke('--version', timeout=30)
            self.assertEqual(sdk.returncode, 0, sdk.stderr)
            self.assertEqual(sdk.stdout.strip().decode(), expected_sdk, '必须使用仓库固定 SDK')
            print(f'固定 SDK={expected_sdk}，runtime={expected_runtime}，审计=true/all/low', flush=True)

            def configure(version, enabled=True):
                setting = '' if version is None else '<Version>' + version + '</Version>'
                project.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>' + setting +
                                   ('<XutilsGenerateToolVersion>true</XutilsGenerateToolVersion>' if enabled else '') +
                                   '</PropertyGroup></Project>', encoding='utf-8')

            def build(*extra, valid=True, diagnostic=None):
                result = invoke('build', str(project), '-m:1', *extra)
                output = (result.stdout + result.stderr).decode('utf-8', errors='replace')
                if valid:
                    self.assertEqual(result.returncode, 0, output)
                else:
                    self.assertNotEqual(result.returncode, 0, output)
                    if diagnostic:
                        self.assertIn(diagnostic, output)

            def value():
                result = subprocess.run([str(self.dotnet), str(root / 'bin/Debug/net10.0/Example.dll')],
                                        cwd=root, env=env, capture_output=True, timeout=20)
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertEqual(result.stderr.decode(), expected_runtime, '必须实际运行固定 runtime')
                return result.stdout

            configure('1.2.3')
            build()
            self.assertEqual(value(), b'1.2.3' + os.linesep.encode())
            generated = root / 'obj/Debug/net10.0/Xutils.ToolVersion.g.cs'
            original = generated.read_bytes()
            stamp = generated.stat().st_mtime_ns
            build()
            self.assertEqual(generated.read_bytes(), original)
            self.assertEqual(generated.stat().st_mtime_ns, stamp, '版本不变不得反复触碰生成文件')
            configure('1.2.4')
            build()
            self.assertEqual(value(), b'1.2.4' + os.linesep.encode())
            self.assertNotEqual(generated.read_bytes(), original)
            configure('1.2.4-beta.1+build.4')
            build()
            self.assertEqual(value(), b'1.2.4-beta.1+build.4' + os.linesep.encode())
            build('-p:Version=9.9.9', valid=False, diagnostic='XUTILS1103')
            for invalid in (None, '', '1.2', '01.2.3', '1.2.3-alpha.01', '$(OtherVersion)'):
                with self.subTest(version=invalid):
                    configure(invalid)
                    build(valid=False)
            # 无Version的shared/测试/helper仍使用SDK原行为，不被产品策略绑住。
            generated.unlink()
            configure(None, enabled=False)
            program.write_text('System.Console.WriteLine("helper");' + runtime_probe, encoding='utf-8')
            build()
            self.assertEqual(value(), b'helper' + os.linesep.encode())
            self.assertFalse(generated.exists())


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', type=Path, help='显式固定 SDK host；提供时追加真实构建/增量/无效配置回归')
    parser.add_argument('--sdk-only', action='store_true', help='仅运行真实 SDK 守护，必须同时提供 --dotnet')
    parser.add_argument('--cache', type=Path, help='已存在的任务私有缓存父目录；内部创建独占临时缓存并在结束时清理')
    arguments = parser.parse_args()
    if (arguments.sdk_only or arguments.cache) and not arguments.dotnet:
        parser.error('--sdk-only/--cache 必须同时提供 --dotnet；SDK 守护不能退化为轻量检查')
    if arguments.cache and not arguments.cache.is_dir():
        parser.error('--cache 必须是已存在的任务私有目录')
    suite = unittest.TestSuite() if arguments.sdk_only else unittest.defaultTestLoader.loadTestsFromTestCase(CheckoutTests)
    if arguments.dotnet:
        VersionTests.dotnet = arguments.dotnet.resolve()
        VersionTests.cache = arguments.cache.resolve() if arguments.cache else None
        suite.addTests(unittest.defaultTestLoader.loadTestsFromTestCase(VersionTests))
    result = unittest.TextTestRunner(verbosity=2).run(suite)
    sys.exit(0 if result.wasSuccessful() else 1)
