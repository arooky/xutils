"""检查 xutils 的 PATH 命中和私有安装，从可信离线包显式更新或回退。"""
import argparse
import hashlib
import importlib.util
import json
from pathlib import Path
import shutil
import sys
import zipfile
import zlib

sys.dont_write_bytecode = True
spec = importlib.util.spec_from_file_location('package', Path(__file__).with_name('release-package.py'))
pkg = importlib.util.module_from_spec(spec)
spec.loader.exec_module(pkg)

# 离线管理边界固定，不从 PATH、安装状态或任意包名扩展。
TOOLS = """diffline dnsx driftx emptyx encx envx exitx gitrecent gitwhy hashx headx
jsoncheck kvx linex logx newerx ownx pathx pidofx portcheck proctree recentx retryx
runx sizex timex urlx waitx watchfile whichx""".split()
ACTIONS = {
    'status': '查看', 'install': '首次安装', 'update': '升级', 'current': '已是当前包',
    'conflict': '同版异包', 'newer': '受管版本更高', 'rollback': '回退', 'skip': '无前版',
}
ERRORS = (ValueError, TypeError, OSError, KeyError, IndexError, AttributeError,
          RuntimeError, zipfile.BadZipFile, zlib.error, EOFError)


def options():
    parser = argparse.ArgumentParser(
        description=__doc__, allow_abbrev=False,
        formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog="""在仓库根目录用 PowerShell 查看（私有根可尚未创建）
  python scripts/xutils-local.py status --root "$HOME/xutils-private" --tool pathx
  python scripts/xutils-local.py status --root "$HOME/xutils-private" --all --json
更新与回退必须指定 --tool 或 --all。仅改变私有根，逐工具切换，不改 PATH。""")
    parser.add_argument('command', choices=['status', 'check', 'update', 'rollback'],
                        help='查看状态、检查更新、安装或更新、回退到各工具前版')
    parser.add_argument('--root', required=True, type=Path, help='安装器专用的私有根绝对路径')
    parser.add_argument('--bundle', type=Path, help='可信的完整离线目录，仅 check 和 update 需要')
    scope = parser.add_mutually_exclusive_group()
    scope.add_argument('--tool', choices=TOOLS, metavar='名称', help='仅处理指定的 xutils 工具')
    scope.add_argument('--all', action='store_true', help='全部 30 个工具，回退时跳过没有前版的项')
    parser.add_argument('--dry-run', action='store_true', help='只预检，不创建目录或切换版本')
    parser.add_argument('--json', action='store_true', help='以 UTF-8 输出 JSON')
    args = parser.parse_args()
    if args.command in ('update', 'rollback') and not (args.tool or args.all):
        parser.error('请用 --tool 或 --all 明确操作范围')
    if (args.command in ('check', 'update')) != bool(args.bundle):
        parser.error('check 和 update 必须指定 --bundle，其他命令不接受它')
    if not args.root.is_absolute() or '..' in args.root.parts:
        parser.error('--root 须为不含 .. 的绝对路径')
    return args


def candidates(bundle, tools, platform):
    """整批只校验一次完整分发，随后每个选中包按可信 hash 预检和安装。"""
    if bundle is None:
        return {}
    index_path = pkg.no_links(bundle/'index.json')
    raw = index_path.read_bytes()
    bundle, first = pkg.bundle_current(bundle, tools[0], platform)
    if index_path.read_bytes() != raw:
        raise ValueError('校验期间索引发生变化')
    index = pkg.loads(raw)
    rows = {r['tool']: r for r in index['artifacts']
            if not r['historical'] and r['platform'] == platform}
    if rows.get(tools[0]) != first or not set(tools) <= rows.keys():
        raise ValueError('缺少所选工具的本机 current 包')
    for tool in tools:
        row = rows[tool]
        meta, payload, _ = pkg.read_package(
            bundle/row['package'], expected_tool=tool, expected_version=row['version'],
            expected_platform=platform, expected_hash=row['sha256'])
        if pkg.loads(payload['provenance.json']).get('historicalUpgradeFixture') is True:
            raise ValueError(f'{tool} 的 current 实为历史夹具')
        pkg.preflight(meta, payload)
    return rows


def lookup(tool, current, previous, executable, candidate):
    """不调用 PATH 命中的程序。哈希仅辨识 EXE 或 ELF，不能认证散装目录。"""
    found = shutil.which(tool)
    if not found:
        return dict(path=None, source='missing', version=None)
    path = Path(found).absolute()
    if path == executable:
        return dict(path=str(path), source='managed', version=current['version'])
    version = None
    try:
        pkg.no_links(path)
        if (candidate or current) and path.is_file() and path.stat().st_size <= pkg.LIMIT:
            with path.open('rb') as stream:
                digest = hashlib.file_digest(stream, 'sha256').hexdigest()
            for row in (candidate, current, previous):
                if row and row['artifactSha256'] == digest:
                    version = row['version']
    except (OSError, ValueError):
        pass  # 无权读取或路径含链接时保留命中位置，不断言版本。
    return dict(path=str(path), source='external', version=version)


