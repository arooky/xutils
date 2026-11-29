"""F10：从当前 Git 源码原生构建、采集来源、打包及发布门禁（仅 Python 标准库）。"""
import argparse
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
import time
import urllib.request
import xml.etree.ElementTree as ET
import zipfile

sys.dont_write_bytecode = True
for stream in (sys.stdout, sys.stderr):
    if hasattr(stream, 'reconfigure'):
        stream.reconfigure(encoding='utf-8')
ROOT = Path(__file__).resolve().parents[1]
WIN = os.name == 'nt'
RID = 'win-x64' if WIN else 'linux-x64'
EXT = '.exe' if WIN else ''
HISTORY = {'whichx': ('0.6.5', 'cf0ae26bac8c6d80d90988e90a15412ed4f16890'),
           'retryx': ('0.3.1', 'f4280d01836bb74c1c65cd49a1e7c1892502acce'),
           'proctree': ('0.5.2', '39e17a16833af9df4c3d2b50bd0a100a112f5cc9')}
CPP = {'encx', 'hashx', 'headx', 'ownx', 'pidofx', 'proctree', 'watchfile'}
DOTNET = {p.stem.lower(): p for p in (ROOT/'xutils-dotnet/src').glob('*/*.csproj')}
GO = {p.name for p in (ROOT/'xutils-go/cmd').iterdir() if p.is_dir()}


def module(name):
    spec = importlib.util.spec_from_file_location(name, ROOT/'scripts'/f'{name}.py')
    value = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(value)
    return value


p = module('release-package')
d = module('binary-dependencies')


def read(path):
    return p.loads(Path(path).read_bytes())


def write(path, value):
    Path(path).write_bytes(p.encoded(value))


def windows_process_times(child):
    """退出后仍在Popen上下文内查询原句柄；仅Windows调用，不重新按PID打开进程。"""
    import ctypes
    from ctypes import wintypes

    kernel32 = ctypes.WinDLL('kernel32', use_last_error=True)
    query = kernel32.GetProcessTimes
    query.argtypes = [wintypes.HANDLE] + [ctypes.POINTER(wintypes.FILETIME)] * 4
    query.restype = wintypes.BOOL
    values = [wintypes.FILETIME() for _ in range(4)]
    # CPython私有句柄仅用于这项Windows诊断，调用必须早于Popen上下文结束。
    if not query(int(child._handle), *(ctypes.byref(value) for value in values)):
        raise ctypes.WinError(ctypes.get_last_error())
    created, exited, kernel, user = [value.dwLowDateTime | value.dwHighDateTime << 32 for value in values]
    if not created or exited < created:
        raise ValueError('GetProcessTimes未返回有效的已退出进程时间')
    return dict(creationFiletime100ns=str(created), exitFiletime100ns=str(exited),
                lifetimeSeconds=(exited-created)/10_000_000,
                kernelCpuSeconds=kernel/10_000_000, userCpuSeconds=user/10_000_000,
                clock='Windows FILETIME；100ns为表示单位，不承诺实际采样精度')


def performance_context(mode):
    if mode not in ('strict', 'hosted-report'):
        raise ValueError('未知启动性能模式')
    runner = {key: os.environ.get(key) for key in ('RUNNER_ENVIRONMENT', 'RUNNER_OS', 'RUNNER_ARCH',
              'RUNNER_NAME', 'ImageOS', 'ImageVersion', 'GITHUB_RUN_ID', 'GITHUB_RUN_ATTEMPT', 'GITHUB_JOB')}
    if mode == 'hosted-report' and not (
            os.environ.get('GITHUB_ACTIONS') == 'true' and runner['RUNNER_ENVIRONMENT'] == 'github-hosted'
            and runner['RUNNER_OS'] in ('Windows', 'Linux') and runner['RUNNER_ARCH'] == 'X64'
            and runner['RUNNER_NAME'] and (runner['GITHUB_RUN_ID'] or '').isdigit()
            and os.environ.get('GITHUB_STEP_SUMMARY')):
        raise ValueError('hosted-report仅允许显式GitHub共享托管runner及有效作业摘要')
    return runner


def check_startup_timing(seconds, timing, *, native_aot, performance_mode='strict'):
    """默认严格预算；共享报告模式仍拒绝诊断异常。"""
    if performance_mode not in ('strict', 'hosted-report'):
        raise ValueError('未知启动性能模式')
    if native_aot and seconds*1000 >= 100 and performance_mode == 'strict':
        raise ValueError('NativeAOT首次进程启动超100ms预算：'+str(seconds*1000))
    if timing['errors']:
        raise RuntimeError('首次进程诊断失败：'+str(timing['errors']))


def net_package_roles(actual, tool, rid):
    managed = {'System.CommandLine/2.0.10'} | ({'YamlDotNet/18.1.0'} if tool == 'kvx' else set())
    build = {'Microsoft.DotNet.ILCompiler/10.0.15', f'runtime.{rid}.Microsoft.DotNet.ILCompiler/10.0.15',
             'Microsoft.NET.ILLink.Tasks/10.0.15'}
    if set(actual) != managed | build:
        raise ValueError('本次实际NuGet依赖与固定许可/构建规则不符：'+str(set(actual)))
    return dict(distributedManagedPackages=sorted(managed), buildOnlyPackages=sorted(build),
                actualRestoredPackages={name:dict(sha512=value['sha512'], role='build-only' if name in build else 'compiled-application-dependency') for name, value in actual.items()},
                buildDependencyScope='ILCompiler/ILLink为构建工具，不作为运行载荷分发；NativeAOT静态runtime许可及第三方声明单独随包')


def installed_package(status, name, triplet):
    """读取vcpkg安装数据库，区分实际安装的核心包与feature段。"""
    matches = []
    for paragraph in status.split('\n\n'):
        fields = dict(line.split(': ', 1) for line in paragraph.splitlines()
                      if not line.startswith((' ', '\t')) and ': ' in line)
        if fields.get('Package') != name or fields.get('Architecture') != triplet or 'Feature' in fields:
            continue
        versions = [fields[key] for key in ('Version', 'Version-Semver', 'Version-String', 'Version-Date') if key in fields]
        if len(versions) != 1 or fields.get('Status') != 'install ok installed':
            raise ValueError('依赖不是明确安装的单版本核心包：'+name)
        version = versions[0]+('#'+fields['Port-Version'] if fields.get('Port-Version', '0') != '0' else '')
        matches.append(dict(version=version, abi=fields.get('Abi')))
    if len(matches) != 1:
        raise ValueError('实际安装包缺失或重复：'+name)
    return matches[0]


