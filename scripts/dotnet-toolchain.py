""".NET任务私有准备与运行：固定SDK，保持审计，定点恢复；不修改系统安装。"""
import argparse
from contextlib import contextmanager
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import platform
import re
import shutil
import signal
import stat
import subprocess
import sys
import tarfile
import tempfile
import threading
import time
from urllib.parse import urlparse
from urllib.request import urlopen
import uuid
import xml.etree.ElementTree as ET
import zipfile

REPO = Path(__file__).resolve().parents[1]
MARKER = 'xutils-dotnet-owner.json'


def read(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))


def save(path, value):
    with path.open('x', encoding='utf-8') as stream:
        json.dump(value, stream, ensure_ascii=False, indent=2)


def digest(path, algorithm='sha256'):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, algorithm).hexdigest()


def require(condition, message):
    if not condition:
        raise ValueError(message)


def safe_path(path):
    """先检查原始绝对路径链，不先resolve而隐藏链接或junction。"""
    path = Path(os.path.abspath(path))
    for part in [*reversed(path.parents), path]:
        try:
            info = part.lstat()
        except FileNotFoundError:
            continue
        if stat.S_ISLNK(info.st_mode) or getattr(info, 'st_file_attributes', 0) & 0x400:
            raise ValueError(f'路径链包含链接，拒绝接管：{part}')
    return path


def policy(repo):
    repo = safe_path(repo)
    selector = read(repo/'global.json')['sdk']
    data = read(repo/'scripts/dotnet-sdk.json')
    props = ET.parse(repo/'xutils-dotnet/Directory.Build.props')
    runtime = props.findtext('.//XutilsRuntimeVersion')
    require(selector == dict(version=data['sdk'], rollForward='disable', allowPrerelease=False), 'SDK选择器与官方工件清单不一致')
    require(data['schemaVersion'] == 1 and runtime == data['runtime'], 'runtime策略不一致')
    require(set(data['platforms']) == {'win-x64', 'linux-x64'}, '仅验证Windows/Linux x64')
    for rid, item in data['platforms'].items():
        extension = '.zip' if rid == 'win-x64' else '.tar.gz'
        expected = f"https://builds.dotnet.microsoft.com/dotnet/Sdk/{data['sdk']}/dotnet-sdk-{data['sdk']}-{rid}{extension}"
        require(item['url'] == expected and re.fullmatch(r'[0-9a-fA-F]{128}', item['sha512']), 'SDK来源或hash未固定')
    paths = ('global.json', 'scripts/dotnet-sdk.json', 'xutils-dotnet/Directory.Build.props',
             'xutils-dotnet/Directory.Build.targets', 'xutils-dotnet/nuget.config')
    data['inputs'] = {p: digest(repo/p) for p in paths}
    data['fingerprint'] = hashlib.sha256(json.dumps(data['inputs'], sort_keys=True).encode()).hexdigest()
    return data


def native_rid():
    if platform.machine().lower() not in ('x86_64', 'amd64'):
        raise ValueError('当前准备策略只支持x64；不交叉冒充目标平台验收')
    if sys.platform == 'win32':
        return 'win-x64'
    if sys.platform.startswith('linux'):
        return 'linux-x64'
    raise ValueError('当前准备策略仅验证Windows和Linux')


