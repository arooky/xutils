"""校验或更新按平台发布的单工具 ZIP 索引。仅使用仓库内的校验器。"""
import argparse
import importlib.util
from pathlib import Path
import re
import tempfile
import zipfile


def local_script(name):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name(name + '.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


package = local_script('release-package')
TOOLS = local_script('version-index').TOOLS


def check_row(platform, tool, version, digest, tag):
    if platform not in package.PLATFORMS or not re.fullmatch('[a-z][a-z0-9]{1,30}', tool):
        raise ValueError('无效平台或工具名')
    if not re.fullmatch(package.SEMVER, version) or not re.fullmatch('[0-9a-f]{64}', digest):
        raise ValueError(f'{tool} 的版本或 SHA256 无效')
    if tag != f'{tool}-v{version}' and not re.fullmatch(platform + r'-[0-9]{8}(?:\.[0-9]+)?', tag):
        raise ValueError(f'{tool} 的发布标签与平台或版本不符')


def read_index(path, platform):
    """返回按工具名排列的 (版本, ZIP 哈希, 发布标签) 字典。"""
    raw = package.no_links(path).read_bytes()
    if not raw.endswith(b'\n') or b'\r' in raw:
        raise ValueError('索引须使用 LF 行尾且末行换行')
    rows = {}
    for line in raw[:-1].decode('utf-8').split('\n'):
        tool, version, digest, tag = line.split('\t')
        check_row(platform, tool, version, digest, tag)
        if tool in rows:
            raise ValueError(f'索引工具重复：{tool}')
        rows[tool] = (version, digest, tag)
    if list(rows) != sorted(rows):
        raise ValueError('索引须按工具名升序排列')
    return rows


def bundle_rows(bundle, platform, tool=None):
    """只取已验分发包中目标平台的 current，排除历史夹具和前版。"""
    if not Path(bundle).is_absolute():
        raise ValueError('分发目录须为绝对路径')
    bundle = package.no_links(bundle)
    raw = package.no_links(bundle/'index.json').read_bytes()
    package.no_links(bundle/'SHA256SUMS')
    index = package.loads(raw)
    if (type(index['format']) is not int or index['format'] != 1 or
            type(index['currentPackages']) is not int or type(index['historicalFixtures']) is not int):
        raise ValueError('分发索引格式错误')
    for name in index['companions']:
        package.no_links(bundle/package.safe_name(name))
    verified = package.verify_bundle(bundle, current=index['currentPackages'], historical=index['historicalFixtures'])
    if verified != index or raw != (bundle/'index.json').read_bytes():
        raise ValueError('校验期间分发索引已改变')
    rows = {r['tool']: r for r in index['artifacts'] if not r['historical'] and r['platform'] == platform
            and (tool is None or r['tool'] == tool)}
    if not rows:
        raise ValueError('目标平台缺少所选 current 包')
    for name, row in rows.items():
        if row['package'] != f"packages/{name}-{row['version']}-{platform}.zip":
            raise ValueError(f'{name} 的 current 路径不符')
        _, payload, _ = package.read_package(bundle/row['package'], expected_hash=row['sha256'])
        if package.loads(payload['provenance.json']).get('historicalUpgradeFixture') is True:
            raise ValueError(f'{name} 的 current 是历史夹具')
    return rows


def update(path, platform, bundle, tag, tool=None, write=False):
    path = package.no_links(path)
    old = {} if write and tool is None and not path.exists() else read_index(path, platform)
    # 只更新单品时保留其余行，更新整批时由本批实物决定增删。
    current = bundle_rows(bundle, platform, tool)
    if write and current.keys() != (TOOLS if tool is None else {tool}):
        raise ValueError('待写入的工具集合与本次登记不符')
    rows = old.copy() if tool else {}
    for name, row in current.items():
        version, digest = row['version'], row['sha256']
        check_row(platform, name, version, digest, tag)
        if name in old and old[name][0] == version and old[name][1] != digest:
            raise ValueError(f'{name} {version} 已有不同 SHA256，拒绝替换同版本包')
        rows[name] = (version, digest, tag)
    if rows == old:
        return
    if not write:
        raise ValueError(f'{path.name} 与分发包或发布标签不符')
    data = ''.join('\t'.join((name, *rows[name])) + '\n' for name in sorted(rows))
    with tempfile.TemporaryDirectory(dir=path.parent) as folder:
        staged = Path(folder)/path.name
        staged.write_bytes(data.encode('utf-8'))
        staged.replace(path)


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument('--platform', choices=sorted(package.PLATFORMS), required=True)
    parser.add_argument('--bundle', type=Path, help='已验分发目录的绝对路径')
    parser.add_argument('--tag', help='平台批次标签或对应工具版本标签')
    parser.add_argument('--tool', choices=sorted(TOOLS), help='只核对或更新指定工具')
    parser.add_argument('--write', action='store_true', help='更新索引，默认只比较')
    args = parser.parse_args()
    if (args.bundle is None) != (args.tag is None) or (args.tool or args.write) and args.bundle is None:
        parser.error('--bundle 与 --tag 须同时提供，--tool 和 --write 仅用于分发包模式')
    path = Path(__file__).with_name(args.platform + '.tsv')
    try:
        if args.bundle is None:
            read_index(path, args.platform)
        else:
            update(path, args.platform, args.bundle, args.tag, args.tool, args.write)
    except (OSError, ValueError, AttributeError, KeyError, IndexError, TypeError, zipfile.BadZipFile) as error:
        parser.exit(1, f'索引校验失败：{error}\n')
    print(f'{path.name} 校验通过')


if __name__ == '__main__':
    main()