class Build:
    def __init__(self, out, *, performance_mode='strict'):
        self.performance_mode = performance_mode
        self.runner = performance_context(performance_mode)
        self.performance_records = []
        self.out = out.resolve()
        self.out.mkdir(parents=True, exist_ok=False)
        self.logs = self.out/'evidence'
        self.logs.mkdir()
        self.commands = []
        self.sha = self.run(['git', 'rev-parse', 'HEAD']).strip()
        if os.environ.get('GITHUB_SHA') and self.sha != os.environ['GITHUB_SHA']:
            raise ValueError('checkout SHA 与事件 SHA 不符')
        self.bundle = self.out/'bundle'
        self.bundle.mkdir()
        for n in ('packages', 'historical-upgrade-fixtures'):
            (self.bundle/n).mkdir()
        self.rows = []
        self.native = self.out/'native'
        self.native.mkdir()
        self.licenses = {}
        self.toolchains = {}
        self.net_driver = self.out/'dotnet-driver'
        self.net_driver.mkdir()
        write(self.net_driver/'global.json', dict(sdk=dict(version='10.0.115', rollForward='disable', allowPrerelease=False)))

    def run(self, command, cwd=ROOT, *, env=None, expected=0, process_only=False):
        command = [str(x) for x in command]
        number = len(self.commands)
        print(f'[{number}] {command}', flush=True)
        if process_only:
            # 先打开原始日志句柄；计时只包住创建和wait，避免Windows communicate读管道线程开销。
            timing = dict(format=1, scope='同一次首次进程；无预热/重复采样', errors=[])
            def diagnostic_error(source, error):
                timing['errors'].append(dict(source=source, errorType=type(error).__name__, message=str(error)))
            with (self.logs/f'{number:03d}.stdout').open('wb') as stdout_file, (self.logs/f'{number:03d}.stderr').open('wb') as stderr_file:
                parent_cpu = None
                try:
                    parent_cpu = time.process_time_ns()
                except Exception as error:
                    diagnostic_error('parent-cpu-before', error)
                started = time.monotonic()
                with subprocess.Popen(command, cwd=cwd, env=env, stdout=stdout_file, stderr=stderr_file) as child:
                    created = time.monotonic()
                    try:
                        code = child.wait(timeout=5400)
                        stopped = time.monotonic()
                        elapsed = stopped-started
                    except BaseException:
                        child.kill(); child.wait()
                        raise
                    # 所有CPU/API读取均在总墙钟停止后；只有中间的单调时钟读数位于计时窗。
                    try:
                        parent_cpu_after = time.process_time_ns()
                        if parent_cpu is not None:
                            timing['parentCpuSeconds'] = (parent_cpu_after-parent_cpu)/1_000_000_000
                    except Exception as error:
                        diagnostic_error('parent-cpu-after', error)
                    timing.update(pid=child.pid,
                                  monotonicSeconds=dict(beforePopen=started, afterPopen=created, afterWait=stopped),
                                  popenSeconds=created-started, waitSeconds=stopped-created, totalSeconds=elapsed,
                                  parentCpuScope='计时窗前后读取，略宽于总墙钟窗；不替代总时间')
                    if WIN:
                        try:
                            timing['windowsProcessTimes'] = windows_process_times(child)
                        except Exception as error:
                            diagnostic_error('GetProcessTimes', error)
            r = subprocess.CompletedProcess(command, code, (self.logs/f'{number:03d}.stdout').read_bytes(),
                                            (self.logs/f'{number:03d}.stderr').read_bytes())
        else:
            started = time.monotonic()
            r = subprocess.run(command, cwd=cwd, env=env, capture_output=True, timeout=5400)
            elapsed = time.monotonic()-started
        self.last_seconds = elapsed
        stdout, stderr = r.stdout.decode('utf-8-sig', errors='replace'), r.stderr.decode('utf-8-sig', errors='replace')
        self.last_stderr = stderr
        (self.logs/f'{number:03d}.stdout').write_bytes(r.stdout)
        (self.logs/f'{number:03d}.stderr').write_bytes(r.stderr)
        record = dict(command=command, cwd=str(cwd), exitCode=r.returncode,
                      stdoutSha256=p.sha(r.stdout), stderrSha256=p.sha(r.stderr), seconds=elapsed)
        if process_only:
            record['timingMethod'] = '原始日志句柄预先打开；Popen创建前起、wait返回立即止；读双流/解码在计时外'
            record['startupTiming'] = timing
            self.last_timing = timing
            write(self.logs/f'{number:03d}.startup.json', record)
        self.commands.append(record)
        write(self.logs/'commands.json', self.commands)
        print(stdout[-12000:], end='', flush=True)
        print(stderr[-12000:], file=sys.stderr, end='', flush=True)
        if r.returncode != expected:
            raise RuntimeError(f'命令 {number} 退出 {r.returncode}，期望 {expected}')
        return stdout

    def report_startup(self, tool, number):
        if tool not in DOTNET:
            raise ValueError('启动性能报告仅接受已知NativeAOT工具')
        record = self.commands[number]
        seconds, timing = record['seconds'], record['startupTiming']
        performance = dict(format=1, performanceMode=self.performance_mode,
                           performanceStatus='exceeded' if seconds*1000 >= 100 else 'passed',
                           totalWallSeconds=seconds, thresholdMilliseconds=100, versionStartupMilliseconds=seconds*1000,
                           measurementScope='same-first-version-process', fixedEnvironmentCertified=False,
                           certificationScope='github-hosted-observation' if self.performance_mode == 'hosted-report' else 'strict-budget-check',
                           tool=tool, platform=RID, runner=self.runner)
        record['performance'] = performance
        # 先落盘，strict超预算或诊断失败仍能从同一artifact读到首测/分段/原双流指纹。
        write(self.logs/f'{number:03d}.startup.json', record)
        write(self.logs/'commands.json', self.commands)
        self.performance_records.append(dict(performance=performance, sourceCommit=self.sha,
                                            startupTiming=timing, startupEvidence=f'{number:03d}.startup.json',
                                            stdout=f'{number:03d}.stdout', stderr=f'{number:03d}.stderr',
                                            stdoutSha256=record['stdoutSha256'], stderrSha256=record['stderrSha256']))
        write(self.logs/'performance.json', dict(format=1, measurements=self.performance_records))
        check_startup_timing(seconds, timing, native_aot=True, performance_mode=self.performance_mode)
        if self.performance_mode == 'hosted-report':
            with open(os.environ['GITHUB_STEP_SUMMARY'], 'a', encoding='utf-8') as summary:
                if len(self.performance_records) == 1:
                    summary.write('## NativeAOT 首次启动性能\n\nGitHub共享runner：单次首次总墙钟，仅报告与告警；固定环境认证另行安排。\n\n'
                                  '| 工具 | 平台 | 模式 | 首次总墙钟ms | 状态 |\n|---|---|---|---:|---|\n')
                summary.write(f'| {tool} | {RID} | hosted-report | {seconds*1000:.4f} | {performance["performanceStatus"]} |\n')
            if performance['performanceStatus'] == 'exceeded':
                # 正文只含已知工具/平台、固定文本和计时数值，不拼外部runner名称/环境值。
                print(f'::warning title=NativeAOT startup performance::{tool} {RID} 首次总墙钟 {seconds*1000:.4f}ms >= 100ms；共享runner仅报告，固定环境认证另行安排。', flush=True)
        return performance

    def license(self, component, version, data, source):
        name = 'licenses/'+re.sub(r'[^a-zA-Z0-9._-]', '_', component+'-'+version)+'.txt'
        if name in self.licenses and self.licenses[name] != data:
            raise ValueError('许可同名不同字节')
        self.licenses[name] = data
        return dict(component=component, version=version, file=name, sha256=p.sha(data), source=source,
                    basis='本次实际恢复依赖/工具链的许可；版本及来源随构建记录')

    def downloaded_license(self, component, version, url, digest):
        with urllib.request.urlopen(url, timeout=120) as response:
            data = response.read()
        if p.sha(data) != digest:
            raise ValueError('官方许可 hash 不符')
        return self.license(component, version, data, url)

    def net_licenses(self, tool, historic):
        source_root = self.out/('history-'+tool) if historic else ROOT
        # 目录名包含内部大写，按工具名不区分大小写查实际项目。
        project = next(x for x in (source_root/'xutils-dotnet/src').glob('*/*.csproj') if x.stem.lower() == tool)
        assets = read(project.parent/'obj/project.assets.json')
        actual = {name: value for name, value in assets['libraries'].items() if value['type'] == 'package'}
        details = net_package_roles(actual, tool, RID)
        cache = Path(os.environ.get('NUGET_PACKAGES', Path.home()/'.nuget/packages'))
        runtime = cache/f'microsoft.netcore.app.runtime.{RID}'/'10.0.15'
        if not runtime.is_dir():
            raise ValueError('缺少本次 runtime 10.0.15 包')
        nuspec = next(runtime.glob('*.nuspec'))
        if ET.parse(nuspec).find('./{*}metadata/{*}version').text != '10.0.15':
            raise ValueError('实际runtime包元数据版本不符')
        details['nativeRuntimePackage'] = dict(id='Microsoft.NETCore.App.Runtime.'+RID, version='10.0.15',
                                              sha512=next(runtime.glob('*.nupkg.sha512')).read_text(encoding='utf-8').strip())
        items = [self.license('dotnet-runtime-'+n, '10.0.15', (runtime/n).read_bytes(),
                             f'https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.{RID}/10.0.15')
                 for n in ('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')]
        items.append(self.downloaded_license('System.CommandLine', '2.0.10',
                     'https://raw.githubusercontent.com/dotnet/dotnet/f7d90799ce4ef09a0bb257852a57248d2a8fb8dd/LICENSE.TXT',
                     'ae48df11a335dc1a615f4f938b69cba73bcf4485c4f97af49b38efb0f216353b'))
        if tool == 'kvx':
            items.append(self.downloaded_license('YamlDotNet', '18.1.0',
                         'https://raw.githubusercontent.com/aaubry/YamlDotNet/748334a8fa7c227740018b284b71ad95cc6b7fc7/LICENSE.txt',
                         'daea8b7f1b2bab48ea12ad50b0ce91634669d99d7dd0cb64aed8dffeeef69ed3'))
        return items, details

    def go_licenses(self, binary):
        text = self.run(['go', 'version', '-m', binary])
        version = re.search(r': (go[0-9.]+)', text)[1]
        goroot = Path(self.run(['go', 'env', 'GOROOT']).strip())
        items = [self.license('go', version, (goroot/'LICENSE').read_bytes(), 'https://go.dev/dl/')]
        modules = []
        for name, version, checksum in re.findall(r'^\s*dep\s+(\S+)\s+(\S+)\s+(\S+)', text, re.M):
            info = json.loads(self.run(['go', 'mod', 'download', '-json', name+'@'+version], ROOT/'xutils-go'))
            license_path = next((Path(info['Dir'])/n for n in ('LICENSE', 'LICENSE.txt') if (Path(info['Dir'])/n).is_file()), None)
            if license_path is None:
                raise ValueError('Go依赖缺许可：'+name)
            items.append(self.license(name, version, license_path.read_bytes(), 'https://proxy.golang.org/'+name+'/@v/'+version+'.zip'))
            modules.append(dict(module=name, version=version, sum=checksum))
        return items, dict(toolchain=re.search(r': (go[0-9.]+)', text)[1], modules=modules,
                           buildSettings=dict(re.findall(r'^\s*build\s+(\S+?)=(.*)$', text, re.M)))

    def cpp_licenses(self, tool, installed, triplet):
        names = ['cli11', 'nlohmann-json']
        if tool == 'hashx':
            names += ['openssl', 'blake3', 'sqlite3']
        if tool == 'watchfile':
            names += ['openssl']
        if tool == 'encx' and WIN:
            names += ['libiconv']
        status = (installed/'vcpkg/status').read_text(encoding='utf-8')
        items, versions = [], []
        for name in names:
            package = installed_package(status, name, triplet)
            version = package['version']
            share = installed/triplet/'share'/name
            spdx = read(share/'vcpkg.spdx.json')
            source = next((x['downloadLocation'] for x in spdx['packages'] if x.get('downloadLocation', '').startswith('https://')), 'https://github.com/microsoft/vcpkg')
            items.append(self.license(name, version, (share/'copyright').read_bytes(), source))
            versions.append(dict(component=name, version=version, installedAbi=package['abi'],
                                 spdxSha256=p.sha((share/'vcpkg.spdx.json').read_bytes())))
        return items, versions

    def package(self, tool, binary, source, *, historic=False, installed=None, triplet=None, extras=None):
        version_line = self.run([binary, '--version'], process_only=True).strip()
        startup_number = len(self.commands)-1
        first_start_ms = self.last_seconds*1000
        startup_timing = self.last_timing
        match = re.fullmatch(re.escape(tool)+' ('+p.SEMVER+')', version_line)
        if not match:
            raise ValueError('工具版本输出非法：'+version_line)
        version = match[1]
        if not historic and version != source_version(tool):
            raise ValueError('当前实物版本与实际源码声明不符：'+tool)
        if not historic:
            shutil.copyfile(binary, self.native/(tool+EXT))
            (self.native/(tool+EXT)).chmod(0o755)
            for name, data in (extras or {}).items():
                if '/' not in name:
                    (self.native/name).write_bytes(data)
        self.run([binary, '--help'])
        if historic and version != HISTORY[tool][0]:
            raise ValueError('历史源码版本不符')
        dependencies = d.pe(binary) if WIN else d.elf(binary)
        dependencies.pop('commands', None)
        dependencies.update(validatedSystem=platform.platform(),
                            declaredSupportBaseline='仅本次 GitHub runner 实跑环境通过；所列PE导入/ELF ABI是必要条件，不是旧系统认证',
                            systemLibraryLicenses='系统API、UCRT/VC运行库、libc/libstdc++由目标系统提供，本包不替换系统组件')
        if tool in DOTNET:
            licenses, details = self.net_licenses(tool, historic)
            dependencies.update(stack='dotnet-nativeaot', runtime='10.0.15', managedRuntimeRequired=False, **details)
            if binary.stat().st_size >= 15*1024*1024:
                raise ValueError('NativeAOT体积超规范预算')
            # 首次启动命令只包住Popen/wait，不含解码/日志写入/打印或诊断API读取。
            # 不清系统页缓存：这是新产物首次进程启动，并非操作系统冷缓存认证。
            dependencies['versionStartupMilliseconds'] = first_start_ms
            dependencies['startupMeasurement'] = '新产物首次--version；日志文件句柄已打开后计Popen创建及wait，不含管道线程/读双流/解码/日志处理；未清OS页缓存'
        elif tool in CPP:
            licenses, components = self.cpp_licenses(tool, installed, triplet)
            source_root = self.out/('history-'+tool) if historic else ROOT
            dependencies.update(stack='cpp', components=components,
                                builtinBaseline=read(source_root/'xutils-cpp/vcpkg.json')['builtin-baseline'])
        else:
            licenses, details = self.go_licenses(binary)
            dependencies.update(stack='go', **details)
        if tool in DOTNET:
            dependencies['startupPerformance'] = self.report_startup(tool, startup_number)
        else:
            check_startup_timing(startup_timing['totalSeconds'], startup_timing, native_aot=False)
        tag = tool+'-v'+version
        # 候选尚无新产品标签时，单独标记未解析；不虚造已经发布的标签。
        ref = subprocess.run(['git', 'rev-parse', tag+'^{commit}'], cwd=ROOT, capture_output=True, text=True)
        tagcommit = ref.stdout.strip() if ref.returncode == 0 else None
        official = not historic and os.environ.get('GITHUB_EVENT_NAME') == 'push' and os.environ.get('GITHUB_REF') == 'refs/tags/'+tag
        if official and tagcommit != self.sha:
            raise ValueError('正式标签目标与构建SHA不同')
        kind = 'release' if official else 'candidate'
        meta = dict(format=2, tool=tool, version=version, platform=RID, sourceCommit=source,
                    tag=tag, tagCommit=tagcommit, releaseKind=kind, artifactSha256=p.sha(binary.read_bytes()), executable=tool+EXT)
        proof = {k:meta[k] for k in ('tool', 'version', 'platform', 'sourceCommit', 'tag', 'tagCommit', 'artifactSha256')}
        def public_path(value):
            return str(value).replace(str(self.out), '<work>').replace(str(ROOT), '<checkout>')
        proof.update(historicalUpgradeFixture=historic, candidate=not official, tagResolved=ref.returncode == 0,
                     buildSha=source, ciSourceSha=self.sha, runUrl=os.environ.get('GITHUB_SERVER_URL', 'https://github.com')+'/'+os.environ.get('GITHUB_REPOSITORY', '')+'/actions/runs/'+os.environ.get('GITHUB_RUN_ID', ''),
                     runnerImage=os.environ.get('ImageOS'), runnerImageVersion=os.environ.get('ImageVersion'), toolchains=self.toolchains,
                     commands=[{**r, 'cwd': public_path(r['cwd']), 'command': [public_path(x) for x in r['command']]} for r in self.commands],
                     embeddedBuildPaths='可执行文件及重链对象可能含runner工程/诊断路径，未改写二进制')
        guide = f'''# {tool} {version} / {RID}

本包由当前 CI 源码构建，实际 build SHA `{source}`，身份 `{kind}`；candidate及历史重建夹具不是正式 Release。完整来源见 provenance.json，系统导入/ABI必要条件见 dependencies.json。仅认证实际 runner 环境，不宣称兼容所有旧系统。NativeAOT不需要托管运行时。动态VC运行库须由使用者从Microsoft官方渠道预装；不复制系统DLL。

先使用可信索引和 release-package.py verify 校验，再解压运行 `./{tool+EXT} --version` / `--help`。私有安装支持 init/install/status/rollback，不修改持久PATH或用户本机安装。LICENSE 为项目 MIT，第三方许可及准确来源见 third-party.json / licenses。Encx Windows重链说明见 relink/README.zh-CN.md。二进制及必要对象可能含runner工程诊断路径。
'''
        payload = {tool+EXT: binary.read_bytes(), 'LICENSE': (ROOT/'LICENSE').read_bytes(),
                   'README.zh-CN.md': guide.encode(), 'provenance.json': p.encoded(proof),
                   'dependencies.json': p.encoded(dependencies), 'third-party.json': p.encoded(licenses)}
        payload.update({item['file']: self.licenses[item['file']] for item in licenses})
        payload.update(extras or {})
        relative = ('historical-upgrade-fixtures' if historic else 'packages')+f'/{tool}-{version}-{RID}.zip'
        digest = p.build(meta, payload, self.bundle/relative)
        self.rows.append(dict(tool=tool, version=version, platform=RID, sourceCommit=source, tag=tag,
                              tagCommit=tagcommit, artifactSha256=meta['artifactSha256'], package=relative,
                              sha256=digest, historical=historic))

    def configure(self, source, build, triplet):
        self.run(['cmake', '-S', source/'xutils-cpp', '-B', build, '-G', 'Ninja',
                  '-DCMAKE_BUILD_TYPE=Release', '-DXUTILS_BUILD_TESTS=ON',
                  '-DCMAKE_TOOLCHAIN_FILE='+os.environ['VCPKG_ROOT']+'/scripts/buildsystems/vcpkg.cmake',
                  '-DVCPKG_TARGET_TRIPLET='+triplet, '-DVCPKG_HOST_TRIPLET='+('x64-windows' if WIN else 'x64-linux'),
                  *(['-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded'] if WIN and triplet.endswith('-static') else [])])

    def relink(self, build, installed, triplet):
        files = {}
        for n in ('main', 'run', 'utf8', 'execute'):
            files[n+'.obj'] = next((build/'apps/encx/CMakeFiles/encx.dir').rglob(n+'.cpp.obj')).read_bytes()
        for n in ('encx_core', 'encx_output'):
            files[n+'.lib'] = (build/'apps/encx'/f'{n}.lib').read_bytes()
        lib = installed/triplet/'lib'
        for target, source in [('CLI11.lib', 'CLI11.lib'), ('iconv.lib', 'iconv.lib'), ('charset-debug.lib', 'charset.lib')]:
            files[target] = (lib/source).read_bytes()
        files['relink.py'] = (ROOT/'scripts/encx-relink.py').read_bytes()
        vcpkg = Path(os.environ['VCPKG_ROOT'])
        port = vcpkg/'ports/libiconv'
        porttext = (port/'portfile.cmake').read_text(encoding='utf-8')
        url = 'https://ftp.gnu.org/gnu/libiconv/libiconv-1.18.tar.gz'
        with urllib.request.urlopen(url, timeout=120) as response:
            data = response.read()
        digest = 'a55eb3b7b785a78ab8918db8af541c9e11deb5ff4f89d54483287711ed797d87848ce0eafffa7ce26d9a7adb4b5a9891cb484f94bd4f51d3ce97a6a47b4c719a'
        if hashlib.sha512(data).hexdigest() != digest or digest not in porttext:
            raise ValueError('libiconv源码与实际端口不符')
        files['libiconv-source.tar.gz'] = data
        files['project-source.tar.gz'] = subprocess.check_output(['git', '-c', 'core.autocrlf=false', 'archive', '--format=tar.gz', self.sha, 'xutils-cpp'], cwd=ROOT)
        buffer = io.BytesIO()
        with zipfile.ZipFile(buffer, 'w', zipfile.ZIP_DEFLATED) as archive:
            for f in port.iterdir():
                if f.is_file():
                    archive.writestr(f.name, f.read_bytes())
        files['port-recipe.zip'] = buffer.getvalue()
        files['README.zh-CN.md'] = '''# Encx LGPL 重链接

GNU libiconv 1.18 LGPL2.1：允许修改库及重新链接应用，允许为调试库修改而逆向工程应用。附完整原源码、实际vcpkg配方/补丁、当前应用源码及原对象/库。使用合法VS x64 Native Tools运行 python relink.py --link <link.exe绝对路径> --iconv <替换库绝对路径> --charset <替换charset.lib绝对路径> --output <新exe绝对路径>。原版重链可用本目录iconv.lib；charset-debug.lib名称为兼容F11格式保留，此次实际内容是Release charset.lib。重建库时按port-recipe应用补丁，使用相同x64/静态CRT Release配置；原对象可替换兼容库，不需要重建应用。未分发独立GPL iconv程序。对象可能保留runner构建路径，VS/SDK由用户合法提供。
'''.encode()
        directory = self.out/'relink'
        directory.mkdir()
        for n, data in files.items():
            (directory/n).write_bytes(data)
        self.run([sys.executable, directory/'relink.py', '--link', shutil.which('link.exe'),
                  '--iconv', directory/'iconv.lib', '--output', directory/'encx-relinked.exe'])
        self.run([directory/'encx-relinked.exe', '--version'])
        source = directory/'shift-jis.txt'
        source.write_bytes('日本語\n'.encode('shift_jis'))
        self.run([directory/'encx-relinked.exe', 'convert', source, '--from', 'shift-jis', '--to', 'utf-8'])
        if source.read_bytes() != '日本語\n'.encode('utf-8'):
            raise ValueError('重链Encx真实编码转换字节不符')
        return {'relink/'+n: data for n, data in files.items()}

    def execute(self):
        for name, command in [('dotnet', ['dotnet', '--info']), ('go', ['go', 'version']),
                              ('cmake', ['cmake', '--version']), ('ninja', ['ninja', '--version'])]:
            self.toolchains[name] = self.run(command, self.net_driver if name == 'dotnet' else ROOT)
        if self.run(['dotnet', '--version'], self.net_driver).strip() != '10.0.115':
            raise ValueError('实际SDK不等于固定基线')
        self.toolchains['sdkSelectionSha256'] = p.sha((self.net_driver/'global.json').read_bytes())
        vcpkg = Path(os.environ['VCPKG_ROOT'])
        baseline = read(ROOT/'xutils-cpp/vcpkg.json')['builtin-baseline']
        actual = self.run(['git', '-C', vcpkg, 'rev-parse', 'HEAD']).strip()
        if actual != baseline:
            raise ValueError('vcpkg工具链与项目固定基线不符')
        self.toolchains['vcpkgCommit'] = actual
        self.toolchains['vcpkg'] = self.run([vcpkg/('vcpkg.exe' if WIN else 'vcpkg'), 'version'])
        if WIN:
            probe = self.out/'compiler-probe.cpp'; probe.write_text('int xutils_ci_probe = 0;\n', encoding='utf-8')
            stdout = self.run(['cl', '/nologo', '/Bv', '/c', probe, '/Fo'+str(self.out/'compiler-probe.obj')])
            self.toolchains['cxx'] = dict(stdout=stdout, stderr=self.last_stderr)
            self.toolchains['windowsSdkVersion'] = os.environ.get('WindowsSDKVersion')
        else:
            self.toolchains['cxx'] = self.run(['c++', '--version'])
        self.run(['pwsh', '-NoProfile', '-File', 'samples/generate.ps1'])
        self.run([sys.executable, 'scripts/tests/release-package.Tests.py'])
        test_env = dict(os.environ, XUTILS_TEST_EVIDENCE_ROOT=str(self.logs/'test-process-streams'))
        # 整套项目仍全量执行；限制宿主并发，避免小型runner上多个阻塞进程夹具争抢线程/CPU。
        self.run(['dotnet', 'test', ROOT/'xutils-dotnet/XUtils.slnx', '-c', 'Release', '-m:1',
                  '--logger', 'trx', '--', 'RunConfiguration.MaxCpuCount=1'], self.net_driver, env=test_env)
        for tool, project in DOTNET.items():
            dest = self.out/'dotnet'/tool
            self.run(['dotnet', 'publish', project, '-c', 'Release', '-r', RID, '-o', dest,
                      '-p:PublishAot=true', '-p:RuntimeFrameworkVersion=10.0.15', '-p:TreatWarningsAsErrors=true'], self.net_driver)
            self.package(tool, dest/(tool+EXT), self.sha)
        self.run(['go', 'mod', 'verify'], ROOT/'xutils-go')
        self.run(['go', 'test', './...'], ROOT/'xutils-go')
        self.run(['go', 'vet', './...'], ROOT/'xutils-go')
        for tool in sorted(GO):
            binary = self.out/'go'/(tool+EXT)
            binary.parent.mkdir(exist_ok=True)
            self.run(['go', 'build', '-trimpath', '-ldflags=-s -w', '-o', binary, './cmd/'+tool], ROOT/'xutils-go')
            self.package(tool, binary, self.sha)
        triplet = 'x64-windows-static' if WIN else 'x64-linux'
        build = self.out/'cpp'
        self.configure(ROOT, build, triplet)
        self.run(['cmake', '--build', build, '--parallel', '2'])
        self.run(['ctest', '--test-dir', build, '-C', 'Release', '--output-on-failure', '--no-tests=error'])
        for tool in sorted(CPP):
            selected, current_triplet = build, triplet
            if WIN and tool == 'watchfile':
                selected, current_triplet = self.out/'cpp-dynamic', 'x64-windows'
                self.configure(ROOT, selected, current_triplet)
                self.run(['cmake', '--build', selected, '--target', 'watchfile', '--parallel', '2'])
            installed = selected/'vcpkg_installed'
            binary = selected/'apps'/tool/(tool+EXT)
            extras = {}
            if WIN and tool == 'watchfile':
                dll = installed/current_triplet/'bin/libcrypto-3-x64.dll'
                shutil.copyfile(dll, binary.parent/dll.name)
                extras[dll.name] = dll.read_bytes()
            if WIN and tool == 'encx':
                extras.update(self.relink(build, installed, triplet))
            self.package(tool, binary, self.sha, installed=installed, triplet=current_triplet, extras=extras)
        self.run(['pwsh', '-NoProfile', '-File', 'scripts/smoke.ps1', '-Tool', 'all', '-Json', '-BinariesRoot', self.native])
        shutil.copyfile(ROOT/'scripts/smoke-report.json', self.logs/'smoke-report.json')
        smoke = read(self.logs/'smoke-report.json')
        if smoke['summary']['failed'] or not smoke['summary']['passed']:
            raise ValueError('本次Release/AOT业务smoke失败或无有效探针')
        for tool, (version, source) in HISTORY.items():
            checkout = self.out/('history-'+tool)
            self.run(['git', 'clone', '--no-hardlinks', '--no-checkout', ROOT, checkout])
            self.run(['git', 'checkout', '--detach', source], checkout)
            installed = None
            if tool == 'whichx':
                dest = self.out/'old-dotnet'
                self.run(['dotnet', 'publish', checkout/'xutils-dotnet/src/Whichx', '-c', 'Release', '-r', RID,
                          '-o', dest, '-p:PublishAot=true', '-p:RuntimeFrameworkVersion=10.0.15', '-p:TreatWarningsAsErrors=true'], self.net_driver)
                binary = dest/(tool+EXT)
            elif tool == 'retryx':
                binary = self.out/('old-retryx'+EXT)
                self.run(['go', 'build', '-trimpath', '-ldflags=-s -w', '-o', binary, './cmd/retryx'], checkout/'xutils-go')
            else:
                oldbuild = self.out/'old-cpp'
                self.configure(checkout, oldbuild, triplet)
                self.run(['cmake', '--build', oldbuild, '--target', 'proctree', '--parallel', '2'])
                installed = oldbuild/'vcpkg_installed'
                binary = oldbuild/'apps/proctree'/('proctree'+EXT)
            self.package(tool, binary, source, historic=True, installed=installed, triplet=triplet)
        finish_bundle(self.bundle, self.rows, 30, 3)
        write(self.out/'build.json', dict(sha=self.sha, platform=RID, system=platform.platform(), toolchains=self.toolchains,
                                        artifacts=self.rows, commands=self.commands, ok=True))