class Context:
    def __init__(self, repo, root, rid=None):
        self.repo = safe_path(repo)
        self.root = safe_path(root)
        self.policy = policy(self.repo)
        self.rid = rid or native_rid()
        self.sdk = self.root/'sdk'
        self.exe = self.sdk/('dotnet.exe' if self.rid == 'win-x64' else 'dotnet')

    def identity(self):
        return dict(format=1, root=str(self.root), rid=self.rid, policy=self.policy['fingerprint'])

    @contextmanager
    def exclusive(self, initialize=False):
        safe_path(self.root)
        if not self.root.exists():
            if not initialize:
                raise ValueError('任务目录尚未准备，请先运行prepare')
            self.root.mkdir(parents=True)
        marker = safe_path(self.root/MARKER)
        if not marker.exists():
            if not initialize or any(self.root.iterdir()):
                raise ValueError('拒绝接管无身份标记的非空目录')
            save(marker, self.identity())
        if read(marker) != self.identity():
            raise ValueError('任务目录身份、平台或策略已改变；保留原目录并为新策略选择新目录')
        lock = safe_path(self.root/'operation.lock')
        try:
            stream = lock.open('x', encoding='utf-8')
        except FileExistsError as exc:
            raise ValueError('任务目录正在使用或上次中断；核实记录的PID已退出后才可移除operation.lock') from exc
        try:
            with stream:
                json.dump(dict(pid=os.getpid(), started=datetime.now(timezone.utc).isoformat()), stream)
            for name in ('downloads', 'logs', 'quarantine', 'packages', 'http', 'cli-home'):
                safe_path(self.root/name).mkdir(exist_ok=True)
            try:
                yield
            except Exception as error:
                self.event('failure', dict(errorType=type(error).__name__, reason=str(error)))
                raise
        finally:
            lock.unlink()

    def event(self, name, data):
        save(self.root/'logs'/f'{time.time_ns()}-{name}.json', data)

    def quarantine(self, path):
        path = safe_path(path)
        require(path.is_relative_to(self.root) and path != self.root, '恢复路径不属于本任务')
        if not path.exists():
            raise ValueError(f'恢复目标不存在：{path}')
        target = self.root/'quarantine'/f'{time.time_ns()}-{path.name}'
        path.rename(target)
        self.event('quarantine', dict(source=str(path), preserved=str(target)))

    def environment(self):
        # Git工具测试会向上发现父仓库，因此TEMP不可放在源码树或其父Git仓库里。
        key = hashlib.sha256(str(self.root).encode()).hexdigest()[:16]
        temp = safe_path(Path(tempfile.gettempdir())/('xutils-dotnet-'+key))
        if any((p/'.git').exists() for p in [temp, *temp.parents]):
            raise ValueError('宿主TEMP位于Git仓库内；为本次进程指定仓库外TEMP后重试')
        temp.mkdir(exist_ok=True)
        marker = safe_path(temp/MARKER)
        expected = dict(format=1, workRoot=str(self.root))
        if not marker.exists():
            if any(temp.iterdir()):
                raise ValueError('拒绝复用归属不明的TEMP目录')
            save(marker, expected)
        if read(marker) != expected:
            raise ValueError('TEMP归属标记不匹配')
        receipt = self.root/'temporary-directory.json'
        if receipt.exists():
            require(read(receipt) == dict(path=str(temp)), 'TEMP位置发生改变')
        else:
            save(receipt, dict(path=str(temp)))
        env = dict(os.environ)
        for name in ('MSBuildSDKsPath', 'DOTNET_MSBUILD_SDK_RESOLVER_SDKS_DIR', 'DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR',
                     'DOTNET_ROLL_FORWARD', 'DOTNET_ROLL_FORWARD_TO_PRERELEASE'):
            env.pop(name, None)
        env.update(DOTNET_ROOT=str(self.sdk), DOTNET_HOST_PATH=str(self.exe), PATH=str(self.sdk)+os.pathsep+env.get('PATH', ''),
            DOTNET_CLI_HOME=str(self.root/'cli-home'), NUGET_PACKAGES=str(self.root/'packages'), NUGET_HTTP_CACHE_PATH=str(self.root/'http'),
            NUGET_PLUGINS_CACHE_PATH=str(self.root/'plugins'), TEMP=str(temp), TMP=str(temp), TMPDIR=str(temp),
            DOTNET_GENERATE_ASPNET_CERTIFICATE='false', DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false',
            DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1',
            DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='1', DOTNET_CLI_UI_LANGUAGE='en', DOTNET_NOLOGO='1',
            MSBUILDDISABLENODEREUSE='1', DOTNET_CLI_USE_MSBUILD_SERVER='0', UseSharedCompilation='false',
            RestoreConfigFile=str(self.repo/'xutils-dotnet/nuget.config'), NuGetAudit='true', NuGetAuditMode='all', NuGetAuditLevel='low')
        return env


def download(url, path, expected):
    """固定HTTPS来源与大小上界；失败只保留本任务.partial，不落成有效归档。"""
    if urlparse(url).scheme != 'https':
        raise ValueError('下载必须使用HTTPS')
    partial = path.with_suffix(path.suffix+'.partial')
    safe_path(partial)
    for attempt in range(3):
        try:
            with urlopen(url, timeout=60) as response, partial.open('wb') as output:
                if urlparse(response.url).scheme != 'https':
                    raise ValueError('拒绝降级到HTTP')
                total = 0
                while block := response.read(1024*1024):
                    total += len(block)
                    if total > 1024**3:
                        raise ValueError('SDK归档超过1GiB上界')
                    output.write(block)
            if digest(partial, 'sha512').lower() != expected.lower():
                raise ValueError('官方SDK SHA512不匹配；保留.partial供诊断')
            partial.rename(path)
            return
        except (OSError, TimeoutError):
            if attempt == 2:
                raise
            time.sleep(attempt+1)


def safe_member(name):
    p = PurePosixPath(name)
    if p.is_absolute() or '..' in p.parts or '\\' in name or ':' in name:
        raise ValueError('归档路径越界')


