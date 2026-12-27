"""离仓验证分发包，安装本机的全部工具，检查真实升级、失败保护与回退。"""
import argparse
import importlib.util
import json
import os
from pathlib import Path
import platform
import shutil
import subprocess
import sys

sys.dont_write_bytecode=True
SAFE={'pathx':['normalize','.','--json'],'whichx':['resolve','f11-definitely-missing-command','--json'],
      'urlx':['https://example.invalid/','--json'],'exitx':['0','--json'],
      'dnsx':['bad domain','--json'],'portcheck':['bad-target','--json'],
      'driftx':['diff','f11-missing-a.json','f11-missing-b.json','--json'],
      'runx':['show','f11-missing-record','--json'],'gitrecent':['--json','--days','invalid'],
      'gitwhy':['--json'],'sizex':['f11-missing-input','--json']}


def valid_help_probe(response):
    """帮助须正常退出且标准输出含有非空白文本。"""
    output = response.get('stdout')
    return (type(response.get('exitCode')) is int and response['exitCode'] == 0
            and not response.get('timedOut') and isinstance(output, str) and bool(output.strip()))


def valid_json_probe(response, tool, version):
    """核对固定安全探针的结果；正常查询与故意错误的输入各按其契约判定。"""
    expected = {'pathx': 0, 'urlx': 0, 'exitx': 0, 'whichx': 1,
                'dnsx': 3, 'portcheck': 3, 'driftx': 4, 'runx': 4, 'sizex': 4}.get(tool, 2)
    if type(response.get('exitCode')) is not int or response['exitCode'] != expected or response.get('timedOut'):
        return False
    try:
        model = json.loads(response.get('stdout', ''))
    except (ValueError, TypeError):
        return False
    if (not isinstance(model, dict) or model.get('tool') != tool or model.get('version') != version
            or model.get('ok') is not (expected == 0)):
        return False
    error = model.get('error')
    if expected == 0:
        return 'error' in model and error is None
    return (isinstance(error, dict) and isinstance(error.get('code'), str) and bool(error['code'].strip())
            and isinstance(error.get('message'), str) and bool(error['message'].strip()))


def missing_libraries(exe, work, environment, probe):
    """仅在私有副本中制造依赖缺失，按真实随包 DLL 或 ELF 直接依赖选取。"""
    if exe.suffix == '.exe':
        for dll in exe.parent.glob('*.dll'):
            folder = work / ('missing-' + exe.stem + '-' + dll.name)
            shutil.copytree(exe.parent, folder)
            (folder / dll.name).unlink()
            result = probe(folder / exe.name, ['--version'])
            if result['exitCode'] == 0:
                raise ValueError('缺少必需 DLL 后仍成功 ' + dll.name)
            yield dict(tool=exe.stem, file=dll.name, exitCode=result['exitCode'])
        return
    libraries = json.loads((exe.parent/'dependencies.json').read_bytes()).get('needed', [])
    if not libraries:
        return
    folder = work / ('missing-' + exe.stem)
    folder.mkdir()
    for lib in libraries:
        if not lib or Path(lib).name != lib or lib in ('.', '..'):
            raise ValueError('非法动态库名称')
        (folder / lib).write_bytes(b'not an ELF library')
    result = probe(exe, ['--version'], dict(environment, LD_LIBRARY_PATH=str(folder)))
    rejected = next((lib for lib in libraries if lib in result['stderr']), None)
    if not result['exitCode'] or not rejected:
        raise ValueError('未观察到动态加载器拒绝无效依赖 ' + exe.name)
    yield dict(tool=exe.stem, file=rejected, exitCode=result['exitCode'])


def upgrade_plan(work, historical, delta_pairs):
    """已提供的旧版和本批差量各有独立安装根，同工具的不同旧版覆盖均保留。"""
    for kind,pairs in [('historical',historical),('delta',delta_pairs)]:
        for old,new in pairs:
            yield dict(kind=kind,old=old,new=new,private=work/('upgrade-'+kind+'-'+new['tool']))