def finish_bundle(bundle, rows, current, historical):
    for name in ('release-package.py', 'consume-distribution.py', 'release-gate.py'):
        shutil.copyfile(ROOT/'scripts'/name, bundle/name)
    shutil.copyfile(ROOT/'LICENSE', bundle/'LICENSE')
    (bundle/'README.zh-CN.md').write_text('# F10 CI 候选分发\n\n当前源码原生构建包与历史源码重建升级夹具分目录。索引绑定实际build SHA与包hash；校验和不代替可信来源。包内附实际依赖、许可和系统前提。消费入口：python consume-distribution.py --bundle <本目录绝对路径> --work <全新私有目录绝对路径> --output <报告绝对路径>。不修改持久PATH或本机安装。\n', encoding='utf-8')
    companions = {n:p.sha((bundle/n).read_bytes()) for n in ('release-package.py', 'consume-distribution.py', 'release-gate.py', 'LICENSE', 'README.zh-CN.md')}
    index = dict(format=1, artifacts=rows, verifierSha256=companions['release-package.py'], companions=companions,
                 currentPackages=current, historicalFixtures=historical)
    write(bundle/'index.json', index)
    (bundle/'SHA256SUMS').write_text('\n'.join([*(x['sha256']+'  '+x['package'] for x in rows),
                                   *(v+'  '+n for n, v in companions.items()), p.sha((bundle/'index.json').read_bytes())+'  index.json'])+'\n', encoding='utf-8')


