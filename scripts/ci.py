"""CI：核对变更范围、执行定向测试或构建完整候选（仅 Python 标准库）。"""
import argparse
import hashlib
import http.client
import importlib.util
import io
import json
import os
from pathlib import Path
import platform
import re
import signal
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
COMMAND_TIMEOUT = 5400
HISTORY = {'whichx': ('0.6.5', 'cf0ae26bac8c6d80d90988e90a15412ed4f16890'),
           'retryx': ('0.3.1', 'f4280d01836bb74c1c65cd49a1e7c1892502acce'),
           'proctree': ('0.5.2', '39e17a16833af9df4c3d2b50bd0a100a112f5cc9')}
CPP = {'encx', 'hashx', 'headx', 'ownx', 'pidofx', 'proctree', 'watchfile'}
DOTNET = {p.stem.lower(): p for p in (ROOT/'xutils-dotnet/src').glob('*/*.csproj')}
GO = {p.name for p in (ROOT/'xutils-go/cmd').iterdir() if p.is_dir()}
YAML_VERSION = '18.1.2'


def module(name):
    spec = importlib.util.spec_from_file_location(name, ROOT/'scripts'/f'{name}.py')
    value = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(value)
    return value


p = module('release-package')
versions = module('version-index')
d = module('binary-dependencies')
privacy = module('channels/privacy')


def read(path):
    return p.loads(Path(path).read_bytes())


def write(path, value):
    Path(path).write_bytes(p.encoded(value))


def write_new(path, data):
    """原件只创建一次；失败轮次不能覆盖已有证据。"""
    with Path(path).open('xb') as stream:
        stream.write(data)


def command_identity(command, cwd):
    return p.sha(p.encoded(dict(command=command, cwd=str(cwd))))


def windows_process_times(child):
    """退出后由仍存活Popen对象持有原句柄；仅Windows调用，不按PID重开。"""
    import ctypes
    from ctypes import wintypes

    kernel32 = ctypes.WinDLL('kernel32', use_last_error=True)
    query = kernel32.GetProcessTimes
    query.argtypes = [wintypes.HANDLE] + [ctypes.POINTER(wintypes.FILETIME)] * 4
    query.restype = wintypes.BOOL
    values = [wintypes.FILETIME() for _ in range(4)]
    # CPython私有句柄仅用于这项Windows诊断；调用时原Popen对象仍存活。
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
    managed = {'System.CommandLine/2.0.10'} | ({f'YamlDotNet/{YAML_VERSION}'} if tool == 'kvx' else set())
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


def stop_command_tree(child):
    """只终止本命令的进程树；所有清理等待有界，原始双流直接写文件而非管道。"""
    result = dict(pid=child.pid, errors=[])
    try:
        if WIN:
            stopped = subprocess.run(['taskkill', '/PID', str(child.pid), '/T', '/F'],
                                     capture_output=True, timeout=15)
            result.update(method='taskkill /T /F', exitCode=stopped.returncode,
                          stdout=stopped.stdout.decode('utf-8', errors='replace'),
                          stderr=stopped.stderr.decode('utf-8', errors='replace'))
            if stopped.returncode:
                result['errors'].append('taskkill未成功终止整棵进程树')
        else:
            os.killpg(child.pid, signal.SIGKILL)
            result['method'] = 'killpg SIGKILL'
    except ProcessLookupError:
        result['alreadyExited'] = True
    except Exception as error:
        result['errors'].append(str(error))
    try:
        if child.poll() is None:
            child.kill()
        child.wait(timeout=10)
    except Exception as error:
        result['errors'].append(str(error))
    result['returnCode'] = child.poll()
    return result


def capture_snapshot(path):
    """按根进程退出后的文件长度封存；后代继续追加不改变已封存双流。"""
    with path.open('rb') as stream:
        return stream.read(os.fstat(stream.fileno()).st_size)


LIBICONV_SHA512 = 'a55eb3b7b785a78ab8918db8af541c9e11deb5ff4f89d54483287711ed797d87848ce0eafffa7ce26d9a7adb4b5a9891cb484f94bd4f51d3ce97a6a47b4c719a'


def libiconv_source(vcpkg):
    """重链与 vcpkg 实际构建复用同一份已校验源码，避免再次依赖外网。"""
    porttext = (vcpkg/'ports/libiconv/portfile.cmake').read_text(encoding='utf-8')
    if LIBICONV_SHA512 not in porttext:
        raise ValueError('libiconv实际端口未声明固定源码hash')
    cached = Path(os.environ.get('VCPKG_DOWNLOADS', vcpkg/'downloads'))/'libiconv-1.18.tar.gz'
    if cached.exists():
        data = cached.read_bytes()
    else:
        with urllib.request.urlopen('https://ftp.gnu.org/gnu/libiconv/libiconv-1.18.tar.gz', timeout=120) as response:
            data = response.read()
    if hashlib.sha512(data).hexdigest() != LIBICONV_SHA512:
        raise ValueError('libiconv源码与实际端口不符')
    return data


def execution_origin():
    """本地原生执行不虚构 Actions 运行链接。"""
    server, repository, run = (os.environ.get(key) for key in ('GITHUB_SERVER_URL', 'GITHUB_REPOSITORY', 'GITHUB_RUN_ID'))
    return dict(execution='github-actions' if run else 'local-native',
                runUrl=server+'/'+repository+'/actions/runs/'+run if server and repository and run else None)