def inspect(root, tool, candidate, rollback):
    state = pkg.state_read(root, tool) if root.exists() else None
    current = previous = executable = None
    if state:
        current, release = pkg.installed_release(root, state['current'], tool)
        executable = release/current['executable']
        if state['previous']:
            previous, _ = pkg.installed_release(root, state['previous'], tool)
    action = 'status'
    if rollback:
        action = 'rollback' if previous else 'skip'
    if candidate:
        if not current:
            action = 'install'
        elif state['current'] == candidate['sha256']:
            action = 'current'
        else:
            new = tuple(map(int, candidate['version'].split('.')))
            old = tuple(map(int, current['version'].split('.')))
            action = 'update' if new > old else ('newer' if old > new else 'conflict')
    return dict(tool=tool, action=action, managed=current and current['version'],
                previous=previous and previous['version'], candidate=candidate and candidate['version'],
                executable=str(executable) if executable else None,
                lookup=lookup(tool, current, previous, executable, candidate), changed=False)


def manage(args):
    platform = pkg.current_platform()
    root = pkg.no_links(args.root)
    if root.exists():
        pkg.root_check(root)
    elif args.command == 'update' and not root.parent.is_dir():
        raise ValueError('私有根的父目录须已存在')
    tools = [args.tool] if args.tool else TOOLS
    targets = candidates(args.bundle, tools, platform)
    rows = [inspect(root, t, targets.get(t), args.command == 'rollback') for t in tools]
    if args.command == 'rollback' and not any(r['previous'] for r in rows):
        raise ValueError('所选工具没有可回退的前版')
    if args.command == 'update':
        blocked = [r['tool'] for r in rows if r['action'] in ('conflict', 'newer')]
        if blocked:
            raise ValueError('拒绝同版异包或降版，未开始更新：' + ', '.join(blocked))
    if args.command in ('rollback', 'update'):
        pkg.no_links(root/'.install.lock')
        if (root/'.install.lock').exists():
            raise ValueError('安装锁已存在，请确认无并发操作')
        if not args.dry_run:
            apply(args, root, targets, rows)
    return dict(command=args.command, platform=platform, root=str(root), dryRun=args.dry_run, tools=rows)


def apply(args, root, targets, rows):
    if not root.exists():
        pkg.initialize(root)
    for item in rows:
        tool = item['tool']
        if item['action'] in ('skip', 'current'):
            continue
        try:
            if args.command == 'rollback':
                pkg.rollback(root, tool)
            else:
                row = targets[tool]
                pkg.install(args.bundle/row['package'], root, tool=tool, version=row['version'],
                            package_hash=row['sha256'])
            item['changed'] = True
            updated = inspect(root, tool, targets.get(tool), False)
            item.update({k: updated[k] for k in ('managed', 'previous', 'executable', 'lookup')})
        except ERRORS as exc:
            done = ', '.join(r['tool'] for r in rows if r['changed']) or '无'
            raise ValueError(f'{tool} 操作失败，已切换 {done}。请用 status 核实。{exc}') from exc


def show(report):
    phases = {'status': '本机状态', 'check': '检查更新', 'update': '更新结果', 'rollback': '回退结果'}
    phase = '预演' if report['dryRun'] else phases[report['command']]
    print(f"{phase}  {report['platform']}  私有根 {report['root']}")
    sources = {'missing': '未找到', 'managed': '受管', 'external': '另一路径'}
    for row in report['tools']:
        hit = row['lookup']
        action = ACTIONS[row['action']]
        if row['changed']:
            action += '完成'
        print(f"{row['tool']}  {action}  受管 {row['managed'] or '未安装'}  "
              f"前版 {row['previous'] or '-'}  候选 {row['candidate'] or '-'}")
        if row['executable']:
            print(f"  受管程序  {row['executable']}")
        version = hit['version'] or ('版本未识别' if hit['path'] else '')
        print(f"  PATH  {sources[hit['source']]}  {version}  {hit['path'] or ''}".rstrip())


def main():
    sys.stdout.reconfigure(encoding='utf-8')
    sys.stderr.reconfigure(encoding='utf-8')
    args = options()
    try:
        report = manage(args)
    except ERRORS as error:
        print(f'本机管理失败，{error}', file=sys.stderr)
        return 1
    if args.json:
        print(json.dumps(report, ensure_ascii=False))
    else:
        show(report)
    return 0


if __name__ == '__main__':
    sys.exit(main())