def aggregate(inputs, output):
    output.mkdir(exist_ok=False)
    rows = []
    for rid in ('win-x64', 'linux-x64'):
        bundle = inputs/rid/'bundle'
        index = p.verify_bundle(bundle, current=30, historical=3)
        if len(index['artifacts']) != 33:
            raise ValueError('平台包数不符')
        for row in index['artifacts']:
            if row['platform'] != rid:
                raise ValueError('平台索引污染')
            expected_path = ('historical-upgrade-fixtures' if row['historical'] else 'packages')+f'/{row["tool"]}-{row["version"]}-{rid}.zip'
            if row['package'] != expected_path:
                raise ValueError('包路径不是规范身份路径')
            if row['historical'] and (row['tool'] not in HISTORY or (row['version'], row['sourceCommit']) != HISTORY[row['tool']]):
                raise ValueError('历史夹具来源或版本不符')
            path = bundle/row['package']
            p.read_package(path, expected_tool=row['tool'], expected_version=row['version'], expected_platform=rid, expected_hash=row['sha256'])
            target = output/row['package']
            target.parent.mkdir(exist_ok=True)
            shutil.copyfile(path, target)
            rows.append(row)
    validate_collection(rows, os.environ.get('GITHUB_SHA', subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip()))
    finish_bundle(output, rows, 60, 6)