def pin_inputs(p, bundle, manager):
    paths = [bundle / name for name in ('index.json', 'SHA256SUMS', 'release-package.py')]
    if manager:
        paths.append(manager)
    return {path: p.sha(path.read_bytes()) for path in paths}


def verify_inputs(p, bundle, native_only):
    # 旧随包校验器默认核对双平台整批，按本批实际记录校验数量声明。
    index = p.loads((bundle / 'index.json').read_bytes())
    if (type(index.get('format')) is not int or index['format'] != 1 or
            type(index.get('currentPackages')) is not int or type(index.get('historicalFixtures')) is not int):
        raise ValueError('分发索引格式不符')
    rows = index['artifacts']
    current = sum(row['historical'] is False for row in rows)
    index = p.verify_bundle(bundle, current=current, historical=len(rows) - current)
    native = p.current_platform()
    platforms = {native} if native_only else p.PLATFORMS
    products = set()
    for row in index['artifacts']:
        folder = 'historical-upgrade-fixtures' if row['historical'] else 'packages'
        rid = row['platform']
        if rid not in platforms or row['package'] != f"{folder}/{row['tool']}-{row['version']}-{rid}.zip":
            raise ValueError('候选包平台或路径不符')
        if not row['historical']:
            products.add((row['tool'], rid))
    if not products or products != {(tool, rid) for tool, _ in products for rid in platforms}:
        raise ValueError('各平台的当前工具不完整')
    return index


def setup_mode(p, index, manager_hash, full_setup):
    if full_setup:
        return 'full-requested'
    if manager_hash != index['verifierSha256']:
        return 'full-different-manager'
    if (type(index.get('format')) is not int or index['format'] != 1 or
            not hasattr(p, 'bundle_current') or not hasattr(p, 'previous_packages')):
        return 'full-legacy'
    return 'representative'


class ManagerChecks:
    """仅在本轮私有副本内复用首验的唯一 current；所有事务都经过真实管理 CLI。"""
    def __init__(self, p, bundle, manager, index, pins, probe, full_setup, native_only=False):
        self.native_only = native_only
        self.p, self.bundle, self.manager = p, bundle, manager
        self.index, self.pins, self.probe = index, pins, probe
        self.native = {x['tool']: x for x in index['artifacts'] if x['platform'] == p.SYSTEM and not x['historical']}
        self.covered = set()
        mode = setup_mode(p, index, pins[manager], full_setup)
        self.report = dict(sha256=pins[manager], path=str(manager), mode=mode, setupCalls=0, installCalls=0,
                           bundleUnmodified=False, finalBundleVerified=False)

    def check_inputs(self):
        for path, digest in self.pins.items():
            if self.report['mode'] == 'representative':
                self.p.no_links(path)
            if self.p.sha(path.read_bytes()) != digest:
                raise ValueError('离仓验收期间文件改变：' + path.name)

    def run(self, action, root, tool, *extra):
        self.check_inputs()
        args = ['-B', str(self.manager), action, '--root', str(root), '--tool', tool, *extra]
        result = self.probe(sys.executable, args, timeout=120)
        if result['exitCode'] != 0 or result['stderr']:
            raise ValueError('管理入口失败：' + action + '/' + tool)
        return json.loads(result['stdout'])

    def apply(self, root, tool, group):
        row = self.native[tool]
        # 每个历史版本都通过 setup 验证升级，其他批次保留首例全验和逐件安装。
        if self.report['mode'] != 'representative' or group == 'historical' or group not in self.covered:
            state = self.run('setup', root, tool, '--bundle', str(self.bundle))
            if state['version'] != row['version'] or state['platform'] != self.p.SYSTEM:
                raise ValueError('setup 未选中本机 current')
            self.covered.add(group)
            self.report['setupCalls'] += 1
        else:
            # install 自行复读所选 ZIP，核实平台、身份和可信 hash，再用同一字节快照进行事务。
            state = self.run('install', root, tool, str(self.bundle / row['package']),
                             '--version', row['version'], '--sha256', row['sha256'])
            self.report['installCalls'] += 1
        if state['tool'] != tool or state['current'] != row['sha256']:
            raise ValueError('管理入口未安装首验确认的唯一 current')

    def finish(self):
        self.check_inputs()
        if self.report['mode'] == 'representative':
            for name in self.index['companions']:
                self.p.no_links(self.bundle / name)
        if verify_inputs(self.p, self.bundle, self.native_only) != self.index:
            raise ValueError('离仓验收期间分发索引改变')
        self.check_inputs()
        self.report.update(bundleUnmodified=True, finalBundleVerified=True)