def cpp_release_options(source, build, vcpkg, triplet):
    """只修改当前构建的端口副本。安装仍在 vcpkg 私有目录，成品不引用该目录。"""
    ports = build/'release-ports'
    ports.mkdir(parents=True)

    def overlay(name, edits, prefix=''):
        directory = ports/name
        shutil.copytree(vcpkg/'ports'/name, directory)
        script = directory/'portfile.cmake'
        text = script.read_text(encoding='utf-8')
        for old, new in edits:
            if text.count(old) != 1:
                raise ValueError(f'{name} 的 vcpkg 配方已变化，请复核构建路径策略')
            text = text.replace(old, new)
        script.write_text(prefix+text, encoding='utf-8', newline='\n')

    # OpenSSL 的配置、引擎和模块路径是运行期搜索路径，不能使用临时安装前缀。
    # 仅修改编译进库的默认路径，不改变安装、包管理和查找构建依赖的目录。
    edits = [('    PATCHES\n', '    PATCHES\n        openssl-runtime-paths.patch\n'),
             ('    no-tests\n', '    no-tests\n    no-filenames\n')]
    if WIN and not triplet.endswith('-static'):
        # OpenSSL 把编译器命令写入版本字符串。只在生成版本信息时取文件名。
        # DLL 的链接参数写进响应文件，避免 cmd 展开 %_PDB%。
        windows = '    include("${CMAKE_CURRENT_LIST_DIR}/windows/portfile.cmake")'
        edits.append((windows, r'''    cmake_path(GET VCPKG_DETECTED_CMAKE_C_COMPILER FILENAME compiler)
    vcpkg_replace_string("${SOURCE_PATH}/crypto/build.info"
        "$(CC) $(LIB_CFLAGS)" "${compiler} $(LIB_CFLAGS)")
    vcpkg_replace_string("${SOURCE_PATH}/Configurations/windows-makefile.tmpl"
        [=[$objs$target{ld_resp_delim}\$(LDOUTFLAG)$dll]=]
        [=[/PDBALTPATH:%_PDB%$target{ld_resp_delim}$objs$target{ld_resp_delim}\$(LDOUTFLAG)$dll]=])
''' + windows))
    overlay('openssl', edits)
    patch = ROOT/'scripts/openssl-runtime-paths.patch'
    (ports/'openssl'/patch.name).write_bytes(patch.read_bytes().replace(b'\r\n', b'\n'))

    roots = (build.resolve(), source.resolve())
    if WIN:
        # /pathmap 需要确定性模式。保留可重链的原对象，不在归档后截断或改写字节。
        flags = ['/experimental:deterministic',
                 *(f'"/pathmap:{path}=.{os.sep}{name}"' for path, name in zip(roots, ('out', 'src')))]
        if triplet.endswith('-static'):
            # 仅在端口构建进程中生效。CLI11 的调试信息和 libiconv 的对象名均需映射。
            prefix = r'''
file(REAL_PATH "${CURRENT_BUILDTREES_DIR}" real_dir)
set(ENV{_CL_} "$ENV{_CL_} /experimental:deterministic")
foreach(dir IN ITEMS "${CURRENT_BUILDTREES_DIR}" "${real_dir}" "${CURRENT_INSTALLED_DIR}")
    cmake_path(NATIVE_PATH dir NORMALIZE native)
    set(ENV{_CL_} "$ENV{_CL_} \"/pathmap:${native}=.\\deps\"")
endforeach()
'''
            overlay('cli11', [], prefix)
            # make install 会重新构建资源对象，且不继承构建阶段的 OPTIONS。
            # 在配置前排除静态库无需的 DLL 版本资源，避免 cvtres 写入绝对路径。
            overlay('libiconv', [('vcpkg_configure_make(', '''vcpkg_replace_string("${SOURCE_PATH}/lib/Makefile.in"
    "OBJECTS_RES_yes = libiconv.res.lo" "OBJECTS_RES_yes =")
vcpkg_configure_make(''')], prefix)
    else:
        flags = [f'"-ffile-prefix-map={path}=./{name}"' for path, name in zip(roots, ('out', 'src'))]
    # CMake 的 MSVC 试编译默认是 /Zi，确定性对象只对真正的 Release 编译启用。
    options = ['-DVCPKG_OVERLAY_PORTS='+str(ports)]
    if WIN:
        options.extend(['-DCMAKE_TRY_COMPILE_CONFIGURATION=Release',
                        '-DCMAKE_CXX_FLAGS_RELEASE=/O2 /Ob2 /DNDEBUG '+' '.join(flags)])
    else:
        options.append('-DCMAKE_CXX_FLAGS_INIT='+' '.join(flags))
    return options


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
        # 先取得命令证据自身的源码身份，再用受记录的同一查询核对，启动查询也不留null来源。
        self.sha = subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip()
        if self.run(['git', 'rev-parse', 'HEAD']).strip() != self.sha:
            raise ValueError('初始化时源码HEAD发生变化')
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
        self.last_command_record = None
        command = [str(x) for x in command]
        number = max(len(self.commands), getattr(self, 'next_command_number', 0))
        self.next_command_number = number+1
        if any(self.logs.glob(f'{number:03d}.*')):
            raise FileExistsError('命令号已有证据，拒绝覆盖：'+str(number))
        print(f'[{number}] {command}', flush=True)
        prefix = f'{number:03d}'
        identity = command_identity(command, cwd)
        timeout_error, execution_error, cleanup, child = None, None, None, None
        started = created = stopped = None
        code, raw_out, raw_err, evidence_errors = None, b'', b'', []
        timing = dict(format=1, scope='同一次首次进程；无预热/重复采样', errors=[])
        def error_item(source, error):
            return dict(source=source, errorType=type(error).__name__, message=str(error))
        def diagnostic_error(source, error):
            timing['errors'].append(error_item(source, error))
        try:
            write_new(self.logs/f'{prefix}.running.json', p.encoded(
                dict(command=command, commandSha256=identity, sourceCommit=getattr(self, 'sha', None),
                     cwd=str(cwd), status='running', timeoutSeconds=COMMAND_TIMEOUT,
                     stdoutCapture=f'{prefix}.stdout.capture', stderrCapture=f'{prefix}.stderr.capture')))
            # 两种计时路径均预先打开捕获文件；不等待继承流的后代产生EOF。
            with (self.logs/f'{prefix}.stdout.capture').open('xb') as out_file, (self.logs/f'{prefix}.stderr.capture').open('xb') as err_file:
                parent_cpu = None
                if process_only:
                    try:
                        parent_cpu = time.process_time_ns()
                    except Exception as error:
                        diagnostic_error('parent-cpu-before', error)
                started = time.monotonic()
                child = subprocess.Popen(command, cwd=cwd, env=env, stdout=out_file, stderr=err_file,
                                         **({} if WIN else {'start_new_session': True}))
                if process_only:
                    created = time.monotonic()
                try:
                    code = child.wait(timeout=COMMAND_TIMEOUT)
                    stopped = time.monotonic()
                except subprocess.TimeoutExpired as error:
                    timeout_error = error
                    stopped = time.monotonic()
                    cleanup = stop_command_tree(child)
                    code = 124
                except BaseException as error:
                    stopped = time.monotonic()
                    execution_error = error
                    cleanup = stop_command_tree(child)
                    code = child.poll()
                # 所有CPU/API诊断在原总计时停止之后。清理不伪装成首次进程耗时。
                if process_only:
                    try:
                        parent_cpu_after = time.process_time_ns()
                        if parent_cpu is not None:
                            timing['parentCpuSeconds'] = (parent_cpu_after-parent_cpu)/1_000_000_000
                    except Exception as error:
                        diagnostic_error('parent-cpu-after', error)
                    timing.update(pid=child.pid,
                                  monotonicSeconds=dict(beforePopen=started, afterPopen=created, afterWait=stopped),
                                  popenSeconds=created-started, waitSeconds=stopped-created, totalSeconds=stopped-started,
                                  parentCpuScope='计时窗前后读取，略宽于总墙钟窗；不替代总时间')
                    if WIN and child.poll() is not None:
                        try:
                            timing['windowsProcessTimes'] = windows_process_times(child)
                        except Exception as error:
                            diagnostic_error('GetProcessTimes', error)
        except BaseException as error:
            execution_error = execution_error or error
            if child is not None and child.poll() is None:
                cleanup = stop_command_tree(child)
        elapsed = stopped-started if stopped is not None else 0
        for channel in ('stdout', 'stderr'):
            capture = self.logs/f'{prefix}.{channel}.capture'
            try:
                data = capture_snapshot(capture) if capture.exists() else b''
                if channel == 'stdout':
                    raw_out = data
                else:
                    raw_err = data
                write_new(self.logs/f'{prefix}.{channel}', data)
            except Exception as error:
                evidence_errors.append(error_item(channel+'-snapshot', error))
        self.last_seconds = elapsed
        stdout, stderr = raw_out.decode('utf-8-sig', errors='replace'), raw_err.decode('utf-8-sig', errors='replace')
        self.last_stderr = stderr
        record = dict(number=number, command=command, commandSha256=identity, sourceCommit=getattr(self, 'sha', None),
                      cwd=str(cwd), exitCode=code, actualReturnCode=child.poll() if child is not None else None,
                      stdoutSha256=p.sha(raw_out), stderrSha256=p.sha(raw_err), seconds=elapsed,
                      stdoutCapture=f'{prefix}.stdout.capture', stderrCapture=f'{prefix}.stderr.capture',
                      capturePresent={channel:(self.logs/f'{prefix}.{channel}.capture').is_file()
                                      for channel in ('stdout', 'stderr')},
                      streamScope='根命令退出后按当时长度封存的快照；不声称后台后代已退出',
                      status='passed' if code == expected and not evidence_errors and execution_error is None else 'failed')
        if execution_error is not None:
            record['executionError'] = error_item('execution', execution_error)
        if evidence_errors:
            record['evidenceErrors'] = evidence_errors.copy()
        if cleanup is not None:
            record['cleanup'] = cleanup
        if timeout_error is not None:
            record.update(status='failed', timedOut=True, timeoutSeconds=COMMAND_TIMEOUT,
                          exitCodeKind='runner-timeout')
        if process_only:
            record['timingMethod'] = '原始日志句柄预先打开；Popen创建前起、wait返回立即止；读双流/解码在计时外'
            record['startupTiming'] = timing
            self.last_timing = timing
        self.commands.append(record)
        self.last_command_record = record
        # 单命令不可变记录先落盘；汇总使用原子替换，失败不截断前一轮清单。
        destinations = [(self.logs/f'{prefix}.command.json', record)]
        if process_only:
            destinations.append((self.logs/f'{prefix}.startup.json', record))
        for destination, document in destinations:
            try:
                write_new(destination, p.encoded(document))
            except Exception as error:
                evidence_errors.append(error_item(destination.name, error))
        try:
            temporary = self.logs/f'{prefix}.commands.tmp'
            write_new(temporary, p.encoded(self.commands))
            os.replace(temporary, self.logs/'commands.json')
            if not evidence_errors:
                (self.logs/f'{prefix}.running.json').unlink(missing_ok=True)
        except Exception as error:
            evidence_errors.append(error_item('commands-index', error))
        # 原件与单命令记录先落盘；外层日志接收端失败不能覆盖实际退出或超时。
        for channel, content, stream in (('stdout', stdout, sys.stdout), ('stderr', stderr, sys.stderr)):
            try:
                print(content[-12000:], file=stream, end='', flush=True)
            except Exception as error:
                evidence_errors.append(error_item(channel+'-console', error))
        if evidence_errors:
            # 磁盘完全不可写时无法承诺新原件；保留已有capture/单命令记录并硬失败。
            try:
                write_new(self.logs/f'{prefix}.evidence-errors.json', p.encoded(dict(
                    number=number, sourceCommit=getattr(self, 'sha', None), status='failed',
                    commandSha256=identity, actualReturnCode=record['actualReturnCode'], errors=evidence_errors)))
            except OSError:
                pass
        if timeout_error is not None:
            timeout_error.output, timeout_error.stderr = raw_out, raw_err
            raise timeout_error
        if execution_error is not None:
            raise execution_error
        if code != expected:
            raise RuntimeError(f'命令 {number} 退出 {code}，期望 {expected}')
        if evidence_errors or cleanup is not None and cleanup['errors']:
            raise RuntimeError('命令证据或清理失败：'+str(evidence_errors or cleanup['errors']))
        return stdout

    def ctest(self, build):
        # 全量测试；verbose保全当前CTest测试名，finally保留未完成的LastTest.log.tmp。
        if any((self.logs/name).exists() for name in ('ctest-output.log', 'ctest-temporary', 'ctest-diagnostics.json')):
            raise FileExistsError('CTest已有证据；复验必须选择全新Build输出目录')
        primary_error, archive_errors = None, []
        command = ['ctest', '--test-dir', str(build), '-C', 'Release', '--verbose',
                   '--timeout', '300', '--output-on-failure', '--no-tests=error', '--output-log', str(self.logs/'ctest-output.log')]
        try:
            self.run(command, env=dict(os.environ, XUTILS_CI_TEST_TRACE='1'))
        except BaseException as error:
            primary_error = error
        temporary = build/'Testing'/'Temporary'
        try:
            if temporary.is_dir():
                shutil.copytree(temporary, self.logs/'ctest-temporary')
        except Exception as error:
            archive_errors.append(dict(source='ctest-temporary', errorType=type(error).__name__, message=str(error)))
        record = getattr(self, 'last_command_record', None) or {}
        # 前置失败不会append；不得将上一命令或len(commands)冒充本次执行身份。
        if record and record.get('commandSha256') != command_identity(command, ROOT):
            archive_errors.append(dict(source='command-identity', errorType='ValueError', message='CTest执行记录身份不匹配'))
            record = {}
        events = []
        for channel in ('stdout', 'stderr'):
            try:
                path = self.logs/f'{record["number"]:03d}.{channel}' if record else None
                if path is not None and path.is_file():
                    for match in re.finditer(r'\[xutils-case-(start|reenter|end)\](?: ([^\r\n]*))?', path.read_text(encoding='utf-8', errors='replace')):
                        events.append(dict(channel=channel, event=match[1], case=match[2]))
            except Exception as error:
                archive_errors.append(dict(source=channel+'-trace', errorType=type(error).__name__, message=str(error)))
        try:
            write_new(self.logs/'ctest-diagnostics.json', p.encoded(
                dict(sourceCommit=getattr(self, 'sha', None), commandSha256=command_identity(command, ROOT),
                     commandNumber=record.get('number'),
                     actualReturnCode=record.get('actualReturnCode'), timedOut=record.get('timedOut', False),
                     nativeOutputLogPresent=(self.logs/'ctest-output.log').is_file(), caseEvents=events,
                     temporaryFiles=sorted(str(path.relative_to(temporary)) for path in temporary.rglob('*') if path.is_file()),
                     archiveErrors=archive_errors,
                     note='原始实时输出在对应命令stdout/stderr；CTest被强制终止时自身输出日志可能尚未落盘；case是旁路观察记录')))
        except Exception as error:
            archive_errors.append(dict(source='ctest-diagnostics', errorType=type(error).__name__, message=str(error)))
        if primary_error is not None:
            raise primary_error
        if archive_errors:
            raise RuntimeError('CTest证据归档失败：'+str(archive_errors))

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
        # 仅在同一次构建内复用已按固定 SHA-256 验过的相同许可。
        key = (url, digest)
        cache = self.__dict__.setdefault('_license_cache', {})
        if key not in cache:
            with urllib.request.urlopen(url, timeout=120) as response:
                cache[key] = response.read()
        data = cache[key]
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
            items.append(self.downloaded_license('YamlDotNet', YAML_VERSION,
                         'https://raw.githubusercontent.com/aaubry/YamlDotNet/96e95091cd4f554fe0e6b5adfdd78032aed87272/LICENSE.txt',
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
        if not WIN:
            d.check_ubuntu_2404(tool, dependencies['symbolVersions'])
        dependencies.pop('commands', None)
        dependencies.update(validatedSystem=platform.platform(),
                            declaredSupportBaseline='仅本次原生执行环境通过；所列PE导入/ELF ABI是必要条件，不是旧系统认证',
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
        kind = 'candidate'
        meta = dict(format=2, tool=tool, version=version, platform=RID, sourceCommit=source,
                    tag=tag, tagCommit=tagcommit, releaseKind=kind, artifactSha256=p.sha(binary.read_bytes()), executable=tool+EXT)
        proof = {k:meta[k] for k in ('tool', 'version', 'platform', 'sourceCommit', 'tag', 'tagCommit', 'artifactSha256')}
        def public_path(value):
            return str(value).replace(str(self.out), '<work>').replace(str(ROOT), '<checkout>')
        proof.update(historicalUpgradeFixture=historic, candidate=True, tagResolved=ref.returncode == 0,
                     buildSha=source, ciSourceSha=self.sha, **execution_origin(),
                     runnerImage=os.environ.get('ImageOS'), runnerImageVersion=os.environ.get('ImageVersion'), toolchains=self.toolchains,
                     commands=[{**r, 'cwd': public_path(r['cwd']), 'command': [public_path(x) for x in r['command']]} for r in self.commands],
                     embeddedBuildPaths='打包前检查原生程序、动态库及重链材料中的开发路径')
        guide = f'''# {tool} {version} / {RID}

本包由当前构建脚本源码原生构建，实际 build SHA `{source}`，身份 `{kind}`；candidate及历史重建夹具不是正式 Release。完整来源及本地/Actions执行位置见 provenance.json，系统导入/ABI必要条件见 dependencies.json。仅认证实际执行环境，不宣称兼容所有旧系统。NativeAOT不需要托管运行时。动态VC运行库须由使用者从Microsoft官方渠道预装；不复制系统DLL。

先使用可信索引和 release-package.py verify 校验，再解压运行 `./{tool+EXT} --version` / `--help`。私有安装支持 init/install/status/rollback，不修改持久PATH或用户本机安装。LICENSE 为项目 MIT，第三方许可及准确来源见 third-party.json / licenses。Encx Windows重链说明见 relink/README.zh-CN.md。
'''
        payload = {tool+EXT: binary.read_bytes(), 'LICENSE': (ROOT/'LICENSE').read_bytes(),
                   'README.zh-CN.md': guide.encode(), 'provenance.json': p.encoded(proof),
                   'dependencies.json': p.encoded(dependencies), 'third-party.json': p.encoded(licenses)}
        payload.update({item['file']: self.licenses[item['file']] for item in licenses})
        payload.update(extras or {})
        check_native_payload(payload, tool+EXT)
        relative = ('historical-upgrade-fixtures' if historic else 'packages')+f'/{tool}-{version}-{RID}.zip'
        digest = p.build(meta, payload, self.bundle/relative)
        self.rows.append(dict(tool=tool, version=version, platform=RID, sourceCommit=source, tag=tag,
                              tagCommit=tagcommit, artifactSha256=meta['artifactSha256'], package=relative,
                              sha256=digest, historical=historic))

    def configure(self, source, build, triplet):
        vcpkg = Path(os.environ['VCPKG_ROOT'])
        self.run(['cmake', '-S', source/'xutils-cpp', '-B', build, '-G', 'Ninja',
                  '-DCMAKE_BUILD_TYPE=Release', '-DXUTILS_BUILD_TESTS=ON',
                  '-DCMAKE_TOOLCHAIN_FILE='+os.environ['VCPKG_ROOT']+'/scripts/buildsystems/vcpkg.cmake',
                  '-DVCPKG_TARGET_TRIPLET='+triplet, '-DVCPKG_HOST_TRIPLET='+('x64-windows' if WIN else 'x64-linux'),
                  *cpp_release_options(source, build, vcpkg, triplet),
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
        port = build/'release-ports/libiconv'
        files['libiconv-source.tar.gz'] = libiconv_source(vcpkg)
        files['project-source.tar.gz'] = subprocess.check_output(['git', '-c', 'core.autocrlf=false', 'archive', '--format=tar.gz', self.sha, 'xutils-cpp'], cwd=ROOT)
        buffer = io.BytesIO()
        with zipfile.ZipFile(buffer, 'w', zipfile.ZIP_DEFLATED) as archive:
            for f in port.iterdir():
                if f.is_file():
                    archive.writestr(f.name, f.read_bytes())
        files['port-recipe.zip'] = buffer.getvalue()
        files['README.zh-CN.md'] = '''# Encx LGPL 重链接

GNU libiconv 1.18 LGPL2.1：允许修改库及重新链接应用，允许为调试库修改而逆向工程应用。附完整原源码、实际vcpkg配方/补丁、当前应用源码及原对象/库。使用合法VS x64 Native Tools运行 python relink.py --link <link.exe绝对路径> --iconv <替换库绝对路径> --charset <替换charset.lib绝对路径> --output <新exe绝对路径>。原版重链可用本目录iconv.lib；charset-debug.lib名称为兼容F11格式保留，此次实际内容是Release charset.lib。重建库时按port-recipe应用补丁，使用相同x64/静态CRT Release配置；原对象可替换兼容库，不需要重建应用。未分发独立GPL iconv程序。重链材料打包前检查开发路径，VS/SDK由用户合法提供。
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

    def publish_dotnet(self, project, dest):
        args = ['dotnet', 'publish', project, '-c', 'Release', '-r', RID, '-o', dest,
                '-p:PublishAot=true', '-p:RuntimeFrameworkVersion=10.0.15', '-p:TreatWarningsAsErrors=true']
        if WIN:
            # 不让 NativeAOT 在成品 PE 中记录本机的 PDB 绝对路径。
            args.append('-p:NativeDebugSymbols=false')
        self.run(args, self.net_driver)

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
            self.toolchains['cxx'] = self.run([os.environ.get('CXX') or 'c++', '--version'])
        self.run(['pwsh', '-NoProfile', '-File', 'samples/generate.ps1'])
        self.run([sys.executable, 'scripts/tests/release-package.Tests.py'])
        test_env = dict(os.environ, XUTILS_TEST_EVIDENCE_ROOT=str(self.logs/'test-process-streams'))
        # 整套项目仍全量执行；限制宿主并发，避免小型runner上多个阻塞进程夹具争抢线程/CPU。
        self.run(['dotnet', 'test', ROOT/'xutils-dotnet/XUtils.slnx', '-c', 'Release', '-m:1',
                  '--logger', 'trx', '--', 'RunConfiguration.MaxCpuCount=1'], self.net_driver, env=test_env)
        for tool, project in DOTNET.items():
            dest = self.out/'dotnet'/tool
            self.publish_dotnet(project, dest)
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
        self.ctest(build)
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
        report = self.logs/'smoke-report.json'
        self.run(['pwsh', '-NoProfile', '-File', 'scripts/smoke.ps1', '-Tool', 'all', '-Json',
                  '-ReportPath', report, '-BinariesRoot', self.native])
        smoke = read(report)
        check_smoke(smoke)
        for tool, (version, source) in HISTORY.items():
            checkout = self.out/('history-'+tool)
            self.run(['git', 'clone', '--no-hardlinks', '--no-checkout', ROOT, checkout])
            self.run(['git', 'checkout', '--detach', source], checkout)
            installed = None
            if tool == 'whichx':
                dest = self.out/'old-dotnet'
                self.publish_dotnet(checkout/'xutils-dotnet/src/Whichx', dest)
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
    scripts = ('release-package.py', 'consume-distribution.py', 'release-gate.py', 'check-portable.py')
    for name in scripts:
        shutil.copyfile(ROOT/'scripts'/name, bundle/name)
    shutil.copyfile(ROOT/'LICENSE', bundle/'LICENSE')
    (bundle/'README.zh-CN.md').write_text(
        '# 双平台候选包\n\n当前版本与用于验证升级的旧版本分目录存放。索引记录构建提交和文件摘要。'
        '请先核实来源，再查阅包内的依赖、许可和系统要求。\n\n'
        '在候选包根目录执行以下命令。使用新的工作目录和报告路径。验证过程不会修改永久 PATH 或本机安装。\n\n'
        '```text\npython consume-distribution.py --bundle <本目录绝对路径> --work <新目录> --output <报告路径>\n```\n',
        encoding='utf-8')
    companions = {n:p.sha((bundle/n).read_bytes()) for n in (*scripts, 'LICENSE', 'README.zh-CN.md')}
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


def tamper_check(inputs, output, *, bundle=None):
    """对同轮真实输入做独立aggregate坏包负例，不重建、不执行载荷、不污染原包。"""
    inputs, output = inputs.resolve(), output.resolve()
    if bundle is not None:
        bundle = p.no_links(bundle.absolute())
        if bundle.exists() or bundle.parent != inputs.parent or bundle == output:
            raise ValueError('复验包必须写入与输入并列的新目录')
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
            if bundle is not None:
                # 只移交同一文件系统中复验通过的目录。负例和首次汇总始终留在临时目录。
                clean_after.rename(bundle)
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
    return versions.source_version(tool, ROOT)


def check_smoke(report):
    # 完整候选逐个要求版本用例通过。链接、文件系统等条件用例可以跳过，必须单列。
    cases, counts = report['cases'], report['summary']
    passed = {case['command'] for case in cases if case['status'] == 'PASS'}
    required = {t: {t+' -V', t+' --version'} for t in versions.TOOLS}
    missing = {t for t, options in required.items() if options.isdisjoint(passed)}
    if missing:
        raise ValueError('业务冒烟缺少通过用例（版本）：'+str(sorted(missing)))
    for case in cases:
        if case['status'] == 'SKIP':
            if any(case['command'] in options for options in required.values()):
                raise ValueError('必验版本用例跳过：'+case['command'])
            print('冒烟跳过', case['name'], case['note'], file=sys.stderr)
        elif case['status'] != 'PASS':
            raise ValueError('业务冒烟未通过：'+case['command'])
    skipped = sum(case['status'] == 'SKIP' for case in cases)
    if (counts['failed'] or counts['passed'] != len(cases) - skipped or
            counts['skipped'] != skipped or counts['total'] != len(cases)):
        raise ValueError('冒烟汇总与逐项结果不一致')


def affected_tools(paths):
    """单品改动收窄到产品。共享、未知或已删除的产品路径按所在栈展开。"""
    all_tools = set(DOTNET) | GO | CPP
    if paths is None:
        return all_tools
    chosen = set()
    for path in paths:
        if path.endswith('.md') or path == 'scripts/smoke/report.ps1':
            continue
        stack, area, folder, *_ = (path + '///').split('/')
        if path in ('samples/generate.ps1', 'scripts/smoke.ps1') or path.startswith('scripts/smoke/'):
            if path.startswith('scripts/smoke/cases/') and Path(path).stem in all_tools:
                chosen.add(Path(path).stem)
            else:
                chosen.update(all_tools)
        elif path in ('global.json', 'scripts/dotnet-sdk.json'):
            chosen.update(DOTNET)
        elif path == 'scripts/go-quality.json':
            chosen.update(GO)
        elif stack == 'xutils-dotnet':
            name = folder.split('.')[0].lower()
            if area in ('src', 'tests') and name in DOTNET:
                chosen.add(name)
            else:
                chosen.update(DOTNET)
        elif stack == 'xutils-go':
            if area == 'internal' and folder in ('cli', 'core', 'output'):
                chosen.add('sizex')
            elif area in ('cmd', 'internal') and folder in GO:
                chosen.add(folder)
            else:
                chosen.update(GO)
        elif stack == 'xutils-cpp':
            if area in ('apps', 'tests') and folder in CPP:
                chosen.add(folder)
            else:
                chosen.update(CPP)
    return chosen


def check_native_payload(payload, executable):
    privacy.check_binary(payload[executable], executable)
    for name, data in payload.items():
        if name.lower().endswith(('.dll', '.lib', '.obj')):
            privacy.check_binary(data, name)


def check_commits(base, head='HEAD'):
    """只看基线之外的提交；PR 的临时合并节点由调用方排除。"""
    def resolve(ref):
        return subprocess.check_output(
            ['git', 'rev-parse', '--verify', '--end-of-options', ref+'^{commit}'],
            cwd=ROOT, timeout=30, text=True).strip()

    revs = resolve(base)+'..'+resolve(head)
    log = subprocess.check_output(['git', 'log', '--format=%h%x09%P%x09%s', revs, '--'],
                                  cwd=ROOT, timeout=60).decode('utf-8')
    merges = []
    pattern = re.compile(r'(?:feat|fix|refactor|perf|docs|test|build|ci|style|chore|revert)'
                         r'(?:\([a-z0-9][a-z0-9./_-]*\))?!?: (\S.*)')
    for line in log.split('\n'):
        if not line:
            continue
        short, parents, subject = line.split('\t', 2)
        if ' ' in parents:
            merges.append(short)
        match = pattern.fullmatch(subject)
        if (not match or not re.search(r'[\u3400-\u9fff]', match[1])
                or re.match(r'集成任务|归档本批|完成阶段|更新状态$|记录验收结果$', match[1])):
            raise ValueError(f'{short} 请用 Conventional Commits 写清中文变更，例如 fix(whichx): 修复空路径解析')
    if merges:
        # 合并是否有独立价值取决于实际改动，不能只凭标题或父提交数判定。
        sample = '、'.join(merges[:3]) + (' 等' if len(merges) > 3 else '')
        print(f"新增 {len(merges)} 个合并提交（{sample}）。请核对相对第一父提交的差异和保留分支历史的理由。",
              file=sys.stderr)


def changed_paths(document, sha):
    """比较 PR 的实际合并结果与主干基线，单独验证提交者的标题。"""
    def git(*args):
        return subprocess.run(['git', *args], cwd=ROOT, capture_output=True, timeout=60)

    if not re.fullmatch('[0-9a-f]{40}', sha) or git('rev-parse', 'HEAD').stdout.strip() != sha.encode():
        raise ValueError('检出提交与事件 SHA 不符')
    pr = document['pull_request']
    if pr['base']['ref'] != 'master':
        raise ValueError('只检查面向 master 的 PR')
    base = pr['base']['sha']
    if not isinstance(base, str) or not re.fullmatch('[0-9a-f]{40}', base):
        raise ValueError('缺少合法的变更基线')
    diff = git('diff', '--no-renames', '--name-only', '-z', base, sha, '--')
    if diff.returncode:
        raise ValueError('无法核实 PR 差异基线，停止检查')
    target = pr['head']['sha']
    if not isinstance(target, str) or not re.fullmatch('[0-9a-f]{40}', target):
        raise ValueError('缺少合法的提交范围')
    check_commits(base, target)
    return [os.fsdecode(name) for name in diff.stdout.split(b'\0') if name]


def go_test_packages(name):
    folders = ['cli', 'core', 'output'] if name == 'sizex' else [name]
    return ['./cmd/' + name, './internal/cliio', *[f'./internal/{p}/...' for p in folders]]


def dotnet_test_project(name):
    tests = DOTNET[name].stem + '.Tests'
    return ROOT/'xutils-dotnet/tests'/tests/(tests + '.csproj')


def test_affected(targets):
    """定向测试只用已登记的产品名。每个栈仅准备一次依赖和夹具。"""
    if not isinstance(targets, list) or not targets or any(not isinstance(t, str) for t in targets):
        raise ValueError('定向测试缺少明确产品')
    selected = set(targets)
    if not selected <= versions.TOOLS or not selected <= set(DOTNET) | GO | CPP:
        raise ValueError('定向测试包含未登记产品')

    def run(*args, cwd=ROOT):
        print('执行', *args, flush=True)
        subprocess.run(args, cwd=cwd, check=True)

    run('pwsh', '-NoProfile', '-File', 'samples/generate.ps1')
    dotnet = selected.intersection(DOTNET)
    if dotnet:
        projects = ([ROOT/'xutils-dotnet/XUtils.slnx'] if dotnet == set(DOTNET)
                    else [dotnet_test_project(name) for name in sorted(dotnet)])
        for project in projects:
            run('dotnet', 'test', project, '-c', 'Release', '-m:1', '--', 'RunConfiguration.MaxCpuCount=1')
    go = selected & GO
    if go:
        packages = ['./...'] if go == GO else sorted({p for name in go for p in go_test_packages(name)})
        run('go', 'test', *packages, cwd=ROOT/'xutils-go')
    cpp = selected & CPP
    if cpp:
        here = ROOT/'xutils-cpp'
        run('cmake', '--preset', 'default', cwd=here)
        run('cmake', '--build', '--preset', 'default', '--parallel', '2', cwd=here)
        pattern = ['-R', '^(' + '|'.join(sorted(cpp)) + ')_'] if cpp != CPP else []
        run('ctest', '--preset', 'default', '--no-tests=error', *pattern, cwd=here)


def pipeline_plan(event, ref, repository, *, head_repository=None, head_ref=None,
                  certification='contract', paths=()):
    full = event == 'workflow_dispatch'
    pr = event == 'pull_request'
    if not (pr or full):
        raise ValueError('只允许 PR 检查和手动候选')
    if certification != ('candidate' if full else 'contract'):
        raise ValueError('只有手动运行可选择完整候选')
    if not re.fullmatch(r'[^/\s]+/[^/\s]+', repository) or not (
            re.fullmatch(r'refs/pull/[0-9]+/merge', ref) if pr else ref == 'refs/heads/master'):
        raise ValueError('只接受 master 或 PR 合并结果，不接受标签')
    if pr and not (head_repository and head_ref and re.fullmatch(r'[^/\s]+/[^/\s]+', head_repository)):
        raise ValueError('PR 缺少真实 head 仓库或分支')
    if pr and paths is None:
        raise ValueError('缺少 PR 差异基线')
    targets = set() if full else affected_tools(paths)
    if not targets <= versions.TOOLS:
        raise ValueError('定向选择包含未登记产品')
    scope = 'candidate' if full else 'affected' if targets else 'contract'
    platforms = [dict(os='ubuntu-24.04', rid='linux-x64')]
    if full:
        platforms.append(dict(os='windows-2025', rid='win-x64'))
    checks = module('regression').ci_checks(None if full else paths)
    if full and not checks:
        raise ValueError('完整候选缺少工程检查')
    return dict(event=event, ref=ref, scope=scope, full=full, checks=checks,
                label='、'.join(sorted(targets)) if len(targets) <= 4 else f'{len(targets)} 个相关工具',
                concurrencyGroup=f'xutils-candidate-{ref}' if full else f'xutils-pr-{ref}',
                cancelInProgress=pr, targets=sorted(targets), platforms=platforms,
                dotnet=full or bool(targets.intersection(DOTNET)), go=full or bool(targets & GO),
                cpp=full or bool(targets & CPP))


def summary(text):
    print(text, flush=True)
    if os.environ.get('GITHUB_STEP_SUMMARY'):
        with open(os.environ['GITHUB_STEP_SUMMARY'], 'a', encoding='utf-8') as stream:
            stream.write(text + '\n')


def check_docs(paths):
    """只检查改动过的说明文档的本地目标。模板、包内链接由发行测试核对。"""
    from urllib.parse import unquote, urlsplit
    count = 0
    for path in paths or ():
        if not path.endswith(('.md', '.mdc')) or path.startswith('docs/distribution/'):
            continue
        source = ROOT / path
        if not source.is_file() or source.is_symlink():
            continue
        text = re.sub(r'(?ms)^(\x60{3,}|~{3,}).*?^\1\s*$', '', source.read_text('utf-8-sig'))
        for link in re.findall(r'\]\(([^)\s]+)(?:\s+"[^"\n]*")?\)', text):
            url = urlsplit(link)
            if url.scheme or url.netloc or not url.path:
                continue
            target = (source.parent / unquote(url.path)).resolve()
            if not target.is_relative_to(ROOT) or not target.exists():
                raise ValueError(f'本地链接失效 {path} → {link}')
            count += 1
    return count


def contract_checks(plan, paths):
    count = check_docs(paths)
    targets = '双平台全部工具' if plan['full'] else '、'.join(plan['targets']) or '无产品构建'
    summary(f"### 本次范围\n\n{targets}，核对 {count} 个变更文档链接。")
    if not plan['checks']:
        return
    evidence = ROOT / '.ci-contract'
    tests = ['--profile', 'ci-contract'] if plan['full'] else ['--check', *plan['checks']]
    # regression.run 在退出前校验报告与原件，非零和未执行的必需项必须传递给工作流。
    result = subprocess.run([sys.executable, '-B', 'scripts/regression.py', 'run', *tests,
                             '--evidence', str(evidence)], cwd=ROOT)
    report = (evidence/'report.json').read_bytes()
    rows = p.loads(report)
    if rows['selected'] != plan['checks']:
        raise ValueError('执行的工程检查与选择范围不符')
    selected = {r['id']: r for r in rows['checks'] if r['id'] in plan['checks']}
    for name in plan['checks']:
        row = selected[name]
        summary(f"- {name} · {row['status']}")
        if row['status'] != 'passed':
            print(f"{name} | {row.get('reason', '')}", file=sys.stderr)
            for stream in ('stderr.bin', 'stdout.bin'):
                log = evidence/name/stream
                if log.exists():
                    for line in log.read_bytes()[-3500:].decode('utf-8', 'replace').splitlines():
                        print(f'{name} | {line}', file=sys.stderr)
    summary(f"\n检查报告 SHA256 `{p.sha(report)}`")
    result.check_returncode()
    if any(row['status'] != 'passed' for row in selected.values()):
        raise ValueError('必要工程检查未通过')


def pipeline_gate(results, digest):
    jobs = ('contract', 'build', 'packages', 'consumer')
    if set(results) != set(jobs) or any(not isinstance(results[job], dict)
                                        or results[job].get('result') != 'success' for job in jobs):
        raise ValueError('候选必要作业未全部成功')
    if not re.fullmatch('[0-9a-f]{64}', digest):
        raise ValueError('候选缺少校验清单摘要')
    return dict(ok=True, run=os.environ.get('GITHUB_RUN_ID'), sha=os.environ.get('GITHUB_SHA'), sha256=digest)


def usage():
    """统计只读，缺失用量不改变候选的作业结论。展示观测值，避免推断账户账单。"""
    from datetime import datetime

    def get(path):
        repo, run = os.environ['GITHUB_REPOSITORY'], os.environ['GITHUB_RUN_ID']
        if not re.fullmatch(r'[\w.-]+/[\w.-]+', repo) or not run.isdigit():
            raise ValueError('无法确定本次运行')
        request = urllib.request.Request(f'https://api.github.com/repos/{repo}/actions/runs/{run}/{path}?per_page=100')
        request.add_unredirected_header('Authorization', 'Bearer ' + os.environ['GH_TOKEN'])
        with urllib.request.urlopen(request, timeout=10) as response:
            return json.load(response)

    try:
        jobs = get('jobs')['jobs']
        artifacts = get('artifacts')['artifacts']
        lines = ['### 候选资源用量（不含本汇总作业）']
        for job in jobs:
            if job['started_at'] and job['completed_at']:
                seconds = (datetime.fromisoformat(job['completed_at']) - datetime.fromisoformat(job['started_at'])).total_seconds()
                lines.append(f"- {job['name']} · {seconds:.0f} 秒")
        size = sum(a['size_in_bytes'] for a in artifacts)
        lines.append(f"- {len(artifacts)} 份工件共 {size:,} 字节。保留 24 小时估算 {size*24/2**30:.2f} GiB·小时。")
        lines.append('这是当次运行的观测值。计费分钟、累计存储和剩余额度以账户账单为准。')
        summary('\n'.join(lines))
    except (KeyError, ValueError, TypeError, OSError, http.client.HTTPException) as exc:
        print(f'::warning::无法读取本轮资源统计（{type(exc).__name__}），请从运行页面核对。')


def cache_keys(identity):
    """精确键，无restore前缀；缓存永不包含工具产物、安装树或build目录。"""
    required = {'platform', 'architecture', 'compiler', 'sdk', 'runtime', 'triplets', 'baseline',
                'manifests', 'nugetInputs', 'configuration'}
    if set(identity) != required or identity['platform'] not in ('win-x64', 'linux-x64') or identity['architecture'] != 'x64':
        raise ValueError('缓存身份字段或平台无效')
    if not identity['compiler'] or not identity['triplets'] or not re.fullmatch(r'[0-9a-f]{40}', identity['baseline']):
        raise ValueError('缓存缺少编译器、triplet或固定基线')
    # 两种缓存都带完整环境隔离，NuGet仍在每次restore时执行项目审计。
    digest = p.sha(p.encoded(identity))
    # 首次切换 cvtres 临时目录时，旧 Windows ABI 缓存可能包含用户路径。
    prefix = 'xutils-vcpkg-v2-' if identity['platform'] == 'win-x64' else 'xutils-vcpkg-v1-'
    return dict(nugetKey='xutils-nuget-v1-'+digest, vcpkgKey=prefix+digest)


def cache_plan(root=ROOT):
    if platform.machine().lower() not in ('amd64', 'x86_64'):
        raise ValueError('当前缓存与发布认证只支持原生x64')
    policy = read(root/'scripts/dotnet-sdk.json')
    manifest = read(root/'xutils-cpp/vcpkg.json')
    compiler_info = dict(windowsSdk=os.environ.get('WindowsSDKVersion'), toolset=os.environ.get('VCToolsVersion'))
    for language, default in (('CC', 'cl' if WIN else 'cc'), ('CXX', 'cl' if WIN else 'c++')):
        compiler = os.environ.get(language) or default
        if not shutil.which(compiler):
            raise ValueError('缓存身份采集缺少实际编译器：'+language)
        probe = subprocess.run([compiler, *([] if WIN else ['--version'])], capture_output=True, timeout=30)
        if probe.returncode not in ((0, 2) if WIN else (0,)) or not (probe.stdout or probe.stderr):
            raise ValueError('无法核实缓存编译器身份：'+language)
        compiler_info[language] = dict(executableSha256=p.sha(Path(shutil.which(compiler)).read_bytes()),
                                       stdoutSha256=p.sha(probe.stdout), stderrSha256=p.sha(probe.stderr))
    current = {'current': p.sha((root/'xutils-cpp/vcpkg.json').read_bytes()),
               'ports': p.sha((root/'scripts/openssl-runtime-paths.patch').read_bytes()),
               'recipe': p.sha((root/'scripts/ci.py').read_bytes())}
    current['proctree-history'] = p.sha(subprocess.check_output(
        ['git', 'show', HISTORY['proctree'][1]+':xutils-cpp/vcpkg.json'], cwd=root))
    inputs = [root/'global.json', root/'scripts/dotnet-sdk.json', root/'xutils-dotnet/nuget.config',
              *sorted((root/'xutils-dotnet').rglob('*.csproj')), *sorted((root/'xutils-dotnet').rglob('packages.lock.json')),
              *sorted((root/'xutils-dotnet').glob('Directory.Build.*'))]
    # 不采集obj/安装缓存；所有输入来自Git管理的项目/锁定策略。
    nuget = {path.relative_to(root).as_posix():p.sha(path.read_bytes()) for path in inputs if 'obj' not in path.parts}
    nuget['whichx-history'] = p.sha(subprocess.check_output(
        ['git', 'show', HISTORY['whichx'][1]+':xutils-dotnet/src/Whichx/Whichx.csproj'], cwd=root))
    identity = dict(platform=RID, architecture='x64', compiler=compiler_info, sdk=policy['sdk'], runtime=policy['runtime'],
                    triplets=['x64-windows', 'x64-windows-static'] if WIN else ['x64-linux'],
                    baseline=manifest['builtin-baseline'], manifests=current, nugetInputs=nuget, configuration='Release')
    return dict(format=1, identity=identity, **cache_keys(identity),
                paths=dict(nuget='.ci-cache/nuget', vcpkg='.ci-cache/vcpkg-binary'),
                restorePrefixes=[], productsCached=False)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest='command', required=True)
    build = sub.add_parser('build'); build.add_argument('--output', type=Path, required=True)
    build.add_argument('--performance-mode', choices=('strict', 'hosted-report'), default='strict')
    agg = sub.add_parser('aggregate'); agg.add_argument('--inputs', type=Path, required=True); agg.add_argument('--output', type=Path, required=True)
    negative = sub.add_parser('tamper-check'); negative.add_argument('--inputs', type=Path, required=True); negative.add_argument('--output', type=Path, required=True)
    negative.add_argument('--bundle', type=Path, help='将复验通过的完整分发保存到输入旁的新目录')
    sub.add_parser('route').add_argument('--check', action='store_true', help='执行选中的文档和脚本检查')
    sub.add_parser('affected', help='只测试本次改动选中的工具')
    sub.add_parser('plan', help='只读输出事件调用计划')
    sub.add_parser('commits', help='核对基线之后的提交标题并提示合并节点').add_argument('--base', required=True)
    cache = sub.add_parser('cache-plan', help='采集实际编译器和固定依赖输入，输出精确缓存键')
    cache.add_argument('--output', type=Path, required=True)
    sub.add_parser('gate', help='核对完整候选的必要作业和摘要')
    sub.add_parser('usage', help='只读汇总本次候选资源消耗')
    args = parser.parse_args(argv)
    if not WIN and args.command in ('build', 'cache-plan') and not (os.getenv('CC') or os.getenv('CXX')):
        if shutil.which('gcc-13') and shutil.which('g++-13'):
            os.environ.update(CC='gcc-13', CXX='g++-13')
    if args.command == 'commits':
        check_commits(args.base)
    elif args.command == 'build':
        Build(args.output, performance_mode=args.performance_mode).execute()
    elif args.command == 'aggregate':
        aggregate(args.inputs, args.output)
    elif args.command == 'tamper-check':
        tamper_check(args.inputs, args.output, bundle=args.bundle)
    elif args.command == 'usage':
        usage()
    elif args.command == 'gate':
        value = pipeline_gate(json.loads(os.environ['RESULTS']), os.environ['SUMS_SHA'])
        summary(f"### 双平台候选通过\n\n运行 `{value['run']}`，提交 `{value['sha']}`。"
                f"\n\nSHA256SUMS 的 SHA256 为 `{value['sha256']}`。请在工件过期前获取并在本地复核。")
    elif args.command == 'affected':
        test_affected(json.loads(os.environ['TARGETS']))
    elif args.command in ('route', 'plan'):
        event = os.environ.get('GITHUB_EVENT_NAME')
        document = read(os.environ['GITHUB_EVENT_PATH']) if os.environ.get('GITHUB_EVENT_PATH') else {}
        head = document.get('pull_request', {}).get('head', {})
        paths = ()
        ref = os.environ['GITHUB_REF']
        if event == 'pull_request':
            paths = changed_paths(document, os.environ['GITHUB_SHA'])
        value = pipeline_plan(event, ref, os.environ.get('GITHUB_REPOSITORY', 'local/xutils'),
                              head_repository=head.get('repo', {}).get('full_name'), head_ref=head.get('ref'),
                              certification=os.environ.get('CERTIFICATION', 'contract'), paths=paths)
        print(json.dumps(value, ensure_ascii=False), flush=True)
        if args.command == 'route' and args.check:
            if value['full']:
                import tomllib
                cfg = tomllib.loads((ROOT/'distribution.toml').read_text('utf-8'))
                repo = document['repository']
                if (repo['full_name'] != cfg['repo'] or repo['id'] != cfg['source_id'] or
                        repo['owner']['id'] != cfg['owner_id'] or type(repo['private']) is not bool or repo['fork'] or
                        os.environ['GITHUB_RUN_ATTEMPT'] != '1'):
                    raise ValueError('请从项目仓库 master 发起新的手动候选，不能混用重跑工件')
            contract_checks(value, paths)
        if args.command == 'route' and os.environ.get('GITHUB_OUTPUT'):
            with open(os.environ['GITHUB_OUTPUT'], 'a', encoding='utf-8') as stream:
                for key in ('scope', 'label', 'targets', 'platforms', 'dotnet', 'go', 'cpp'):
                    item = value[key] if key in ('scope', 'label') else json.dumps(value[key], separators=(',', ':'))
                    print(f'{key}={item}', file=stream)
    else:
        value = cache_plan()
        write_new(args.output, p.encoded(value))
        print(json.dumps(value, ensure_ascii=False))
        if os.environ.get('GITHUB_OUTPUT'):
            with open(os.environ['GITHUB_OUTPUT'], 'a', encoding='utf-8') as stream:
                for key in ('nugetKey', 'vcpkgKey'):
                    stream.write(key+'='+value[key]+'\n')


if __name__ == '__main__':
    main()