def tamper_check(inputs, output):
    """对同轮真实输入做独立aggregate坏包负例，不重建、不执行载荷、不污染原包。"""
    inputs, output = inputs.resolve(), output.resolve()
    output.mkdir(parents=True, exist_ok=False)
    sha = os.environ.get('GITHUB_SHA') or subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip()
    report = dict(sha=sha, ok=False, commands=[],
                  scope='使用本轮两个原生构建artifact中的真实ZIP；私有副本篡改；不重建产品、不创建Release')

    def save():
        write(output/'report.json', report)

    def snapshot():
        return {path.relative_to(inputs).as_posix():p.sha(path.read_bytes())
                for path in sorted(inputs.rglob('*')) if path.is_file()}

    def run(label, source, destination):
        command = [sys.executable, str(ROOT/'scripts/ci.py'), 'aggregate', '--inputs', str(source), '--output', str(destination)]
        timed_out = False
        try:
            result = subprocess.run(command, cwd=ROOT, capture_output=True, timeout=300)
        except subprocess.TimeoutExpired as error:
            result = subprocess.CompletedProcess(command, 124, error.stdout or b'', error.stderr or b'')
            timed_out = True
        (output/(label+'.stdout')).write_bytes(result.stdout)
        (output/(label+'.stderr')).write_bytes(result.stderr)
        report['commands'].append(dict(phase=label, command=command, exitCode=result.returncode, timedOut=timed_out,
                                       stdoutSha256=p.sha(result.stdout), stderrSha256=p.sha(result.stderr)))
        save()
        return result

    save()
    try:
        original_snapshot = snapshot()
        report['inputFingerprintsBefore'] = original_snapshot
        with tempfile.TemporaryDirectory(prefix='xutils-package-negative-', dir=inputs.parent) as temporary:
            private = Path(temporary)
            clean_before = private/'clean-before'
            clean = run('clean-before', inputs, clean_before)
            if clean.returncode != 0:
                raise ValueError('干净真实输入未通过aggregate，不能冒称坏包负例通过')
            before_index = p.verify_bundle(clean_before)
            report['cleanIndexSha256Before'] = p.sha((clean_before/'index.json').read_bytes())
            selected = next(row for row in before_index['artifacts'] if not row['historical'] and row['platform'] == 'win-x64')
            bad_inputs = private/'bad-inputs'
            shutil.copytree(inputs, bad_inputs)
            relative = 'win-x64/bundle/'+selected['package']
            target = bad_inputs/relative
            original = target.read_bytes()
            if p.sha(original) != selected['sha256']:
                raise ValueError('私有副本与已校验原包不一致')
            bad = bytearray(original)
            offset = len(bad)//2
            bad[offset] ^= 1
            target.write_bytes(bad)
            report['tamper'] = dict(package=relative, tool=selected['tool'], version=selected['version'],
                                    sourceCommit=selected['sourceCommit'], artifactSha256=selected['artifactSha256'],
                                    originalPackageSha256=selected['sha256'], badPackageSha256=p.sha(bad),
                                    bytesBefore=len(original), bytesAfter=len(bad), changedOffset=offset, xorMask=1)
            bad_output = private/'bad-output'
            rejected = run('bad-package', bad_inputs, bad_output)
            hash_error = '可信包 hash 不符' in rejected.stderr.decode('utf-8-sig', errors='replace')
            no_index = not (bad_output/'index.json').exists()
            report['badPackageResult'] = dict(exitCode=rejected.returncode, hashMismatch=hash_error, noPublishableIndex=no_index)
            save()
            if rejected.returncode == 0 or not hash_error or not no_index:
                raise ValueError('坏包未被明确hash拒绝，或已产生可发布索引')
            unchanged = snapshot() == original_snapshot
            report['originalInputsUnchanged'] = unchanged
            if not unchanged:
                raise ValueError('坏包负例污染了原始输入')
            clean_after = private/'clean-after'
            restored = run('clean-after', inputs, clean_after)
            if restored.returncode != 0:
                raise ValueError('负例后的干净输入复验失败')
            p.verify_bundle(clean_after)
            report['cleanIndexSha256After'] = p.sha((clean_after/'index.json').read_bytes())
            if report['cleanIndexSha256Before'] != report['cleanIndexSha256After']:
                raise ValueError('干净输入前后索引字节变化')
        report['ok'] = True
        save()
        print(json.dumps(dict(ok=True, sha=sha, badPackageExit=report['badPackageResult']['exitCode'],
                              originalPackageSha256=report['tamper']['originalPackageSha256'],
                              badPackageSha256=report['tamper']['badPackageSha256']), ensure_ascii=False))
    except Exception as error:
        report['error'] = repr(error)
        save()
        raise