def verify_artifact(p, bundle, entry, *, check_current):
    _, payload, _ = p.read_package(bundle / entry['package'], expected_tool=entry['tool'],
                                   expected_version=entry['version'], expected_platform=entry['platform'],
                                   expected_hash=entry['sha256'])
    # 批内 install 只接收首验绑定的包。对这些包也执行 setup 的历史夹具排除检查。
    if check_current and not entry['historical'] and p.loads(payload['provenance.json']).get('historicalUpgradeFixture') is True:
        raise ValueError('历史升级夹具不能作为 current 安装')


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bundle',type=Path,required=True)
    parser.add_argument('--native-only', action='store_true', help='仅接受本机平台的分发包')
    parser.add_argument('--work',type=Path,required=True)
    parser.add_argument('--output',type=Path,required=True)
    parser.add_argument('--manager',type=Path,help='复制可信管理器离仓验收，同版用代表性 setup 和逐件 install，异版逐次 setup')
    parser.add_argument('--full-setup',action='store_true',help='与 --manager 一起使用，每次安装、幂等和升级都通过 setup 全验分发目录')
    a=parser.parse_args()
    if a.full_setup and not a.manager:parser.error('--full-setup 需要 --manager')
    a.work.mkdir(exist_ok=False)
    bundle=a.work/'distribution';shutil.copytree(a.bundle,bundle)
    manager=None
    if a.manager:
        manager=a.work/'manager'/'release-package.py';manager.parent.mkdir()
        shutil.copyfile(a.manager,manager)
    spec=importlib.util.spec_from_file_location('package',bundle/'release-package.py')
    p=importlib.util.module_from_spec(spec);spec.loader.exec_module(p)
    pins=pin_inputs(p,bundle,manager)
    index=verify_inputs(p,bundle,a.native_only)
    if p.sha((bundle/'release-package.py').read_bytes())!=index['verifierSha256']:raise ValueError('随包校验器hash不符')
    report=dict(system=platform.platform(),machine=platform.machine(),platform=p.SYSTEM,sourceBundle=str(a.bundle),
                privateWork=str(a.work),indexSha256=pins[bundle/'index.json'],verified=[],installed=[],upgrades=[],probes=[],ok=False)
    # 即使中途失败，也保留此前实跑双流和状态。
    def save():a.output.write_bytes(p.encoded(report))
    # 只给子进程提供系统所需的基本环境。故意污染路径以暴露错误的命令查找。
    environment = {key: os.environ[key] for key in ('SystemRoot', 'WINDIR', 'LANG', 'LC_ALL') if key in os.environ}
    environment.update(HOME=str(a.work), USERPROFILE=str(a.work), TMPDIR=str(a.work), TEMP=str(a.work), TMP=str(a.work))
    poison=a.work/'path-poison';poison.mkdir()
    marker=a.work/'unexpected-path-execution'
    for tool in {x['tool'] for x in index['artifacts']}|{'git','dotnet'}:
        name=tool+('.cmd' if os.name=='nt' else '')
        text='@echo unexpected > "'+str(marker)+'"\r\n@exit /b 91\r\n' if os.name=='nt' else '#!/bin/sh\necho unexpected > "'+str(marker)+'"\nexit 91\n'
        path=poison/name;path.write_text(text);path.chmod(0o755)
    environment['PATH']=str(poison)
    environment.update(PYTHONUTF8='1',PYTHONDONTWRITEBYTECODE='1')
    cwd=a.work/'cwd';cwd.mkdir()
    handles=[]
    if os.name=='nt':
        import ctypes
        ctypes.windll.kernel32.SetErrorMode(0x0001|0x8000)
    def probe(exe,args,env=None,timeout=20):
        command=[str(exe),*args]
        r=subprocess.run(command,input=b'',capture_output=True,cwd=cwd,env=env or environment,timeout=timeout)
        row=dict(command=command,exitCode=r.returncode,stdout=r.stdout.decode('utf-8-sig',errors='replace'),stderr=r.stderr.decode('utf-8-sig',errors='replace'))
        report['probes'].append(row);save();return row
    if manager:
        checks=ManagerChecks(p,bundle,manager,index,pins,probe,a.full_setup,a.native_only)
        report['manager']=checks.report
    def identity(root,entry):
        state=checks.run('status',root,entry['tool']) if manager else p.current(root,entry['tool'])
        exe=Path(state['executable'])
        if p.sha(exe.read_bytes())!=entry['artifactSha256']:raise ValueError('安装实物hash不符')
        version=probe(exe,['--version']);help=probe(exe,['--help']);machine=probe(exe,SAFE.get(entry['tool'],['--json','--f11-invalid-option']))
        if (version['exitCode']!=0 or version['stdout'].strip()!=entry['tool']+' '+entry['version'] or
                not valid_help_probe(help) or
                not valid_json_probe(machine,entry['tool'],entry['version'])):raise ValueError('本平台实物身份不符')
        return dict(tool=entry['tool'],version=entry['version'],artifactSha256=entry['artifactSha256'],executable=str(exe),ok=True)
    def snapshot(root):return {x.relative_to(root).as_posix():p.sha(x.read_bytes()) for x in root.rglob('*') if x.is_file()}
    try:
        for entry in index['artifacts']:
            verify_artifact(p,bundle,entry,check_current=a.native_only or bool(manager and checks.report['mode']=='representative'))
            report['verified'].append(dict(package=entry['package'],sha256=entry['sha256'],ok=True));save()
        native=[x for x in index['artifacts'] if x['platform']==p.SYSTEM and not x['historical']]
        delta_pairs=[]
        if 'delta-upgrades.json' in index['companions']:
            delta=p.loads((bundle/'delta-upgrades.json').read_bytes())
            if delta.get('format')!=1 or not isinstance(delta.get('upgrades'),list):raise ValueError('差量索引无效')
            seen=set()
            for pair in delta['upgrades']:
                key=(pair['tool'],pair['platform'])
                if key in seen:raise ValueError('差量升级身份重复')
                seen.add(key)
                old=pair['previous']
                if old['tool']!=pair['tool'] or old['platform']!=pair['platform'] or old['package'] not in index['companions']:
                    raise ValueError('差量旧包未被可信索引覆盖')
                p.read_package(bundle/old['package'],expected_tool=old['tool'],expected_version=old['version'],
                               expected_platform=old['platform'],expected_hash=old['sha256'])
                new=next(x for x in index['artifacts'] if not x['historical'] and x['package']==pair['current'])
                if new['tool']!=pair['tool'] or new['platform']!=pair['platform']:raise ValueError('差量新包身份不符')
                report['verified'].append(dict(package=old['package'],sha256=old['sha256'],kind='差量旧包',ok=True))
                if pair['platform']==p.SYSTEM:delta_pairs.append((old,new))
            for old in delta.get('retainedPrevious',[]):
                # verify_bundle 已逐件核对这些包的完整身份与来源；报告仍明确覆盖全部继承包。
                report['verified'].append(dict(package=old['package'],sha256=old['sha256'],kind='继承前版包',ok=True))
        root=a.work/'install'
        if not manager:p.initialize(root)
        for entry in native:
            path=bundle/entry['package']
            if manager:checks.apply(root,entry['tool'],'initial')
            else:p.install(path,root,tool=entry['tool'],version=entry['version'],package_hash=entry['sha256'])
            if not (root/'用户文件.txt').exists():(root/'用户文件.txt').write_text('原用户内容',encoding='utf-8')
            report['installed'].append(identity(root,entry));save()
            before=snapshot(root)
            # 每个工具均验证幂等安装和错误版本拒绝。
            if manager:checks.apply(root,entry['tool'],'idempotent')
            else:p.install(path,root,tool=entry['tool'],version=entry['version'],package_hash=entry['sha256'])
            wrong_version = str(int(entry['version'].split('.')[0]) + 1) + '.0.0'
            try:p.install(path,root,tool=entry['tool'],version=wrong_version,package_hash=entry['sha256'])
            except ValueError:pass
            else:raise ValueError('错版本未拒绝')
            if before!=snapshot(root):raise ValueError('拒绝后安装发生变化')
        current = {row['tool']: row for row in native}
        historical = [(row, current[row['tool']]) for row in index['artifacts']
                      if row['historical'] and row['platform']==p.SYSTEM and row['tool'] in current]
        for plan in upgrade_plan(a.work, historical, delta_pairs):
            old,new=plan['old'],plan['new']
            tool=new['tool']
            if old['artifactSha256']==new['artifactSha256'] or old['version']==new['version']:raise ValueError('不是真实跨版')
            private=plan['private'];p.initialize(private)
            user=private/'用户文件.txt';user.write_text('升级保留',encoding='utf-8')
            p.install(bundle/old['package'],private,tool=tool,version=old['version'],package_hash=old['sha256']);identity(private,old)
            if os.name=='nt':
                create=ctypes.windll.kernel32.CreateFileW;create.restype=ctypes.c_void_p
                handle=create(p.current(private,tool)['executable'],0x80000000,1,None,3,0,None)
                if handle==ctypes.c_void_p(-1).value:raise OSError('不能获取旧EXE拒绝写删共享句柄')
                handles.append(handle)
            before=snapshot(private)
            def fail(point):
                if point=='extracted':raise OSError('注入解压后故障')
            try:p.install(bundle/new['package'],private,tool=tool,version=new['version'],package_hash=new['sha256'],fault=fail)
            except OSError:pass
            else:raise ValueError('故障未发生')
            if before!=snapshot(private):raise ValueError('失败改变旧安装')
            identity(private,old)
            if manager:checks.apply(private,tool,plan['kind'])
            else:p.install(bundle/new['package'],private,tool=tool,version=new['version'],package_hash=new['sha256'])
            identity(private,new)
            if manager:checks.run('rollback',private,tool)
            else:p.rollback(private,tool)
            identity(private,old)
            if user.read_text(encoding='utf-8')!='升级保留':raise ValueError('用户文件丢失')
            report['upgrades'].append(dict(tool=tool,group=plan['kind'],oldVersion=old['version'],newVersion=new['version'],
                    oldHash=old['artifactSha256'],newHash=new['artifactSha256'],failedInstallUnchanged=True,rollback=True,userFilePreserved=True,
                    windowsOldExeWriteDeleteLocked=os.name=='nt'));save()
        if marker.exists():raise ValueError('意外执行污染PATH中的命令')
        if (root/'用户文件.txt').read_text(encoding='utf-8')!='原用户内容':raise ValueError('用户文件改变')
        report['dependencyFailures'] = [failure for entry in report['installed']
            for failure in missing_libraries(Path(entry['executable']), a.work, environment, probe)]
        if manager:checks.finish()
        report.update(ok=True, currentPackages=sum(not row['historical'] for row in index['artifacts']),
                      historicalPackages=sum(row['historical'] for row in index['artifacts']),
                      checkedPlatforms=sorted({row['platform'] for row in index['artifacts']}), nativeTools=len(native),
                      deltaUpgradeTools=[new['tool'] for old,new in delta_pairs],
                      pathPoisonNotExecuted=True)
        save()
    except Exception as error:
        report['error']=repr(error);save();raise
    finally:
        if os.name=='nt':
            for handle in handles:ctypes.windll.kernel32.CloseHandle(ctypes.c_void_p(handle))
    print(json.dumps({k:report[k] for k in ('ok','platform','currentPackages','historicalPackages','nativeTools')},ensure_ascii=False))


if __name__=='__main__':main()