def extract(archive, target):
    target.mkdir(exist_ok=False)
    if archive.suffix == '.zip':
        with zipfile.ZipFile(archive) as src:
            entries = src.infolist()
            if sum(e.file_size for e in entries) > 3*1024**3 or len(entries) > 30000:
                raise ValueError('SDK解包规模异常')
            for e in entries:
                safe_member(e.filename)
                if stat.S_ISLNK(e.external_attr >> 16):
                    raise ValueError('ZIP中的链接不允许')
            src.extractall(target)
    else:
        with tarfile.open(archive) as src:
            entries = src.getmembers()
            if sum(e.size for e in entries) > 3*1024**3 or len(entries) > 30000:
                raise ValueError('SDK解包规模异常')
            for e in entries:
                safe_member(e.name)
                if not (e.isfile() or e.isdir() or e.issym() or e.islnk()):
                    raise ValueError('SDK归档含特殊设备')
            src.extractall(target, filter='data')


def tree_manifest(root):
    result = {}
    for p in sorted(root.rglob('*')):
        name = p.relative_to(root).as_posix()
        if os.name == 'nt' and getattr(p.lstat(), 'st_file_attributes', 0) & 0x400:
            raise ValueError('Windows SDK目录中出现链接或junction')
        if p.is_symlink():
            if not p.resolve().is_relative_to(root.resolve()):
                raise ValueError('SDK内部链接越界')
            result[name] = dict(link=os.readlink(p))
        elif p.is_file():
            result[name] = dict(sha256=digest(p), executable=bool(p.stat().st_mode & stat.S_IXUSR))
    return result


def verify_sdk(ctx):
    safe_path(ctx.sdk)
    manifest = safe_path(ctx.root/'sdk-files.json')
    if not ctx.sdk.is_dir() or not manifest.is_file():
        raise ValueError('SDK尚未完整准备；运行prepare，已有中断现场先repair --sdk')
    expected = read(manifest)
    if expected['policy'] != ctx.policy['fingerprint'] or tree_manifest(ctx.sdk) != expected['files']:
        raise ValueError('SDK完整性失败；先repair --sdk，不执行损坏SDK')


def prepare(ctx):
    if ctx.sdk.exists():
        verify_sdk(ctx)
        ctx.event('prepare', dict(reused=True, sdk=ctx.policy['sdk'], policy=ctx.policy['fingerprint']))
        return
    if (ctx.root/'sdk-files.json').exists():
        raise ValueError('发现中断的SDK清单；请repair --sdk')
    item = ctx.policy['platforms'][ctx.rid]
    archive = safe_path(ctx.root/'downloads'/Path(urlparse(item['url']).path).name)
    if archive.exists() and digest(archive, 'sha512').lower() != item['sha512'].lower():
        ctx.quarantine(archive)
    if not archive.exists():
        download(item['url'], archive, item['sha512'])
    stage = ctx.root/('install-'+uuid.uuid4().hex)
    extract(archive, stage)
    files = tree_manifest(stage)
    stage.rename(ctx.sdk)
    save(ctx.root/'sdk-files.json', dict(policy=ctx.policy['fingerprint'], files=files))
    env = ctx.environment()
    version = subprocess.run([ctx.exe, '--version'], cwd=ctx.repo, env=env, capture_output=True, timeout=30)
    if version.returncode or version.stdout.decode().strip() != ctx.policy['sdk']:
        raise ValueError('实际SDK版本不符；现场保留，请repair --sdk')
    ctx.event('prepare', dict(reused=False, sdk=ctx.policy['sdk'], runtime=ctx.policy['runtime'],
        archive=str(archive), source=item['url'], archiveSha512=digest(archive, 'sha512'), files=len(files),
        policy=ctx.policy['fingerprint'], version=version.stdout.decode().strip()))


def repair(ctx, sdk=False, package=None, version=None, http=False):
    if sdk:
        for name in ('sdk', 'sdk-files.json'):
            if (ctx.root/name).exists():
                ctx.quarantine(ctx.root/name)
        prepare(ctx)
    elif http:
        ctx.quarantine(ctx.root/'http')
        (ctx.root/'http').mkdir()
    else:
        if not package or not version or not re.fullmatch(r'[a-zA-Z0-9][a-zA-Z0-9_.-]*', package) or not re.fullmatch(r'[0-9][a-zA-Z0-9.+-]*', version):
            raise ValueError('修复包须提供有效的--package和--version，禁止路径成分')
        ctx.quarantine(ctx.root/'packages'/package.lower()/version.lower())