def validate_collection(rows, sha):
    if len(rows) != 66 or len({(x['tool'], x['platform'], x['historical']) for x in rows}) != 66:
        raise ValueError('包数不符或重复包')
    expected = {(tool, rid, False) for tool in set(DOTNET)|GO|CPP for rid in ('win-x64', 'linux-x64')}
    expected |= {(tool, rid, True) for tool in HISTORY for rid in ('win-x64', 'linux-x64')}
    if {(x['tool'], x['platform'], x['historical']) for x in rows} != expected:
        raise ValueError('不是精确30工具双平台及三栈历史夹具集合')
    for row in rows:
        if type(row['historical']) is not bool:
            raise ValueError('历史身份必须为布尔值')
        if row['historical'] and (row['version'], row['sourceCommit']) != HISTORY[row['tool']]:
            raise ValueError('历史来源/版本不符')
        if not row['historical'] and row['version'] != source_version(row['tool']):
            raise ValueError('当前包版本与实际源码声明不符')
        expected_path = ('historical-upgrade-fixtures' if row['historical'] else 'packages')+f'/{row["tool"]}-{row["version"]}-{row["platform"]}.zip'
        if row['package'] != expected_path:
            raise ValueError('包路径与身份不符')
    if {x['sourceCommit'] for x in rows if not x['historical']} != {sha}:
        raise ValueError('当前来源不等于build SHA')