def run(ctx, args, timeout):
    if args and args[0] == '--':
        args = args[1:]
    if not args or args[0] not in ('build', 'test', 'publish', 'restore', 'msbuild', '--info', '--version'):
        raise ValueError('run仅承接build/test/publish/restore/msbuild/--info/--version')
    verify_sdk(ctx)
    env = ctx.environment()
    name = str(time.time_ns())
    prefix = ctx.root/'logs'/name
    command = [str(ctx.exe), *args]
    started = datetime.now(timezone.utc).isoformat()
    options = dict(cwd=ctx.repo, env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    if os.name == 'nt':
        options['creationflags'] = subprocess.CREATE_NO_WINDOW | subprocess.CREATE_NEW_PROCESS_GROUP
    else:
        options['start_new_session'] = True
    child = subprocess.Popen(command, **options)
    stream_errors = []
    def pump(source, path, destination):
        display = True
        out = None
        try:
            out = path.open('xb')
        except OSError as failure:
            stream_errors.append(f'{path.name}: {failure}')
        try:
            while block := source.read1(8192):
                if out is not None:
                    try:
                        out.write(block)
                        out.flush()
                    except OSError as failure:
                        stream_errors.append(f'{path.name}: {failure}')
                        try:
                            out.close()
                        except OSError:
                            pass
                        out = None
                if display:
                    try:
                        destination.buffer.write(block)
                        destination.buffer.flush()
                    except OSError as failure:
                        stream_errors.append(str(failure))
                        display = False
        except OSError as failure:
            stream_errors.append(f'{path.name}: {failure}')
        finally:
            if out is not None:
                try:
                    out.close()
                except OSError as failure:
                    stream_errors.append(f'{path.name}: {failure}')
    threads = [threading.Thread(target=pump, args=(child.stdout, prefix.with_suffix('.stdout'), sys.stdout)),
               threading.Thread(target=pump, args=(child.stderr, prefix.with_suffix('.stderr'), sys.stderr))]
    for thread in threads:
        thread.start()
    timed_out = False
    try:
        code = child.wait(timeout=timeout)
    except (subprocess.TimeoutExpired, KeyboardInterrupt):
        timed_out = True
        if os.name == 'nt':
            subprocess.run(['taskkill', '/PID', str(child.pid), '/T', '/F'], capture_output=True, check=True)
        else:
            os.killpg(child.pid, signal.SIGKILL)
        child.wait()
        code = 124
    finally:
        for thread in threads:
            thread.join()
        child.stdout.close()
        child.stderr.close()
    if stream_errors and code == 0:
        code = 1
    save(prefix.with_suffix('.json'), dict(command=command, cwd=str(ctx.repo), started=started,
        exitCode=code, timedOut=timed_out, outputErrors=stream_errors, policy=ctx.policy['fingerprint'], inputs=ctx.policy['inputs'],
        sdk=ctx.policy['sdk'], runtime=ctx.policy['runtime'], audit='true/all/low',
        stdout=prefix.name+'.stdout', stdoutSha256=digest(prefix.with_suffix('.stdout')) if prefix.with_suffix('.stdout').exists() else None,
        stderr=prefix.name+'.stderr', stderrSha256=digest(prefix.with_suffix('.stderr')) if prefix.with_suffix('.stderr').exists() else None,
        temporaryDirectory=read(ctx.root/'temporary-directory.json')['path']))
    return code


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--repo', type=Path, default=REPO)
    p.add_argument('--work', type=Path, required=True, help='此任务独占目录，禁止共享NuGet缓存目录')
    sub = p.add_subparsers(dest='action', required=True)
    sub.add_parser('prepare', help='下载校验或复用完整SDK')
    sub.add_parser('verify', help='校验私有SDK完整性，不执行SDK或联网')
    r = sub.add_parser('repair', help='定点隔离损坏内容；保留quarantine供复核')
    group = r.add_mutually_exclusive_group(required=True)
    group.add_argument('--sdk', action='store_true')
    group.add_argument('--package')
    group.add_argument('--http-cache', action='store_true')
    r.add_argument('--version')
    r = sub.add_parser('run', help='以隔离环境执行dotnet，并保留双流及原退出码')
    r.add_argument('--timeout', type=int, default=900)
    r.add_argument('arguments', nargs=argparse.REMAINDER)
    a = p.parse_args()
    ctx = Context(a.repo, a.work)
    with ctx.exclusive(initialize=a.action == 'prepare'):
        if a.action == 'prepare':
            prepare(ctx)
        elif a.action == 'verify':
            verify_sdk(ctx)
        elif a.action == 'repair':
            repair(ctx, a.sdk, a.package, a.version, a.http_cache)
        else:
            if a.timeout <= 0:
                raise ValueError('timeout须为正数')
            return run(ctx, a.arguments, a.timeout)
    print(json.dumps(dict(action=a.action, sdk=ctx.policy['sdk'], runtime=ctx.policy['runtime'], work=str(ctx.root), ok=True), ensure_ascii=False))
    return 0


if __name__ == '__main__':
    try:
        sys.exit(main())
    except (OSError, ValueError, AssertionError, subprocess.SubprocessError, tarfile.TarError, zipfile.BadZipFile) as failure:
        print(f'.NET准备失败：{failure}', file=sys.stderr)
        sys.exit(1)