def source_version(tool):
    """从产品版本单一声明读取；Sizex保留首个工具的共享core目录。"""
    if tool in DOTNET:
        return re.search(r'<Version>([^<]+)</Version>', DOTNET[tool].read_text(encoding='utf-8'))[1]
    if tool in CPP:
        source = (ROOT/'xutils-cpp/apps'/tool/'CMakeLists.txt').read_text(encoding='utf-8')
        return re.search(r'_VERSION_VALUE "([^"]+)"', source)[1]
    core = ROOT/'xutils-go/internal'/('core' if tool == 'sizex' else tool+'/core')
    source = '\n'.join(x.read_text(encoding='utf-8') for x in core.glob('*.go') if not x.name.endswith('_test.go'))
    return re.search(r'\bVersion\s*=\s*"(\d+\.\d+\.\d+)"', source)[1]


def route(ref, sha):
    if not ref.startswith('refs/tags/'):
        return dict(release=False)
    tag = ref.removeprefix('refs/tags/')
    match = re.fullmatch(r'([a-z][a-z0-9]+)-v('+p.SEMVER+')', tag)
    if not match or match[1] not in set(DOTNET)|GO|CPP:
        raise ValueError('不合法产品标签')
    kind = subprocess.check_output(['git', 'cat-file', '-t', 'refs/tags/'+tag], cwd=ROOT, text=True).strip()
    actual = subprocess.check_output(['git', 'rev-parse', tag+'^{commit}'], cwd=ROOT, text=True).strip()
    if kind != 'tag' or actual != sha:
        raise ValueError('标签须为附注且目标等于事件SHA')
    tool, version = match.groups()
    declared = source_version(tool)
    if declared != version:
        raise ValueError('源码版本与标签不符')
    return dict(release=True, tool=tool, version=version, tag=tag, sha=sha)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest='command', required=True)
    build = sub.add_parser('build'); build.add_argument('--output', type=Path, required=True)
    build.add_argument('--performance-mode', choices=('strict', 'hosted-report'), default='strict')
    agg = sub.add_parser('aggregate'); agg.add_argument('--inputs', type=Path, required=True); agg.add_argument('--output', type=Path, required=True)
    negative = sub.add_parser('tamper-check'); negative.add_argument('--inputs', type=Path, required=True); negative.add_argument('--output', type=Path, required=True)
    sub.add_parser('route')
    args = parser.parse_args(argv)
    if args.command == 'build':
        Build(args.output, performance_mode=args.performance_mode).execute()
    elif args.command == 'aggregate':
        aggregate(args.inputs, args.output)
    elif args.command == 'tamper-check':
        tamper_check(args.inputs, args.output)
    else:
        value = route(os.environ['GITHUB_REF'], os.environ['GITHUB_SHA'])
        print(json.dumps(value))
        with open(os.environ['GITHUB_OUTPUT'], 'a', encoding='utf-8') as stream:
            for key, item in value.items():
                stream.write(f'{key}={str(item).lower() if isinstance(item, bool) else item}\n')


if __name__ == '__main__':
    main()
